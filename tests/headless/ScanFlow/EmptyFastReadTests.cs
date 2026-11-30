// A reward screen that Vision's fast mode cannot read (small UI scales) must be
// answered in the same loop turn by the accurate read of the same capture, not
// when the wait budget is spent. Why a fake helper: it gives each read its own
// answer, so the test sees which reads ran. [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.MacOS;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Headless.Tests
{
    public sealed class EmptyFastReadTests : IClassFixture<RewardScreen>, IDisposable
    {
        private readonly RewardScreen _screen;
        private readonly EnvScope _env = new EnvScope(
            ("WFINFO_OCR_ENGINE", null), ("WFINFO_DATA_DIR", null), ("WFINFO_VISION_DEVICE", null),
            ("WFINFO_EE_LOG", null), (MacHelper.Variable, null));

        public EmptyFastReadTests(RewardScreen screen)
        {
            _screen = screen;
            if (Sandbox.Active) Sandbox.ResetAppDir();
        }

        public void Dispose() => _env.Dispose();

        /// <summary>One live two-pass scan against the stand-in helper.</summary>
        private async Task<(int Exit, string Output)> Scan(FakeCaptureHelper fake, string waitSeconds)
        {
            _env.Set(MacHelper.Variable, fake.Path);
            using var console = new ConsoleCapture();
            int exit = await HeadlessProgram.Main(new[]
                { "--scan", "--two-pass", "--no-notify", "--wait", waitSeconds, "--ui-scale", "0.9" });
            return (exit, console.ToString());
        }

        private static JObject[] History() =>
            Directory.GetFiles(ScanPaths.ScansDir, "scan-*.json").OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => JObject.Parse(File.ReadAllText(f))).ToArray();

        private static string[] Leftovers() =>
            Directory.GetFiles(ScanPaths.ScansDir, "capture-*")
                .Concat(Directory.GetFiles(ScanPaths.ScansDir, "*.tmp")).ToArray();

        private static string Argument(string call, string name) =>
            Regex.Match(call, name + " (.*?\\.png)").Groups[1].Value;

        /// <summary>Every fast read is followed at once by one accurate read of its own capture.</summary>
        private static int AssertPairs(string[] calls)
        {
            Assert.True(calls.Length >= 2 && calls.Length % 2 == 0, string.Join("\n", calls));
            for (int i = 0; i < calls.Length; i += 2)
            {
                Assert.Contains("--fast", calls[i]);
                Assert.DoesNotContain("--fast", calls[i + 1]);
                Assert.NotEmpty(Argument(calls[i], "--save"));
                Assert.Equal(Argument(calls[i], "--save"), Argument(calls[i + 1], "--file"));
            }
            return calls.Length / 2;
        }

        [MacSandboxFact]
        public async Task The_accurate_read_answers_in_the_first_turn_as_the_deep_record()
        {
            using var fake = new FakeCaptureHelper();
            fake.Answer("fast", _screen.Reading, withLines: false);
            fake.Answer("file", _screen.Reading, withLines: true);

            (int exit, string output) = await Scan(fake, "5");

            Assert.True(exit == 0, output);
            Assert.Equal(1, AssertPairs(fake.Calls("rewards")));
            JObject record = Assert.Single(History());
            Assert.Equal("deep", (string)record["Stage"]);
            Assert.Equal(RewardScreen.Parts, record["Choices"].Select(c => (string)c["Part"]).ToArray());
            Assert.StartsWith("capture of ", File.ReadAllText(ScanPaths.ScreenshotPng));
            Assert.Empty(Leftovers());
        }

        [MacSandboxFact]
        public async Task A_screen_with_nothing_on_it_is_read_accurately_every_turn_and_published_once()
        {
            using var fake = new FakeCaptureHelper();
            fake.Answer("fast", _screen.Reading, withLines: false);
            fake.Answer("file", _screen.Reading, withLines: false);

            (int exit, string output) = await Scan(fake, "1");

            Assert.True(exit == 0, output);
            // Two displays per turn, and no extra accurate read after the loop.
            Assert.True(AssertPairs(fake.Calls("rewards")) >= 2, output);
            JObject record = Assert.Single(History());
            Assert.Equal("deep", (string)record["Stage"]);
            Assert.Empty(record["Choices"]);
            Assert.Equal("SCN-001", (string)record["ErrorCode"]);
            Assert.True(File.Exists(ScanPaths.ScreenshotPng));
            Assert.Empty(Leftovers());
        }

        // Fails if a deep pass with a GEN- code writes no crash report: errors/AGENTS.md
        // promises one for every GEN- code. [Claude Sonnet 5.5, 2026-11-30]
        [MacSandboxFact]
        public async Task An_uncoded_deep_failure_after_a_good_fast_read_has_a_crash_report()
        {
            using var fake = new FakeCaptureHelper();
            fake.Answer("fast", _screen.Reading, withLines: true);
            fake.Write("fail-file", "the accurate read broke");

            (int exit, string output) = await Scan(fake, "5");

            Assert.True(exit == 0, output);
            JObject record = History().Last();
            string report = (string)record["CrashReport"];
            Assert.NotNull(report);
            Assert.Contains("(GEN-", (string)record["Notice"]);
            Assert.EndsWith("; crash report: " + report, (string)record["Notice"]);
            Assert.Equal(Path.GetFileName(report), Path.GetFileName(Assert.Single(
                Directory.GetFiles(Path.Combine(Sandbox.AppDir, "crash-reports")))));
        }

        [MacSandboxFact]
        public async Task A_failing_accurate_read_keeps_looking_and_its_failure_reaches_the_record()
        {
            using var fake = new FakeCaptureHelper();
            fake.Answer("fast", _screen.Reading, withLines: false);
            fake.Write("fail-file", "the accurate read broke");

            (int exit, string output) = await Scan(fake, "1");

            Assert.True(exit == 1, output);
            Assert.True(AssertPairs(fake.Calls("rewards")) >= 2, output);
            JObject record = Assert.Single(History());
            Assert.Equal("deep", (string)record["Stage"]);
            Assert.Contains("the accurate read broke", (string)record["Error"]);
            Assert.Empty(Leftovers());
        }

        [MacSandboxFact]
        public async Task A_fast_read_that_fails_after_capturing_is_read_accurately_too()
        {
            using var fake = new FakeCaptureHelper();
            fake.Write("fast.json", """{"saved":"__SAVE__"}""");
            fake.Answer("file", _screen.Reading, withLines: true);

            (int exit, string output) = await Scan(fake, "5");

            Assert.True(exit == 0, output);
            Assert.Equal(1, AssertPairs(fake.Calls("rewards")));
            Assert.Equal(4, Assert.Single(History())["Choices"].Count());
            Assert.Empty(Leftovers());
        }

        [MacSandboxFact]
        public async Task Captures_of_reads_that_both_fail_are_deleted()
        {
            using var fake = new FakeCaptureHelper();
            fake.Write("fast.json", """{"saved":"__SAVE__"}""");
            fake.Write("fail-file", "the accurate read broke");

            (int exit, string output) = await Scan(fake, "1");

            Assert.True(exit == 1, output);
            Assert.Contains("the accurate read broke", (string)Assert.Single(History())["Error"]);
            Assert.Empty(Leftovers());
        }
    }
}
