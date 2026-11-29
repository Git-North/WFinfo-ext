// What the runner records for a failed overlay call. [Claude Sonnet 5.5, 2026-11-30]

using System.IO;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Headless.Tests
{
    public sealed class OverlayReportTests
    {
        private static string[] Reports()
        {
            string dir = Path.Combine(Sandbox.AppDir, "crash-reports");
            return Directory.Exists(dir) ? Directory.GetFiles(dir) : new string[0];
        }

        // Fails if a GEN- overlay failure leaves no report, or a known code leaves one.
        // [Claude Sonnet 5.5, 2026-11-30]
        [SandboxFact]
        public void Only_a_generated_code_gets_a_crash_report()
        {
            Sandbox.ResetAppDir();
            var runner = new ScanRunner(null, null, null, null, null, null);
            using var console = new ConsoleCapture();

            runner.ReportOverlayFailure("pin", OverlayPinResult.Parse(
                """{"ok":false,"error":{"code":"PLG-001","name":"Vacancy","message":"no socket"}}"""), null);
            Assert.Empty(Reports());

            runner.ReportOverlayFailure("pin", OverlayPinResult.Parse(
                """{"ok":false,"error":{"code":"GEN-0a1b2c","name":"Heron","message":"panicked"}}"""), null);
            string report = File.ReadAllText(Assert.Single(Reports()));
            Assert.Contains("GEN-0a1b2c", report);
            Assert.Contains("Heron", report);
            Assert.Contains("crash report: ", console.ToString());
        }
    }
}
