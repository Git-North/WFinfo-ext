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
    /// <summary>
    /// The scan record when the helper's answer lacks something the reward
    /// layout needs: a stand-in helper, the real Rust layout and runner. Such a
    /// record must carry a code; it must not look like a screen without
    /// rewards. [Claude Sonnet 5.5, 2026-11-30]
    /// </summary>
    public sealed class LayoutInputTests : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly EnvScope _env = new EnvScope(
            ("WFINFO_OCR_ENGINE", null), ("WFINFO_DATA_DIR", null), ("WFINFO_VISION_DEVICE", null),
            ("WFINFO_EE_LOG", null), (MacHelper.Variable, null));

        public LayoutInputTests()
        {
            if (Sandbox.Active) Sandbox.ResetAppDir();
        }

        public void Dispose()
        {
            _env.Dispose();
            _dir.Dispose();
        }

        private async Task<(int Exit, JObject Record, string Output)> Scan(string helperAnswer)
        {
            _env.Set(MacHelper.Variable, Helpers.Script(_dir, "cat <<'JSON'\n" + helperAnswer + "\nJSON"));
            string png = _dir.Write("screen.png", "the stand-in helper reads no image");
            using var console = new ConsoleCapture();
            int exit = await HeadlessProgram.Main(new[] { "--scan", "--no-notify", "--file", png, "--ui-scale", "1.0" });
            return (exit, JObject.Parse(File.ReadAllText(ScanPaths.LatestScan)), console.ToString());
        }

        [MacSandboxTheory]
        [InlineData("{\"height\":1080,\"lines\":[]}", "LAY-001", "Tangle")]
        [InlineData("[]", "LAY-001", "Tangle")]
        [InlineData("{\"width\":null,\"height\":1080,\"lines\":[]}", "LAY-003", "Fray")]
        [InlineData("{\"width\":\"wide\",\"height\":1080,\"lines\":[]}", "LAY-003", "Fray")]
        [InlineData("{\"width\":1920,\"height\":1080,\"lines\":null}", "LAY-004", "Splice")]
        [InlineData("{\"width\":1920,\"height\":1080,\"lines\":[{\"text\":\"Forma Blueprint\"}]}", "LAY-005", "Burr")]
        [InlineData("{\"width\":1920,\"height\":1080,\"lines\":[],\"error\":\"no display\"}", "LAY-006", "Hitch")]
        public async Task A_missing_input_is_a_failed_scan_with_its_code(string helperAnswer, string code, string name)
        {
            (int exit, JObject record, string output) = await Scan(helperAnswer);

            Assert.True(exit == 1, output);
            Assert.Equal(code, (string)record["ErrorCode"]);
            Assert.Equal(name, (string)record["ErrorName"]);
            Assert.False(string.IsNullOrWhiteSpace((string)record["ErrorAction"]), output);
            Assert.StartsWith("reward layout: ", (string)record["Error"]);
            Assert.Empty(record["Choices"]);
        }

        [MacSandboxFact]
        public async Task A_screen_without_rewards_stays_a_record_without_error()
        {
            (int exit, JObject record, string output) =
                await Scan("{\"width\":1920,\"height\":1080,\"lines\":[]}");

            Assert.True(exit == 0, output);
            Assert.Equal(JTokenType.Null, record["Error"].Type);
            Assert.Empty(record["Choices"]);
        }
    }
}
