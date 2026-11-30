// The rules of the pin after a hotkey scan, with a stand-in plugin and a clock
// that the test moves: no socket and no waiting. A failure here means a window
// stays over the game, or one that the user pinned is taken away.
// [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Tests.ScanPasses
{
    /// <summary>A clock that moves only when the test says so.</summary>
    internal sealed class FakeClock
    {
        private readonly List<(TimeSpan Due, TaskCompletionSource Done)> _waits =
            new List<(TimeSpan, TaskCompletionSource)>();
        private TimeSpan _now;

        public Task Delay(TimeSpan time, CancellationToken stop)
        {
            var done = new TaskCompletionSource();
            stop.Register(() => done.TrySetCanceled(stop));
            _waits.Add((_now + time, done));
            return done.Task;
        }

        public void Advance(double seconds)
        {
            _now += TimeSpan.FromSeconds(seconds);
            foreach ((TimeSpan due, TaskCompletionSource done) in _waits.ToArray())
                if (due <= _now) done.TrySetResult();
        }
    }

    public sealed class HotkeyPinTests
    {
        private readonly PluginStandIn _plugin = new PluginStandIn();
        private readonly MarkerStandIn _marker = new MarkerStandIn();
        private readonly FakeClock _clock = new FakeClock();
        private readonly List<string> _failures = new List<string>();
        private readonly List<string> _warnings = new List<string>();
        private string _settings = """{"overlayPin":true}""";

        private OverlayAutoPin AutoPin(Func<bool> enabled = null, IOverlayPinMarker marker = null) =>
            new OverlayAutoPin(
                enabled ?? (() => ExtSettings.Parse(_settings).OverlayPin),
                _plugin.Send,
                (command, result, record) => _failures.Add(command + " " + result.ErrorCode + " " + record?.ScanId),
                marker ?? _marker,
                retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });

        private OverlayAutoPin _auto;

        private HotkeyPin Create()
        {
            _auto = AutoPin();
            return new HotkeyPin(_auto, () => ExtSettings.Parse(_settings),
                (record, code, detail) => _warnings.Add(code + " " + record.ScanId), _clock.Delay);
        }

        private static ScanResult Scan(params string[] parts)
        {
            ScanResult record = ScanNewsTests.Record(parts);
            record.ScanId = "scan-1";
            return record;
        }

        /// <summary>The queued plugin calls are done, after moving the clock.</summary>
        private async Task Settle(HotkeyPin hold, double seconds = 0)
        {
            if (seconds > 0) _clock.Advance(seconds);
            await _auto.IdleAsync();
        }

        private async Task Expire(HotkeyPin hold, double seconds)
        {
            _clock.Advance(seconds);
            await hold.TimerAsync();
            await _auto.IdleAsync();
        }

        [Fact]
        public async Task AScanWithNamesPinsAndUnpinsAtTheSetTime()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 14.9);
            Assert.True(_plugin.Pinned);

            await Expire(hold, 0.1);

            Assert.Equal(new[] { "list", "pin", "unpin" }, _plugin.Sent);
            Assert.False(_plugin.Pinned);
            Assert.False(_marker.Present);
            Assert.Empty(_warnings);
        }

        [Fact]
        public async Task TheSettingGivesTheTime()
        {
            _settings = """{"overlayPin":true,"overlayPinSeconds":40}""";
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 39);
            Assert.True(_plugin.Pinned);

            await Expire(hold, 1);
            Assert.False(_plugin.Pinned);
        }

        [Fact]
        public async Task ABadTimeSettingGives15SecondsAndTheSettingsWarning()
        {
            _settings = """{"overlayPin":true,"overlayPinSeconds":4}""";
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 14);
            Assert.True(_plugin.Pinned);

            await Expire(hold, 1);

            Assert.False(_plugin.Pinned);
            Assert.Equal(new[] { "SET-001 scan-1" }, _warnings);
        }

        // The same names too: the second press asks for a new look at them.
        [Fact]
        public async Task ANewScanWithNamesRestartsTheTime()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 10);
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 14); // 24 s after the first press
            Assert.True(_plugin.Pinned);

            await Expire(hold, 1);

            Assert.False(_plugin.Pinned);
            Assert.Equal(1, _plugin.Count("pin"));
            Assert.Equal(1, _plugin.Count("unpin"));
        }

        [Fact]
        public async Task APinTheUserRemovedComesBackAtTheNextScan()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);
            _plugin.Pinned = false; // the user

            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);

            Assert.True(_plugin.Pinned);
        }

        [Fact]
        public async Task AScanThatFindsNothingNeitherPinsNorUnpinsNorRestarts()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan());
            await Settle(hold);
            Assert.Empty(_plugin.Sent);

            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 10);
            hold.OnScan(Scan());
            await Settle(hold);
            Assert.True(_plugin.Pinned);

            await Expire(hold, 5);
            Assert.False(_plugin.Pinned);
        }

        [Fact]
        public async Task AWindowTheUserPinnedStaysPinned()
        {
            _plugin.Pinned = true;
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);
            await Expire(hold, 15);
            await hold.StopAsync();

            Assert.Equal(new[] { "list" }, _plugin.Sent);
            Assert.True(_plugin.Pinned);
        }

        [Fact]
        public async Task WithTheSettingOffNothingIsSent()
        {
            _settings = """{"overlayPin":false}""";
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await hold.StopAsync();

            Assert.Empty(_plugin.Sent);
        }

        [Fact]
        public async Task TurnedOffDuringTheTimeOurPinStillGoesAtTheFirstDeadline()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 10);
            _settings = """{"overlayPin":false}""";
            hold.OnScan(Scan("Lex Prime Barrel"));

            await Expire(hold, 5);

            Assert.False(_plugin.Pinned);
        }

        [Fact]
        public async Task StoppingBeforeTheTimeUnpins()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold, 3);

            await hold.StopAsync();
            Assert.False(_plugin.Pinned);

            _plugin.Pinned = true; // the user, afterwards
            hold.OnScan(Scan("Lex Prime Barrel"));
            await Expire(hold, 60);
            Assert.Equal(1, _plugin.Count("unpin"));
        }

        [Fact]
        public async Task AFailedPinIsReportedForItsScan()
        {
            _plugin.Fail("pin", "PLG-006");
            HotkeyPin hold = Create();
            ScanResult record = Scan("Forma Blueprint");
            hold.OnScan(record);
            await Settle(hold);

            Assert.Equal(new[] { "pin PLG-006 scan-1" }, _failures);
            Assert.Single(record.Choices);
            Assert.Null(record.Error);
        }

        // The watch's process has its own OverlayAutoPin on the same plugin.
        [Fact]
        public async Task TheHotkeyTimeDoesNotEndTheWatchsPin()
        {
            OverlayAutoPin watch = AutoPin(marker: new MarkerStandIn());
            watch.OnPublished(Scan("Forma Blueprint"));
            await watch.IdleAsync();
            HotkeyPin hold = Create();

            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);
            await Expire(hold, 15);

            Assert.True(_plugin.Pinned);
            Assert.Equal(0, _plugin.Count("unpin"));
            await watch.FlushAsync();
            Assert.False(_plugin.Pinned);
        }

        // The hotkey process owns the pin it made: the watch leaves it, and it
        // still goes at its time.
        [Fact]
        public async Task TheWatchsEndLineLeavesTheHotkeyPinToItsTime()
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);
            OverlayAutoPin watch = AutoPin(marker: new MarkerStandIn());
            watch.OnPublished(Scan("Forma Blueprint"));
            watch.OnRewardScreenEnded();
            await watch.IdleAsync();
            Assert.Equal(0, _plugin.Count("unpin"));

            await Expire(hold, 15);
            Assert.False(_plugin.Pinned);
        }

        // The watch's rule holds for the hotkey time too: after an answer that the
        // window or Steam is gone, a later pin is the user's. [Claude Sonnet 5.5, 2026-11-30]
        [Theory]
        [InlineData("PLG-001")]
        [InlineData("PLG-002")]
        [InlineData("PLG-008")]
        public async Task AUsersPinMadeAfterTheTimedUnpinFoundOursGoneSurvives(string code)
        {
            _plugin.Fail("unpin", code);
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);
            await Expire(hold, 15);
            Assert.False(_marker.Present);

            _plugin.Pinned = true; // the user, in a new window or a new Steam
            await hold.StopAsync();

            Assert.Equal(1, _plugin.Count("unpin"));
            Assert.True(_plugin.Pinned);
        }

        // A second press that learns ours is gone: its time must not unpin either.
        // [Claude Sonnet 5.5, 2026-11-30]
        [Theory]
        [InlineData("PLG-001")]
        [InlineData("PLG-002")]
        [InlineData("PLG-008")]
        public async Task AfterASecondPressFoundOursGoneTheTimeTakesNoPin(string code)
        {
            HotkeyPin hold = Create();
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);

            _plugin.Fail("list", code);
            hold.OnScan(Scan("Forma Blueprint"));
            await Settle(hold);
            _plugin.Pinned = true; // the user
            await Expire(hold, 15);
            await hold.StopAsync();

            Assert.Equal(0, _plugin.Count("unpin"));
            Assert.True(_plugin.Pinned);
        }

        [Fact]
        public async Task ServingTakesTheNamedScanOnlyAndUnpinsWhenTheInputEnds()
        {
            HotkeyPin hold = Create();
            await hold.ServeAsync(new StringReader("another-scan\n"), () => Scan("Forma Blueprint"),
                CancellationToken.None);
            Assert.Empty(_plugin.Sent);

            await Create().ServeAsync(new StringReader("scan-1\n"), () => Scan("Forma Blueprint"),
                CancellationToken.None);

            Assert.Equal(new[] { "list", "pin", "unpin" }, _plugin.Sent);
        }

        private sealed class SilentReader : TextReader
        {
            public readonly ManualResetEventSlim Release = new ManualResetEventSlim();
            private int _reads;

            public override string ReadLine()
            {
                if (Interlocked.Increment(ref _reads) == 1) return "scan-1";
                Release.Wait();
                return null;
            }
        }

        // Ctrl-C while the input stays open.
        [Fact]
        public async Task AStopSignalUnpinsWhileTheInputIsStillOpen()
        {
            var input = new SilentReader();
            using var stop = new CancellationTokenSource();
            HotkeyPin hold = Create();
            Task serving = hold.ServeAsync(input, () => Scan("Forma Blueprint"), stop.Token);

            stop.Cancel();
            await serving.WaitAsync(TimeSpan.FromSeconds(10));
            input.Release.Set();

            Assert.False(_plugin.Pinned);
        }
    }

    public sealed class OverlayPinSecondsTests
    {
        [Theory]
        [InlineData("{}", 15, false)]
        [InlineData("""{"overlayPinSeconds":5}""", 5, false)]
        [InlineData("""{"overlayPinSeconds":120}""", 120, false)]
        [InlineData("""{"overlayPinSeconds":30.0}""", 30, false)]
        [InlineData("""{"overlayPinSeconds":4}""", 15, true)]
        [InlineData("""{"overlayPinSeconds":121}""", 15, true)]
        [InlineData("""{"overlayPinSeconds":15.5}""", 15, true)]
        [InlineData("""{"overlayPinSeconds":"30"}""", 15, true)]
        [InlineData("""{"overlayPinSeconds":null}""", 15, true)]
        [InlineData("""{"overlayPinSeconds":99999999999999999999999}""", 15, true)]
        public void TheTimeIsAWholeNumberFrom5To120(string json, int seconds, bool warns)
        {
            ExtSettings settings = ExtSettings.Parse(json);

            Assert.Equal(seconds, settings.OverlayPinSeconds);
            Assert.Equal(warns ? "SET-001" : null, settings.WarningCode);
        }

        [Fact]
        public void ABadTimeKeepsTheSwitches()
        {
            ExtSettings settings = ExtSettings.Parse(
                """{"overlayPin":true,"notifications":true,"overlayPinSeconds":0}""");

            Assert.True(settings.OverlayPin);
            Assert.True(settings.Notifications);
        }
    }
}
