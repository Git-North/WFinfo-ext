// A watch scan reads a new capture once more after the deep record, to catch
// names that appear late. It may only improve the answer: by then the reward
// screen may be gone. [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.MacOS;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Headless.Tests
{
    public sealed class ExtraPassTests : IClassFixture<RewardScreen>, IDisposable
    {
        private const string RewardLine = "1.0 Script [Info]: Got rewards\n";
        private const string EndLine = "2.0 Script [Info]: Relic timer closed\n";
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        private readonly RewardScreen _screen;
        private readonly TempDir _dir = new TempDir();
        private readonly Func<string, string, bool> _post = Notifier.Post;
        private readonly EnvScope _env = new EnvScope(
            ("WFINFO_OCR_ENGINE", null), ("WFINFO_DATA_DIR", null), ("WFINFO_VISION_DEVICE", null),
            ("WFINFO_EE_LOG", null), (MacHelper.Variable, null));

        public ExtraPassTests(RewardScreen screen)
        {
            _screen = screen;
            if (Sandbox.Active) Sandbox.ResetAppDir();
        }

        public void Dispose()
        {
            Notifier.Post = _post;
            ScanRunner.ExtraPassDeadline = ScanRunner.DefaultExtraPassDeadline;
            _env.Dispose();
            _dir.Dispose();
        }

        /// <summary>The real reading without the lines that hold <paramref name="word"/> (null: all lines).</summary>
        private JObject Without(string word)
        {
            var reading = (JObject)_screen.Reading.DeepClone();
            if (word != null)
                reading["lines"] = new JArray(reading["lines"].Where(line =>
                    ((string)line["text"]).IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0));
            return reading;
        }

        /// <summary>One watch scan: the fast and first deep reads give `first`, the new capture `extra`.</summary>
        private async Task<(JObject[] History, JObject Latest, int LiveAccurate, string Console)> Watch(
            JObject first, JObject extra, string log = RewardLine, bool extraFails = false)
        {
            using var fake = new FakeCaptureHelper();
            fake.Answer("fast", first, withLines: true);
            fake.Answer("file", first, withLines: true);
            foreach (string display in new[] { "display-2", "display-1" })
                fake.Answer(display, extra ?? first, withLines: extra != null);
            if (extraFails) fake.Write("fail-live", "the extra read broke");
            _env.Set(MacHelper.Variable, fake.Path);

            string path = _dir.Write("wf/EE.log", "");
            using var console = new ConsoleCapture();
            Task<int> run = Task.Run(() => HeadlessProgram.Main(new[]
                { "--scan", "--watch", "--once", "--no-notify", "--log", path, "--ui-scale", "0.9" }));
            console.Out.WaitFor("trigger:");
            File.AppendAllText(path, log);
            Assert.True(await run.WaitAsync(Limit) == 0, console.ToString());
            Assert.Empty(Directory.GetFiles(ScanPaths.ScansDir, "capture-*"));
            return (
                Directory.GetFiles(ScanPaths.ScansDir, "scan-*.json").OrderBy(f => f, StringComparer.Ordinal)
                    .Select(f => JObject.Parse(File.ReadAllText(f))).ToArray(),
                JObject.Parse(File.ReadAllText(ScanPaths.LatestScan)),
                fake.Calls("rewards").Count(call => !call.Contains("--file") && !call.Contains("--fast")),
                console.ToString());
        }

        private static string[] Parts(JObject record) => record["Choices"].Select(c => (string)c["Part"]).ToArray();

        [MacSandboxFact]
        public async Task More_parts_replace_the_record_under_the_same_scan_id()
        {
            var seen = await Watch(Without("forma"), Without(null));

            Assert.Equal(1, seen.LiveAccurate);
            Assert.Equal(3, seen.History.Length);
            Assert.Equal(RewardScreen.Parts, Parts(seen.Latest));
            Assert.Single(seen.History.Select(r => (string)r["ScanId"]).Distinct());
        }

        [MacSandboxFact]
        public async Task Other_names_of_the_same_count_replace_the_record()
        {
            var seen = await Watch(Without("forma"), Without("volt"));

            Assert.Contains("Forma Blueprint", Parts(seen.Latest));
            Assert.Equal(3, seen.History.Length);
        }

        [MacSandboxTheory]
        [InlineData("same")]
        [InlineData("fewer")]
        [InlineData("none")]
        [InlineData("error")]
        public async Task Nothing_better_changes_nothing(string result)
        {
            JObject extra = result == "same" ? Without(null) : result == "fewer" ? Without("forma") : null;
            if (result == "none")
            {
                extra = Without(null);
                extra["lines"] = new JArray();
            }

            var seen = await Watch(Without(null), extra, extraFails: result == "error");

            Assert.Equal(1, seen.LiveAccurate);
            Assert.Equal(2, seen.History.Length);
            Assert.Equal(RewardScreen.Parts, Parts(seen.Latest));
            Assert.Null((string)seen.Latest["Notice"]);
            Assert.False((bool)seen.Latest["Stale"]);
        }

        [MacSandboxFact]
        public async Task It_is_skipped_when_the_screen_already_ended()
        {
            var seen = await Watch(Without("forma"), Without(null), log: RewardLine + EndLine);

            Assert.Equal(0, seen.LiveAccurate);
            Assert.Equal(2, seen.History.Length);
        }

        [MacSandboxFact]
        public async Task It_is_skipped_when_it_would_be_late()
        {
            ScanRunner.ExtraPassDeadline = TimeSpan.Zero;

            var seen = await Watch(Without("forma"), Without(null));

            Assert.Equal(0, seen.LiveAccurate);
        }
    }
}
