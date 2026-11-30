using System;
using System.Threading;
using System.Threading.Tasks;
using WFInfo.Errors;

namespace WFInfo.Scan
{
    /// <summary>
    /// Pins the overlay window while a reward screen with new names is up, in
    /// the watch only (a manual scan has no screen-end line to unpin on).
    ///
    /// Rules: pin only when the "overlayPin" setting is on and the published
    /// record shows names that this screen has not pinned for yet. Ask first
    /// (`list`): a window that is already pinned gets no pin. Unpin when EE.log
    /// shows the screen ended, and before the watch ends, whenever our pin is
    /// on or may be on: a pin whose answer was lost counts. An unpin that fails
    /// is tried again, then kept for the next screen end and the exit. An answer
    /// that the window or Steam is gone forgets the pin instead: a later unpin
    /// could take a pin the user made. A marker
    /// on disk lets the next watch undo the pin of one that crashed. Calls run
    /// one after another in the background, so a pin finishes before its unpin
    /// and the scan never waits. A failure never fails a scan: it is reported
    /// through the callback. [Claude Sonnet 5.5, 2026-11-30]
    /// </summary>
    internal sealed class OverlayAutoPin
    {
        private const string ListCommand = "list";
        private const string PinCommand = "pin";
        private const string UnpinCommand = "unpin";

        /// <summary>Catalog code: the marker could not be written, so nothing was pinned.</summary>
        private const string MarkerFailedCode = "DAT-005";

        /// <summary>The longest the watch waits for the pin calls before it ends.</summary>
        private static readonly TimeSpan DefaultFlushLimit = TimeSpan.FromSeconds(15);

        /// <summary>What we know about a pin of ours. Used only inside the call chain.</summary>
        private enum PinState
        {
            /// <summary>No pin of ours is on.</summary>
            None,

            /// <summary>The plugin said that our pin changed the window.</summary>
            Ours,

            /// <summary>A pin was sent and may have happened.</summary>
            Unknown,
        }

        private readonly Func<bool> _enabled;
        private readonly Func<string, Task<OverlayPinResult>> _send;
        private readonly Action<string, OverlayPinResult, ScanResult> _onFailure;
        private readonly IOverlayPinMarker _marker;
        private readonly TimeSpan[] _retryWaits;
        private readonly TimeSpan _flushLimit;
        private readonly object _gate = new object();

        private ScanResult _screen;
        private Task _chain = Task.CompletedTask;
        private PinState _state = PinState.None;

        /// <param name="enabled">Reads the "overlayPin" setting now.</param>
        /// <param name="send">Sends "list", or "pin" or "unpin" for the browser window.</param>
        /// <param name="onFailure">Called with the command, the failed answer and the record that caused a pin (null for an unpin).</param>
        /// <param name="marker">The on-disk note that a pin of ours may be on.</param>
        /// <param name="retryWaits">Waits before each further try of a failed unpin.</param>
        /// <param name="flushLimit">The longest <see cref="FlushAsync"/> waits.</param>
        public OverlayAutoPin(Func<bool> enabled, Func<string, Task<OverlayPinResult>> send,
            Action<string, OverlayPinResult, ScanResult> onFailure, IOverlayPinMarker marker,
            TimeSpan[] retryWaits = null, TimeSpan? flushLimit = null)
        {
            _enabled = enabled;
            _send = send;
            _onFailure = onFailure;
            _marker = marker;
            _retryWaits = retryWaits ?? new[] { TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2) };
            _flushLimit = flushLimit ?? DefaultFlushLimit;
        }

        /// <summary>A watch record was published.</summary>
        public void OnPublished(ScanResult record)
        {
            if (!ScanNews.FoundNewNames(_screen, record) || !_enabled()) return;
            _screen = record;
            Enqueue(() => PinAsync(record));
        }

        /// <summary>
        /// A hotkey scan: as <see cref="OnPublished"/>, but the same names count
        /// again. Why: each press asks for the window, also after the user took it
        /// off; `list` still protects a window that is pinned. [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        public void PinAgain(ScanResult record)
        {
            _screen = null;
            OnPublished(record);
        }

        /// <summary>EE.log says the reward screen is over (or a hotkey pin's time is).</summary>
        public void OnRewardScreenEnded()
        {
            _screen = null;
            Enqueue(() => UnpinAsync(_retryWaits));
        }

        /// <summary>
        /// At watch start: when a watch that no longer runs left its marker, one
        /// try to unpin, also with the setting now off, because the pin is our
        /// own to clean up. If it fails, the next screen end and the exit try
        /// again. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        public void RecoverAfterCrash() => Enqueue(() =>
        {
            if (!_marker.LeftByDeadRun()) return Task.CompletedTask;
            _state = PinState.Unknown;
            return UnpinAsync(Array.Empty<TimeSpan>());
        });

        /// <summary>
        /// Called before the watch ends: unpins ours and waits, but not longer
        /// than the flush limit. A plugin call that hangs cannot hold the exit;
        /// the marker then stays for the next watch. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        public async Task FlushAsync()
        {
            OnRewardScreenEnded();
            Task chain = IdleAsync();
            using (var stop = new CancellationTokenSource())
            {
                Task first = await Task.WhenAny(chain, Task.Delay(_flushLimit, stop.Token)).ConfigureAwait(false);
                stop.Cancel();
                if (first != chain)
                    Main.AddLog("Overlay calls did not finish in time; the pin marker stays for the next watch");
            }
        }

        /// <summary>Completes when the calls queued so far are done. It never faults.</summary>
        internal Task IdleAsync()
        {
            lock (_gate) return _chain;
        }

        private void Enqueue(Func<Task> step)
        {
            lock (_gate)
            {
                _chain = RunAfterAsync(_chain, step);
            }
        }

        /// <summary>
        /// Runs a step after the one before it. Why it catches all: a failed step
        /// must not stop the later ones, the unpin above all.
        /// [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        private static async Task RunAfterAsync(Task previous, Func<Task> step)
        {
            await previous.ConfigureAwait(false);
            await Task.Yield();
            try
            {
                await step().ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Main.AddLog($"Overlay step failed: {ErrorCatalog.ForException(ex).Code} {ex.Message}");
            }
        }

        /// <summary>Asks, records the marker, pins, and notes what is known afterwards. [Claude Sonnet 5.5, 2026-11-29]</summary>
        private async Task PinAsync(ScanResult record)
        {
            OverlayPinResult list = await SendAsync(ListCommand).ConfigureAwait(false);
            if (!list.Ok)
            {
                if (SaysOursIsGone(list.ErrorCode)) Forget();
                // Without the list, a pin could not tell the user's window from a free one.
                Report(PinCommand, list, record);
                return;
            }

            bool? pinned = list.Pinned(OverlayPin.Browser);
            if (pinned == true) return; // the user's, or ours that is still on
            if (pinned == false) Forget(); // whatever we had is off now

            string markerError = _marker.Write();
            if (markerError != null)
            {
                Main.AddLog("Overlay not pinned, the pin marker was not written: " + markerError);
                ErrorInfo info = ErrorCatalog.Get(MarkerFailedCode);
                Report(PinCommand, OverlayPinResult.Failure(info.Code, info.Name, info.Title), record);
                return;
            }

            // Unknown before the call: a flush that gives up must find it so.
            PinState before = _state;
            _state = PinState.Unknown;
            OverlayPinResult result = await SendAsync(PinCommand).ConfigureAwait(false);
            if (result.Ok)
            {
                // changed=false says the window was pinned already, so it does not
                // make the pin ours; a pin that was ours stays ours.
                _state = result.Changed(OverlayPin.Browser) || before == PinState.Ours ? PinState.Ours : PinState.None;
            }
            else if (SaysOursIsGone(result.ErrorCode))
            {
                _state = PinState.None; // the line below deletes the marker
            }
            else if (!MayHaveHappened(result.ErrorCode))
            {
                _state = before;
            }

            if (_state == PinState.None) _marker.Delete();
            if (!result.Ok) Report(PinCommand, result, record);
        }

        /// <summary>
        /// Unpins when our pin is or may be on, with a further try after each
        /// wait. The state stays until the plugin says ok or that ours is gone,
        /// so a later screen end tries again after any other failure. Only the
        /// last failure is reported. [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        private async Task UnpinAsync(TimeSpan[] retryWaits)
        {
            if (_state == PinState.None) return;

            OverlayPinResult result = await SendAsync(UnpinCommand).ConfigureAwait(false);
            foreach (TimeSpan wait in retryWaits)
            {
                if (result.Ok || SaysOursIsGone(result.ErrorCode)) break;
                await Task.Delay(wait).ConfigureAwait(false);
                result = await SendAsync(UnpinCommand).ConfigureAwait(false);
            }

            if (result.Ok || SaysOursIsGone(result.ErrorCode)) Forget();
            if (!result.Ok) Report(UnpinCommand, result, null);
        }

        private void Forget()
        {
            _state = PinState.None;
            _marker.Delete();
        }

        /// <summary>
        /// No socket (PLG-001) or nothing listening (PLG-002): Steam is gone.
        /// PLG-008: the window is not open. Why ours is then forgotten: whatever
        /// is pinned later may be the user's, and a leftover pin of ours is the
        /// smaller harm (the user's rule). Not tested with the real plugin.
        /// [Claude Sonnet 5.5, 2026-11-30]
        /// </summary>
        private static bool SaysOursIsGone(string code) =>
            code == "PLG-001" || code == "PLG-002" || code == "PLG-008";

        /// <summary>
        /// The failures after which the plugin may still have done the pin: no
        /// answer, a late or unreadable one, a socket error, and anything with
        /// no catalog entry. Every other code means the request did not reach
        /// the plugin or the plugin refused it. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        private static bool MayHaveHappened(string code)
        {
            switch (code)
            {
                case "PLG-003":
                case "PLG-004":
                case "PLG-005":
                case "PLG-010":
                case "PLG-011":
                case "PLG-017":
                    return true;
                default:
                    return code == null || code.StartsWith("GEN-", StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// One call. The wrapper does not throw; if something does, it becomes a
        /// failure with its generated code, which counts as "may have happened".
        /// [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        private async Task<OverlayPinResult> SendAsync(string command)
        {
            try
            {
                return await _send(command).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                ErrorInfo info = ErrorCatalog.ForException(ex);
                Main.AddLog($"Overlay {command} threw: {ex.Message}");
                OverlayPinResult failed = OverlayPinResult.Failure(info.Code, info.Name, ex.Message);
                failed.Cause = ex; // the stack would be lost here
                return failed;
            }
        }

        /// <summary>A failing report must not stop the calls after it (the chain runs them in order).</summary>
        private void Report(string command, OverlayPinResult result, ScanResult record)
        {
            try
            {
                _onFailure(command, result, record);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Main.AddLog($"Overlay {command} failed ({result.ErrorCode}) and could not be reported: {ex.Message}");
            }
        }
    }
}
