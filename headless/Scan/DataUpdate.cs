// The item data update of the runner (`--update-data`, and the watch start), as
// the Windows app does at each start with Data.Update(). Why not in place:
// Data writes with File.WriteAllText, so a scan could read half a file, an
// update that stops with an error would leave a part, and a made-up price would
// be saved. WFInfo/ stays unchanged. [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.Services.WarframeProcess;
using WFInfo.Services.WindowInfo;
using WFInfo.Settings;
using WFInfoMain = WFInfo.Main;

namespace WFInfo.Scan
{
    internal enum DataUpdateOutcome
    {
        /// <summary>Every source answered, or the saved data is recent enough.</summary>
        Done,

        /// <summary>A forced update found another one running, and did nothing.</summary>
        Busy,

        /// <summary>
        /// No complete download: with a silent source, what arrived is saved;
        /// after an error, nothing is.
        /// </summary>
        Failed,
    }

    internal sealed class DataUpdateResult
    {
        public DataUpdateResult(DataUpdateOutcome outcome, string detail)
        {
            Outcome = outcome;
            Detail = detail;
        }

        public DataUpdateOutcome Outcome { get; }

        /// <summary>The data's date when done, else why it failed.</summary>
        public string Detail { get; }
    }

    internal static class DataUpdate
    {
        /// <summary>"off" skips the update at the watch start.</summary>
        public const string Variable = "WFINFO_DATA_UPDATE";

        public const string LockName = "data-update.lock";
        private const string StagingPrefix = ".data-update-";

        /// <summary>
        /// What Data reads and writes. etags.json is last on purpose: it is
        /// moved into place after the files its tags stand for.
        /// </summary>
        private static readonly string[] SavedFiles =
        {
            "market_items.json", "market_data.json", "name_data.json", "eqmt_data.json", "relic_data.json",
            "fallback_equipment_list.json", "fallback_price_sheet.json", "fallback_names.*.json", "etags.json",
        };

        /// <summary>The path fields of Data that must point into the staging folder.</summary>
        private static readonly string[] PathFields =
        {
            "applicationDirectory", "marketItemsPath", "marketDataPath", "equipmentDataPath", "relicDataPath",
            "nameDataPath", "filterAllJsonFallbackPath", "sheetJsonFallbackPath", "etagsPath",
        };

        /// <summary>Tests give their own handler, so no test needs the network.</summary>
        internal static HttpMessageHandler Handler { get; set; }

        /// <summary>How long an update waits for another one to end.</summary>
        internal static TimeSpan LockWait { get; set; } = TimeSpan.FromMinutes(5);

        public static bool SkippedAtStart =>
            string.Equals(Environment.GetEnvironmentVariable(Variable), "off", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Updates a copy of the saved files, then renames each changed file
        /// into place, so a reader sees an old or a new file, never a part.
        /// With a silent source it saves the partly new set, as the Windows app
        /// does, and still reports a failure; an update that stops with an error
        /// changes nothing. A forced run that finds another one running does
        /// nothing, as ForceDataUpdate does; else it waits.
        /// </summary>
        public static async Task<DataUpdateResult> RunAsync(bool force)
        {
            string appDir = ScanPaths.AppDir;
            Directory.CreateDirectory(appDir);

            using FileStream gate = await LockAsync(Path.Combine(appDir, LockName), force ? TimeSpan.Zero : LockWait)
                .ConfigureAwait(false);
            if (gate == null)
            {
                return force
                    ? new DataUpdateResult(DataUpdateOutcome.Busy, "Data Update already in progress")
                    : new DataUpdateResult(DataUpdateOutcome.Failed, "another data update did not end in time");
            }

            // Only the lock holder makes staging folders: any other is left by a killed update.
            foreach (string old in Directory.GetDirectories(appDir, StagingPrefix + "*"))
                Directory.Delete(old, recursive: true);

            string staging = Path.Combine(appDir, StagingPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                CopySaved(appDir, staging);
                var data = new Data(ApplicationSettings.GlobalReadonlySettings, new HeadlessProcessFinder(),
                    new HeadlessWindowInfoService());
                Redirect(data, appDir, staging);
                if (Handler != null) UseHandler(data, Handler);
                WFInfoMain.dataBase = data;

                Exception problem = null;
                try
                {
                    // UpdateInner, not ForceDataUpdate: that one swallows the failure.
                    await data.UpdateInner(force).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    problem = ex;
                }

                if (problem != null)
                    return new DataUpdateResult(DataUpdateOutcome.Failed, problem.Message + "; no data file changed");
                SettleUnknownPrices(data.marketData, Path.Combine(appDir, "market_data.json"),
                    Path.Combine(staging, "market_data.json"));
                Publish(staging, appDir);

                // Why the timestamp: Update() does not throw when a source is
                // silent, it uses a saved copy. It stamps the market data only
                // when no source did (the app then shows "FALLBACK"). Without
                // the stamp the next update does not take the data for recent;
                // with saved ETags it asks every time anyway.
                JToken stamp = data.marketData["timestamp"];
                return stamp == null
                    ? new DataUpdateResult(DataUpdateOutcome.Failed,
                        "a data source did not answer; what arrived is saved, the rest is older data")
                    : new DataUpdateResult(DataUpdateOutcome.Done,
                        ScanPaths.Iso(stamp.ToObject<DateTime>().ToUniversalTime()));
            }
            finally
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // The next update removes it.
                    WFInfoMain.AddLog("cannot remove the data update folder: " + ex.Message);
                }
            }
        }

        /// <summary>An exclusive lock between processes; the system frees it if the holder dies.</summary>
        private static async Task<FileStream> LockAsync(string path, TimeSpan wait)
        {
            DateTime deadline = DateTime.UtcNow + wait;
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (DateTime.UtcNow >= deadline) return null;
                }
                await Task.Delay(250).ConfigureAwait(false);
            }
        }

        private static IEnumerable<string> Saved(string dir) =>
            SavedFiles.SelectMany(pattern => Directory.GetFiles(dir, pattern).OrderBy(f => f, StringComparer.Ordinal));

        /// <summary>
        /// Copies the readable saved files. A damaged one is left out:
        /// UpdateInner would stop at it every time.
        /// </summary>
        private static void CopySaved(string appDir, string staging)
        {
            foreach (string file in Saved(appDir))
            {
                string name = Path.GetFileName(file);
                try
                {
                    JToken.Parse(File.ReadAllText(file));
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    WFInfoMain.AddLog($"data update: {name} is damaged and is downloaded again");
                    continue;
                }
                File.Copy(file, Path.Combine(staging, name));
            }
        }

        /// <summary>
        /// Data.cs gives an item that the price sheet does not list the price
        /// 999 with no sales when its own lookup fails or finds no sale, and
        /// still stamps the data. Such an item keeps its saved price; with none
        /// it gets -1, which the runner and the dashboard read as no price. Why
        /// -1: no part is worth that, so it cannot pass for a price. A saved
        /// 999 or -1 is not a price either. The saved ducats stay when the new
        /// ones are the placeholder 0. [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        private static void SettleUnknownPrices(JObject updated, string savedPath, string stagedPath)
        {
            JObject saved = ReadSaved(savedPath);
            int kept = 0, unknown = 0;
            bool changed = false;
            foreach (JProperty entry in updated.Properties())
            {
                if (!(entry.Value is JObject item) || !IsUnknownPrice(item)) continue;
                var old = saved?[entry.Name] as JObject;
                if (old?["ducats"] != null && (string)item["ducats"] == "0" && (string)old["ducats"] != "0")
                {
                    item["ducats"] = old["ducats"];
                    changed = true;
                }
                if (old != null && !IsUnknownPrice(old))
                {
                    item["plat"] = old["plat"];
                    item["volume"] = old["volume"];
                    kept++;
                }
                else if ((string)item["plat"] != "-1")
                {
                    item["plat"] = -1;
                    unknown++;
                }
            }
            if (!changed && kept + unknown == 0) return;
            // The same form as Data.SaveDatabase.
            File.WriteAllText(stagedPath,
                Newtonsoft.Json.JsonConvert.SerializeObject(updated, Newtonsoft.Json.Formatting.Indented));
            WFInfoMain.AddLog(
                $"data update: no new price for {kept + unknown} item(s): {kept} keep their saved price, {unknown} are -1");
        }

        /// <summary>The saved market data, or null when it is missing or damaged.</summary>
        private static JObject ReadSaved(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return JObject.Parse(File.ReadAllText(path));
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return null;
            }
        }

        private static bool IsUnknownPrice(JObject item) =>
            (string)item["plat"] == "-1" ||
            ((string)item["plat"] == "999" && (string)item["volume"] == "0");

        private static void Publish(string staging, string appDir)
        {
            foreach (string file in Saved(staging))
            {
                string target = Path.Combine(appDir, Path.GetFileName(file));
                if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                    continue;
                File.Move(file, target, overwrite: true);
            }
        }

        /// <summary>
        /// Points every path of this Data object into the staging folder. Why
        /// reflection: the paths are private, and WFInfo/ stays unchanged. It
        /// throws, before any write, when an upstream change moved them.
        /// </summary>
        private static void Redirect(Data data, string appDir, string staging)
        {
            var moved = new HashSet<string>(StringComparer.Ordinal);
            foreach (FieldInfo field in typeof(Data).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.FieldType != typeof(string) || !(field.GetValue(data) is string path)) continue;
                if (path != appDir && !path.StartsWith(appDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    continue;
                field.SetValue(data, staging + path.Substring(appDir.Length));
                moved.Add(field.Name);
            }
            string[] missing = PathFields.Where(name => !moved.Contains(name)).ToArray();
            if (missing.Length > 0)
                throw new InvalidOperationException(
                    "the data paths changed, an update would write the saved files in place: " + string.Join(", ", missing));
        }

        private static void UseHandler(Data data, HttpMessageHandler handler)
        {
            FieldInfo field = typeof(Data).GetField("client", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Data has no HTTP client field");
            var client = new HttpClient(handler, disposeHandler: false);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WFInfo/" + WFInfoMain.BuildVersion);
            field.SetValue(data, client);
        }
    }
}
