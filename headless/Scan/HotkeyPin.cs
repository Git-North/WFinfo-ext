// The pin after a scan started by the hotkey. Why its own class: such a scan has
// no screen-end line in EE.log, so a time takes the pin off. The pin rules
// themselves (the user's own pin, the marker, retries) stay in OverlayAutoPin.
// [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WFInfo.Scan
{
    /// <summary>
    /// Pins for a hotkey scan that found names, and unpins after the time in
    /// the settings. A later such scan starts the time again. It owns only the
    /// pins it made: the watch is another process with its own OverlayAutoPin,
    /// and each leaves a window that is already pinned to whoever pinned it.
    /// [Claude Sonnet 5.5, 2026-11-30]
    /// </summary>
    internal sealed class HotkeyPin
    {
        private readonly OverlayAutoPin _pin;
        private readonly Func<ExtSettings> _settings;
        private readonly Action<ScanResult, string, string> _warn;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly object _gate = new object();

        private CancellationTokenSource _running;
        private Task _timer = Task.CompletedTask;
        private bool _stopped;

        /// <param name="settings">Reads the settings now.</param>
        /// <param name="warn">Called with a scan's record, the code and the detail of a settings warning.</param>
        /// <param name="delay">The clock; a test gives its own.</param>
        public HotkeyPin(OverlayAutoPin pin, Func<ExtSettings> settings, Action<ScanResult, string, string> warn,
            Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            _pin = pin;
            _settings = settings;
            _warn = warn;
            _delay = delay ?? Task.Delay;
        }

        /// <summary>
        /// A hotkey scan was recorded. Without names, or with the pin setting
        /// off, nothing changes, a running time included.
        /// [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        public void OnScan(ScanResult record)
        {
            // The automatic scan's own condition, with nothing published before.
            if (!ScanNews.FoundNewNames(null, record)) return;
            lock (_gate)
            {
                if (_stopped) return;
                ExtSettings settings = _settings();
                if (!settings.OverlayPin) return;
                if (settings.WarningCode != null) _warn(record, settings.WarningCode, settings.WarningDetail);
                EndRunning();
                _running = new CancellationTokenSource();
                _pin.PinAgain(record);
                _timer = ReleaseAfterAsync(TimeSpan.FromSeconds(settings.OverlayPinSeconds), _running.Token);
            }
        }

        /// <summary>Completes when the running time has ended or was replaced.</summary>
        internal Task TimerAsync()
        {
            lock (_gate) return _timer;
        }

        /// <summary>Ends the time and unpins ours now; later scans are ignored.</summary>
        public Task StopAsync()
        {
            lock (_gate)
            {
                _stopped = true;
                EndRunning();
            }
            return _pin.FlushAsync();
        }

        /// <summary>
        /// Cancels and frees the running time; only inside the lock. Its token
        /// still says "cancelled" afterwards, which <see cref="ReleaseAfterAsync"/>
        /// reads. [Claude Opus 5.5, 2026-11-30]
        /// </summary>
        private void EndRunning()
        {
            _running?.Cancel();
            _running?.Dispose();
            _running = null;
        }

        /// <summary>
        /// One scan id per input line, until the input ends or <paramref name="stop"/>
        /// is cancelled; then ours is unpinned. A line that does not name the latest
        /// record is ignored: another scan replaced it. Why the read is on another
        /// thread: a console read cannot be cancelled. [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        public async Task ServeAsync(TextReader input, Func<ScanResult> latest, CancellationToken stop)
        {
            var stopped = new TaskCompletionSource();
            using (stop.Register(() => stopped.TrySetResult()))
            {
                try
                {
                    while (true)
                    {
                        Task<string> read = Task.Run(input.ReadLine, CancellationToken.None);
                        if (await Task.WhenAny(read, stopped.Task).ConfigureAwait(false) != read) break;
                        string line = await read.ConfigureAwait(false);
                        if (line == null) break;
                        ScanResult record = latest();
                        if (record?.ScanId != null && record.ScanId == line.Trim()) OnScan(record);
                    }
                }
                finally
                {
                    await StopAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Unpins when the time is over. The check inside the lock stops a time
        /// that a newer scan replaced just as it ended. [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        private async Task ReleaseAfterAsync(TimeSpan time, CancellationToken replaced)
        {
            try
            {
                await _delay(time, replaced).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            lock (_gate)
            {
                if (!replaced.IsCancellationRequested) _pin.OnRewardScreenEnded();
            }
        }
    }
}
