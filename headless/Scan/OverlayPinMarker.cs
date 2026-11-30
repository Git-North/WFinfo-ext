// The "this pin is ours" note on disk (<app dir>/overlay-pin.json). Why: a watch
// that is killed or crashes cannot unpin, and without a note the next run would
// take the pin still on for the user's own. [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WFInfo.Scan
{
    /// <summary>The pin marker, behind an interface so the pin rules need no disk in a test.</summary>
    internal interface IOverlayPinMarker
    {
        /// <summary>Records that this process is about to pin. Null, or why it could not.</summary>
        string Write();

        /// <summary>Removes the record, unless another running process owns it.</summary>
        void Delete();

        /// <summary>True when a process that no longer runs left a record.</summary>
        bool LeftByDeadRun();
    }

    /// <summary>
    /// The marker file: {"pid":123,"started":"&lt;UTC, ISO 8601&gt;"}, the writing
    /// process. The start time tells a reused process id from the writer.
    /// Known limit: after a crash, a window that the user pinned themself in the
    /// meantime is unpinned once, because the plugin does not say who pinned it.
    /// Two watches at once share the one file; the later pin owns it.
    /// [Claude Sonnet 5.5, 2026-11-29]
    /// </summary>
    internal sealed class OverlayPinMarker : IOverlayPinMarker
    {
        /// <summary>The marker's file name inside the app dir.</summary>
        public const string FileName = "overlay-pin.json";

        /// <summary>Linux derives start times from the boot time, so two reads may differ a little.</summary>
        private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

        private readonly string _path;
        private readonly int _processId;

        public OverlayPinMarker(string path, int? processId = null)
        {
            _path = path;
            _processId = processId ?? Environment.ProcessId;
        }

        /// <summary>Writes a temporary file, then renames it: a crash leaves no half marker.</summary>
        public string Write()
        {
            string temporary = _path + "." + _processId.ToString(CultureInfo.InvariantCulture) + ".new";
            try
            {
                using (Process self = Process.GetCurrentProcess())
                {
                    var marker = new JObject
                    {
                        ["pid"] = _processId,
                        ["started"] = self.StartTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                    };
                    File.WriteAllText(temporary, marker.ToString(Formatting.None));
                }
                File.Move(temporary, _path, overwrite: true);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return ex.Message;
            }
        }

        public void Delete()
        {
            if (TryRead(out int pid, out DateTime started) && pid != _processId && StillRuns(pid, started)) return;
            Remove();
        }

        public bool LeftByDeadRun()
        {
            if (!File.Exists(_path)) return false;
            if (!TryRead(out int pid, out DateTime started))
            {
                // Nothing to act on, and it would be read again at every start.
                Main.AddLog("The overlay pin marker is unreadable; deleting it");
                Remove();
                return false;
            }
            // Also for our own process id: after a reboot, a dead writer's id can be ours.
            return !StillRuns(pid, started);
        }

        private bool TryRead(out int pid, out DateTime started)
        {
            pid = 0;
            started = default;
            try
            {
                // Dates stay text, so one parse rule applies.
                var reader = new JsonTextReader(new StringReader(File.ReadAllText(_path)))
                {
                    DateParseHandling = DateParseHandling.None,
                };
                if (!(JToken.ReadFrom(reader) is JObject marker)) return false;
                if (marker["pid"]?.Type != JTokenType.Integer || marker["started"]?.Type != JTokenType.String)
                    return false;
                pid = (int)marker["pid"];
                return DateTime.TryParse((string)marker["started"], CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out started);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is JsonException || ex is OverflowException || ex is InvalidCastException)
            {
                return false;
            }
        }

        /// <summary>
        /// True when the process of the marker runs now. A start time that cannot
        /// be read counts as running: better to leave a pin than to unpin a
        /// window another watch uses.
        /// </summary>
        private static bool StillRuns(int pid, DateTime started)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    if (process.HasExited) return false;
                    return (process.StartTime.ToUniversalTime() - started.ToUniversalTime()).Duration() <= StartTolerance;
                }
            }
            catch (ArgumentException)
            {
                return false; // no such process
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception ||
                                       ex is NotSupportedException)
            {
                return true;
            }
        }

        private void Remove()
        {
            try
            {
                File.Delete(_path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Main.AddLog("Could not delete the overlay pin marker: " + ex.Message);
            }
        }
    }
}
