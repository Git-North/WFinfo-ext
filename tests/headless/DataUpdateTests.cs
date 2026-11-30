// The item data update (headless/Scan/DataUpdate.cs) against a stand-in for
// every site. If these fail, an update can leave a scan with half written data
// or a made-up price, or the watch no longer updates at its start.
// [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.Scan;
using Xunit;
using HeadlessProgram = WFInfo.HeadlessProgram;

namespace WFInfo.Headless.Tests
{
    public sealed class DataUpdateTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly EnvScope _env = new EnvScope(
            (DataUpdate.Variable, "off"), ("WFINFO_DATA_DIR", null), ("WFINFO_EE_LOG", null), ("STEAM_ROOT", null));
        private readonly Sites _sites = new Sites();
        private readonly string _appDir;

        public DataUpdateTests()
        {
            DataUpdate.Handler = _sites;
            if (Sandbox.Active) _appDir = Sandbox.ResetAppDir();
        }

        public void Dispose()
        {
            DataUpdate.Handler = null;
            DataUpdate.LockWait = TimeSpan.FromMinutes(5);
            _env.Dispose();
            _dir.Dispose();
        }

        /// <summary>The three data sites; a part of an address in Down does not answer.</summary>
        private sealed class Sites : HttpMessageHandler
        {
            public List<string> Down { get; } = new List<string>();
            public List<string> Asked { get; } = new List<string>();
            public string Platinum { get; set; } = "42";

            /// <summary>A second item that the price sheet does not list, so Data asks for it alone.</summary>
            public bool Unlisted { get; set; }

            /// <summary>The unlisted item has no sale in the 90 days.</summary>
            public bool NeverSold { get; set; }

            /// <summary>The answers carry an ETag, which Data keeps from its backup site.</summary>
            public bool ETags { get; set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                string url = request.RequestUri.ToString();
                lock (Asked) Asked.Add(url);
                if (Down.Any(url.Contains)) throw new HttpRequestException("stand-in: no answer");
                string body =
                    url.EndsWith("filtered_items", StringComparison.Ordinal) ||
                    url.EndsWith("filtered-items", StringComparison.Ordinal)
                        ? """{"relics":{},"eqmt":{},"ignored_items":{"Forma Blueprint":{}}}"""
                    : url.EndsWith("/prices", StringComparison.Ordinal)
                        ? $$"""[{"name":"Volt Prime Systems","custom_avg":"{{Platinum}}","today_vol":"3"}]"""
                    : url.EndsWith("/v2/items", StringComparison.Ordinal)
                        ? """{"data":[{"id":"a","slug":"volt_prime_systems","i18n":{"en":{"name":"Volt Prime Systems Blueprint"}}}"""
                          + (Unlisted ? """,{"id":"b","slug":"ash_prime_systems","i18n":{"en":{"name":"Ash Prime Systems Blueprint"}}}""" : "")
                          + "]}"
                    : url.EndsWith("/ash_prime_systems/statistics", StringComparison.Ordinal)
                        ? NeverSold
                            ? """{"payload":{"statistics_closed":{"90days":[]}}}"""
                            : """{"payload":{"statistics_closed":{"90days":[{"avg_price":15,"volume":5}]}}}"""
                    : url.EndsWith("/v2/item/ash_prime_systems", StringComparison.Ordinal)
                        ? """{"data":{"ducats":45}}"""
                    : throw new HttpRequestException("stand-in: unexpected " + url);
                var answer = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                if (ETags) answer.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
                return Task.FromResult(answer);
            }
        }

        /// <summary>Every data file with its bytes; debug.log and the lock file are not data.</summary>
        private Dictionary<string, string> Files() =>
            Directory.GetFiles(_appDir, "*.json").ToDictionary(Path.GetFileName, File.ReadAllText);

        private string Plat() => JObject.Parse(File.ReadAllText(ScanPaths.MarketData))["Volt Prime Systems"]["plat"].ToString();

        private void AssertNoStaging() => Assert.Empty(Directory.GetDirectories(_appDir, ".data-update-*"));

        private static async Task<(int Exit, string Output)> Run(params string[] args)
        {
            using var console = new ConsoleCapture();
            int exit = await HeadlessProgram.Main(args);
            return (exit, console.ToString());
        }

        [SandboxFact]
        public async Task A_complete_update_replaces_the_data_by_rename()
        {
            // A reader that holds the old file keeps the whole old text: the
            // new data arrives as another file, never into this one.
            string before = File.ReadAllText(ScanPaths.MarketData);
            using var reader = new StreamReader(new FileStream(ScanPaths.MarketData, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete));

            (int exit, string output) = await Run("--update-data");

            Assert.True(exit == 0, output);
            Assert.Contains("Data update complete: data from ", output);
            Assert.Equal("42", Plat());
            Assert.NotNull(JObject.Parse(File.ReadAllText(ScanPaths.MarketData))["timestamp"]);
            Assert.Equal(before, reader.ReadToEnd());
            AssertNoStaging();
        }

        // If this fails, a silent list also keeps the lists that arrived from
        // the scan, a saved price is lost, the user is not told, or the next
        // start takes the old list for recent. [Claude Sonnet 5.5, 2026-11-30]
        [SandboxTheory]
        [InlineData("only the item list", "/v2/items", "7", false)]
        [InlineData("only the item list, with ETags", "/v2/items", "7", true)]
        [InlineData("only both price sources", "/prices", "42", false)]
        public async Task A_partial_download_saves_what_arrived_and_the_next_one_tries_again(
            string what, string down, string volt, bool viaBackup)
        {
            _sites.Unlisted = true;
            if (viaBackup)
            {
                _sites.ETags = true;
                _sites.Down.Add("api.warframestat.us");
            }
            Assert.Equal(0, (await Run("--update-data")).Exit);
            if (viaBackup) Assert.Contains("v1", File.ReadAllText(Path.Combine(_appDir, "etags.json")));
            _sites.Down.Add(down);
            _sites.Down.Add("/ash_prime_systems/statistics");
            _sites.Platinum = "7";

            (int exit, string output) = await Run("--update-data", "--force");

            Assert.True(exit == 2, what + ": " + output);
            Assert.Contains("WARNING NET-003 Drought", output);
            JObject market = JObject.Parse(File.ReadAllText(ScanPaths.MarketData));
            Assert.Equal(volt, market["Volt Prime Systems"]["plat"].ToString());
            Assert.Equal("15", market["Ash Prime Systems"]["plat"].ToString());
            Assert.Null(market["timestamp"]);
            AssertNoStaging();

            _sites.Down.Remove(down);
            _sites.Asked.Clear();
            (int again, string againOutput) = await Run("--update-data");

            Assert.True(again == 0, what + ": " + againOutput);
            Assert.Contains(_sites.Asked, url => url.Contains(down));
            Assert.Equal("7", Plat());
        }

        // If this fails, a silent price list hides a new item from the scan.
        // [Claude Sonnet 5.5, 2026-11-30]
        [SandboxFact]
        public async Task A_new_item_arrives_while_the_price_sheet_is_silent()
        {
            Assert.Equal(0, (await Run("--update-data")).Exit);
            _sites.Unlisted = true;
            _sites.Down.Add("/prices");

            (int exit, string output) = await Run("--update-data", "--force");

            Assert.True(exit == 2, output);
            MarketSheet sheet = MarketSheet.Load(ScanPaths.MarketItems, ScanPaths.MarketData, out _);
            Assert.Equal("ash_prime_systems", sheet.Lookup("Ash Prime Systems").Slug);
            Assert.Equal(15, sheet.Lookup("Ash Prime Systems").Plat);
        }

        // If this fails, one silent item lookup puts Data.cs's placeholder 999
        // over a saved price, and a scan can then call that item the best.
        // [Claude Sonnet 5.5, 2026-11-30]
        [SandboxTheory]
        [InlineData("only the price", "/ash_prime_systems/statistics")]
        [InlineData("price and ducats", "ash_prime_systems")]
        public async Task A_failed_item_lookup_keeps_that_items_saved_price(string what, string down)
        {
            _sites.Unlisted = true;
            Assert.Equal(0, (await Run("--update-data")).Exit);
            _sites.Down.Add(down);
            _sites.Platinum = "7";

            (int exit, string output) = await Run("--update-data", "--force");

            Assert.True(exit == 0, what + ": " + output);
            JObject market = JObject.Parse(File.ReadAllText(ScanPaths.MarketData));
            Assert.Equal("7", market["Volt Prime Systems"]["plat"].ToString());
            JToken kept = market["Ash Prime Systems"];
            Assert.Equal(("15", "5", "45"),
                (kept["plat"].ToString(), kept["volume"].ToString(), kept["ducats"].ToString()));
        }

        // If this fails, a price nobody knows is saved as a number a scan can
        // read, and the item can win as the best choice.
        // [Claude Sonnet 5.5, 2026-11-30]
        [SandboxTheory]
        [InlineData("the lookup fails", "/ash_prime_systems/statistics", false)]
        [InlineData("never sold", null, true)]
        public async Task An_unknown_price_is_saved_as_minus_one_and_read_as_no_price(
            string what, string down, bool neverSold)
        {
            _sites.Unlisted = true;
            _sites.NeverSold = neverSold;
            if (down != null) _sites.Down.Add(down);

            (int exit, string output) = await Run("--update-data");

            Assert.True(exit == 0, what + ": " + output);
            Assert.Equal("-1", JObject.Parse(File.ReadAllText(ScanPaths.MarketData))["Ash Prime Systems"]["plat"].ToString());
            MarketSheet sheet = MarketSheet.Load(ScanPaths.MarketItems, ScanPaths.MarketData, out _);
            Assert.Null(sheet.Lookup("Ash Prime Systems").Plat);
            Assert.Equal(42, sheet.Lookup("Volt Prime Systems").Plat);
        }

        // If this fails, a placeholder saved earlier (999 by the Windows app or
        // an older runner, or -1) stays as a price, hides a new real one, or
        // costs the item its saved ducats. [Claude Sonnet 5.5, 2026-11-30]
        [SandboxTheory]
        [InlineData("999", "ash_prime_systems", "-1")]
        [InlineData("-1", "ash_prime_systems", "-1")]
        [InlineData("-1", null, "15")]
        public async Task A_saved_placeholder_is_never_kept_as_a_price(string saved, string down, string expected)
        {
            JObject before = JObject.Parse(File.ReadAllText(ScanPaths.MarketData));
            before["Ash Prime Systems"] = new JObject { ["ducats"] = "45", ["plat"] = int.Parse(saved), ["volume"] = 0 };
            File.WriteAllText(ScanPaths.MarketData, before.ToString());
            _sites.Unlisted = true;
            if (down != null) _sites.Down.Add(down);

            (int exit, string output) = await Run("--update-data");

            Assert.True(exit == 0, output);
            JToken item = JObject.Parse(File.ReadAllText(ScanPaths.MarketData))["Ash Prime Systems"];
            Assert.Equal((expected, "45"), (item["plat"].ToString(), item["ducats"].ToString()));
        }

        // If this fails, an update that stopped with an error leaves a part of
        // its files behind. With only the price sheet silent, the item data has
        // already arrived when it stops. [Claude Sonnet 5.5, 2026-11-30]
        [SandboxTheory]
        [InlineData("https://")]
        [InlineData("/prices")]
        public async Task Without_a_source_or_its_saved_copy_it_fails_and_changes_nothing(string down)
        {
            Dictionary<string, string> before = Files();
            _sites.Down.Add(down);

            (int exit, string output) = await Run("--scan", "--update-data");

            Assert.Equal(2, exit);
            Assert.Contains("NET-003", output);
            Assert.Equal(before, Files());
            AssertNoStaging();
        }

        [SandboxFact]
        public async Task A_damaged_saved_file_is_downloaded_again()
        {
            File.WriteAllText(ScanPaths.MarketData, "{ half");

            (int exit, string output) = await Run("--update-data");

            Assert.True(exit == 0, output);
            Assert.Equal("42", Plat());
        }

        [SandboxFact]
        public async Task While_another_update_runs_nothing_is_touched()
        {
            Dictionary<string, string> before = Files();
            // A killed update's folder stays while the lock is held, and goes after.
            string left = Path.Combine(_appDir, ".data-update-left");
            Directory.CreateDirectory(left);
            DataUpdate.LockWait = TimeSpan.FromMilliseconds(300);
            using (new FileStream(Path.Combine(_appDir, DataUpdate.LockName), FileMode.OpenOrCreate,
                       FileAccess.ReadWrite, FileShare.None))
            {
                (int forced, string output) = await Run("--update-data", "--force");
                Assert.Equal(0, forced);
                Assert.Contains("already in progress", output);

                (int waited, string waitedOutput) = await Run("--update-data");
                Assert.Equal(2, waited);
                Assert.Contains("did not end in time", waitedOutput);
            }
            Assert.Empty(_sites.Asked);
            Assert.Equal(before, Files());
            Assert.True(Directory.Exists(left));

            Assert.Equal(0, (await Run("--update-data")).Exit);
            AssertNoStaging();
        }

        [SandboxFact]
        public async Task A_second_update_waits_for_the_first_and_both_leave_whole_files()
        {
            Task<DataUpdateResult>[] two = { DataUpdate.RunAsync(false), DataUpdate.RunAsync(false) };

            DataUpdateResult[] results = await Task.WhenAll(two);

            Assert.All(results, result => Assert.Equal(DataUpdateOutcome.Done, result.Outcome));
            Assert.Equal("42", Plat());
            Assert.All(Files().Values, text => JToken.Parse(text));
            AssertNoStaging();
        }

        [SandboxTheory]
        [InlineData(false, "Data update complete")]
        [InlineData(true, "WARNING NET-003")]
        public async Task The_watch_updates_before_it_watches_and_goes_on_after_a_failure(bool down, string said)
        {
            // A log that is not there ends the watch right where it would start.
            _env.Set(DataUpdate.Variable, null);
            if (down) _sites.Down.Add("https://");

            (int exit, string output) = await Run("--scan", "--watch", "--log", _dir.File("no/EE.log"));

            int update = output.IndexOf(said, StringComparison.Ordinal);
            int watch = output.IndexOf("LOG-001", StringComparison.Ordinal);
            Assert.True(exit == 2 && update >= 0 && watch > update, output);
            Assert.Equal(down ? "11" : "42",
                JObject.Parse(File.ReadAllText(ScanPaths.MarketData))["Volt Prime Systems"]["plat"].ToString());
        }

        [SandboxFact]
        public async Task A_one_shot_scan_does_not_update()
        {
            _env.Set(DataUpdate.Variable, null);

            await Run("--scan", "--no-notify", "--file", _dir.File("no.png"));

            Assert.Empty(_sites.Asked);
        }

        [Fact]
        public async Task An_unknown_option_is_refused_before_any_request()
        {
            (int exit, string output) = await Run("--update-data", "--all");

            Assert.Equal(2, exit);
            Assert.Contains("Usage: WFInfo.Headless --update-data", output);
            Assert.Empty(_sites.Asked);
        }
    }
}
