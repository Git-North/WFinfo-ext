// The wiring between the parts: each test fails when one connection is removed,
// which the unit tests of the parts cannot see. The pin tests run the built
// runner as a watch process against a stand-in capture helper and a temporary
// plugin socket, so they cover Program, the watcher, the signals and the C
// interface. [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.MacOS;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Headless.Tests
{
    public sealed class WiringTests : IClassFixture<RewardScreen>, IDisposable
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

        public WiringTests(RewardScreen screen)
        {
            _screen = screen;
            if (Sandbox.Active) Sandbox.ResetAppDir();
        }

        public void Dispose()
        {
            Notifier.Post = _post;
            _env.Dispose();
            _dir.Dispose();
        }

        private static string Marker => Path.Combine(Sandbox.AppDir, OverlayPinMarker.FileName);

        private static void Settings(bool notifications, bool overlayPin) =>
            File.WriteAllText(Path.Combine(Sandbox.AppDir, ExtSettings.FileName), new JObject
            {
                ["version"] = 1,
                ["notifications"] = notifications,
                ["overlayPin"] = overlayPin,
            }.ToString());

        private FakeCaptureHelper RewardCapture()
        {
            var fake = new FakeCaptureHelper();
            fake.Answer("display-1", _screen.Reading, withLines: true);
            return fake;
        }

        private static async Task Until(Func<bool> condition, string what, Func<string> output)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(watch.Elapsed < Limit, "waited for " + what + "\n" + output());
                await Task.Delay(50);
            }
        }

        /// <summary>The built runner as its own process, so a real signal can reach it.</summary>
        private sealed class WatchProcess : IDisposable
        {
            private readonly Process _process;
            private readonly StringBuilder _output = new StringBuilder();

            public WatchProcess(string helper, string socket, string log, params string[] more)
            {
                string runner = Path.Combine(
                    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "headless-out.txt")).Trim(),
                    "WFInfo.Headless.dll");
                var start = new ProcessStartInfo("dotnet")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                foreach (string argument in new[]
                    { "exec", runner, "--scan", "--watch", "--no-notify", "--cooldown", "0", "--ui-scale", "0.9", "--log", log }
                    .Concat(more))
                    start.ArgumentList.Add(argument);
                // The sandbox HOME is inherited; the socket is always the stand-in's.
                start.Environment[MacHelper.Variable] = helper;
                start.Environment["OVERLAY_AUTOPIN_SOCKET"] = socket;
                _process = Process.Start(start);
                _process.OutputDataReceived += (_, e) => Append(e.Data);
                _process.ErrorDataReceived += (_, e) => Append(e.Data);
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }

            private void Append(string line)
            {
                if (line == null) return;
                lock (_output) _output.AppendLine(line);
            }

            public string Output
            {
                get { lock (_output) return _output.ToString(); }
            }

            public Task Ready() => Until(() => Output.Contains("trigger:"), "the watch to start", () => Output);

            public async Task<int> Signal(string name)
            {
                using (Process kill = Process.Start("/bin/kill", new[] { "-" + name, _process.Id.ToString() }))
                    await kill.WaitForExitAsync();
                await _process.WaitForExitAsync().WaitAsync(Limit);
                return _process.ExitCode;
            }

            public void Dispose()
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                _process.Dispose();
            }
        }

        [MacWatchFact]
        public async Task The_watch_pins_new_names_unpins_at_the_screen_end_and_on_SIGHUP()
        {
            Settings(notifications: false, overlayPin: true);
            using FakeCaptureHelper fake = RewardCapture();
            using var plugin = new PluginSocket();
            string log = _dir.Write("wf/EE.log", "");
            using var watch = new WatchProcess(fake.Path, plugin.Path, log);
            await watch.Ready();
            string Seen() => string.Join(",", plugin.Plugin.Sent) + "\n" + watch.Output;

            File.AppendAllText(log, RewardLine);
            await Until(() => plugin.Plugin.Pinned, "the pin after the scan", Seen);
            Assert.True(File.Exists(Marker), "the pin is recorded");

            File.AppendAllText(log, EndLine);
            await Until(() => !plugin.Plugin.Pinned, "the unpin at the screen end", Seen);

            File.AppendAllText(log, RewardLine);
            await Until(() => plugin.Plugin.Pinned, "the pin on the next screen", Seen);

            int exit = await watch.Signal("HUP");

            Assert.True(exit == 0, Seen());
            Assert.False(plugin.Plugin.Pinned, Seen());
            Assert.False(File.Exists(Marker), Seen());
        }

        [MacWatchFact]
        public async Task The_watch_unpins_what_a_dead_watch_left()
        {
            using FakeCaptureHelper fake = RewardCapture();
            using var plugin = new PluginSocket();
            plugin.Plugin.Pinned = true;
            File.WriteAllText(Marker, """{"pid":2147483000,"started":"2026-11-29T10:00:00.0000000Z"}""");
            using var watch = new WatchProcess(fake.Path, plugin.Path, _dir.Write("wf/EE.log", ""));

            await Until(() => !plugin.Plugin.Pinned && !File.Exists(Marker), "the clean-up at start",
                () => watch.Output);
            Assert.Equal(0, await watch.Signal("TERM"));
            Assert.Equal(new[] { "unpin" }, plugin.Plugin.Sent);
        }

        // The second screenshot replaces the record with the same names read
        // better: if this fails, one reward screen sends two pins.
        // [Claude Sonnet 5.5, 2026-11-30]
        [MacWatchFact]
        public async Task A_better_second_screenshot_with_the_same_names_sends_no_second_pin()
        {
            Settings(notifications: false, overlayPin: true);
            var misspelled = (JObject)_screen.Reading.DeepClone();
            foreach (JToken line in misspelled["lines"])
                line["text"] = ((string)line["text"]).Replace("orma", "0rma").Replace("ORMA", "0RMA");
            using var fake = new FakeCaptureHelper();
            fake.Answer("fast", misspelled, withLines: true);
            fake.Answer("file", misspelled, withLines: true);
            foreach (string display in new[] { "display-1", "display-2" })
                fake.Answer(display, _screen.Reading, withLines: true);
            using var plugin = new PluginSocket();
            string log = _dir.Write("wf/EE.log", "");
            using var watch = new WatchProcess(fake.Path, plugin.Path, log);
            await watch.Ready();

            File.AppendAllText(log, RewardLine);
            await Until(() => Directory.Exists(ScanPaths.ScansDir) &&
                Directory.GetFiles(ScanPaths.ScansDir, "scan-*.json").Length == 3,
                "the second screenshot's record", () => watch.Output);
            Assert.Equal(0, await watch.Signal("TERM")); // the exit waits for the pin calls

            Assert.Equal(1, plugin.Plugin.Count("pin"));
        }

        [MacWatchFact]
        public async Task A_watch_for_one_scan_does_not_pin()
        {
            Settings(notifications: false, overlayPin: true);
            using FakeCaptureHelper fake = RewardCapture();
            using var plugin = new PluginSocket();
            string log = _dir.Write("wf/EE.log", "");
            using var watch = new WatchProcess(fake.Path, plugin.Path, log, "--once");
            await watch.Ready();

            File.AppendAllText(log, RewardLine);
            await Until(() => watch.Output.Contains("saved:"), "the scan", () => watch.Output);
            await Task.Delay(1500); // long enough for a pin call to arrive

            Assert.Empty(plugin.Plugin.Sent);
        }

        [MacSandboxFact]
        public async Task The_notification_switch_decides_for_a_watch_scan()
        {
            using FakeCaptureHelper fake = RewardCapture();
            _env.Set(MacHelper.Variable, fake.Path);
            var posted = new List<string>();
            Notifier.Post = (summary, body) =>
            {
                lock (posted) posted.Add(summary);
                return true;
            };

            async Task<int> WatchOnce(params string[] more)
            {
                string log = _dir.Write("wf/EE.log", "");
                posted.Clear();
                using var console = new ConsoleCapture();
                Task<int> run = Task.Run(() => HeadlessProgram.Main(
                    new[] { "--scan", "--watch", "--once", "--log", log, "--ui-scale", "0.9" }.Concat(more).ToArray()));
                console.Out.WaitFor("trigger:");
                File.AppendAllText(log, RewardLine);
                Assert.True(await run.WaitAsync(Limit) == 0, console.ToString());
                return posted.Count;
            }

            Assert.Equal(0, await WatchOnce()); // the default is off
            Settings(notifications: true, overlayPin: false);
            Assert.Equal(1, await WatchOnce()); // the fast and deep records name the same parts
            Assert.Equal(0, await WatchOnce("--no-notify"));
        }

        // Fails if a broken settings file goes unmentioned again: the pin and the
        // notifications are then off and nothing says why. [Claude Sonnet 5.5, 2026-11-29]
        [MacSandboxFact]
        public async Task A_broken_settings_file_is_named_by_the_watch_and_on_every_record()
        {
            using FakeCaptureHelper fake = RewardCapture();
            _env.Set(MacHelper.Variable, fake.Path);

            async Task<(string Console, string[] Records)> WatchOnce()
            {
                if (Directory.Exists(ScanPaths.ScansDir)) Directory.Delete(ScanPaths.ScansDir, recursive: true);
                string log = _dir.Write("wf/EE.log", "");
                using var console = new ConsoleCapture();
                Task<int> run = Task.Run(() => HeadlessProgram.Main(new[]
                    { "--scan", "--watch", "--once", "--no-notify", "--log", log, "--ui-scale", "0.9" }));
                console.Out.WaitFor("trigger:");
                File.AppendAllText(log, RewardLine);
                Assert.True(await run.WaitAsync(Limit) == 0, console.ToString());
                return (console.ToString(), Directory.GetFiles(ScanPaths.ScansDir, "*.json")
                    .Select(File.ReadAllText).ToArray());
            }

            (string good, string[] goodRecords) = await WatchOnce();
            Assert.DoesNotContain("SET-001", good + string.Concat(goodRecords));

            File.WriteAllText(Path.Combine(Sandbox.AppDir, ExtSettings.FileName), "{");
            (string broken, string[] records) = await WatchOnce();
            Assert.Contains("SET-001 Scroll", broken);
            // latest.json and both history records (fast and deep).
            Assert.Equal(3, records.Length);
            Assert.All(records, record => Assert.Contains("SET-001 Scroll: the settings file is unreadable",
                (string)JObject.Parse(record)["Notice"]));
        }

        [MacSandboxFact]
        public async Task A_capture_that_fails_after_saving_leaves_no_file()
        {
            using var fake = new FakeCaptureHelper();
            fake.Write("fail-after-save", "the capture broke");
            _env.Set(MacHelper.Variable, fake.Path);

            using var console = new ConsoleCapture();
            int exit = await HeadlessProgram.Main(new[] { "--scan", "--no-notify", "--ui-scale", "0.9" });

            Assert.True(exit == 1, console.ToString());
            Assert.Empty(Directory.GetFiles(ScanPaths.ScansDir, "capture-*"));
        }

        [OverlayClientFact]
        public void The_overlay_client_answers_through_the_C_interface()
        {
            using var plugin = new PluginSocket();
            OverlayPinResult Send(string command, string window = null, string socket = null)
            {
                var request = new JObject { ["cmd"] = command, ["socket"] = socket ?? plugin.Path, ["timeoutMs"] = 5000 };
                if (window != null) request["window"] = window;
                return OverlayPin.Send(request);
            }

            Assert.False(Send("list").Pinned(OverlayPin.Browser));

            OverlayPinResult pin = Send("pin", OverlayPin.Browser);
            Assert.True(pin.Ok, pin.Message);
            Assert.True(pin.Changed(OverlayPin.Browser));
            Assert.True(Send("list").Pinned(OverlayPin.Browser));

            OverlayPinResult missing = Send("list", socket: plugin.Path + ".none");
            Assert.False(missing.Ok);
            Assert.Equal("PLG-001", missing.ErrorCode);
        }
    }
}
