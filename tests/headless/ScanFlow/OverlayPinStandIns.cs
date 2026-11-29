// Stand-ins for the Overlay Auto-Pin plugin and the crash marker. Why a stand-in
// with a pin state of its own: the rules are about whether the window ends up
// pinned, which a list of canned answers cannot show.
// [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.Scan;

namespace WFInfo.Tests.ScanPasses
{
    /// <summary>The plugin: one browser window, and failures queued per command.</summary>
    internal sealed class PluginStandIn
    {
        private readonly object _gate = new object();
        private readonly List<string> _sent = new List<string>();
        private readonly List<(string Command, string Code, bool Applied)> _faults =
            new List<(string, string, bool)>();

        public bool Pinned { get; set; }

        /// <summary>False: `list` does not name the browser (it is not open).</summary>
        public bool Listed { get; set; } = true;

        public string[] Sent
        {
            get { lock (_gate) return _sent.ToArray(); }
        }

        public int Count(string command) => Sent.Count(sent => sent == command);

        /// <summary>
        /// The next <paramref name="times"/> calls of a command fail with
        /// <paramref name="code"/> ("throw": the call itself throws).
        /// <paramref name="applied"/>: the plugin did it all the same.
        /// </summary>
        public void Fail(string command, string code, bool applied = false, int times = 1)
        {
            lock (_gate)
                for (int i = 0; i < times; i++) _faults.Add((command, code, applied));
        }

        public Task<OverlayPinResult> Send(string command)
        {
            lock (_gate)
            {
                _sent.Add(command);
                int at = _faults.FindIndex(fault => fault.Command == command);
                if (at >= 0)
                {
                    (_, string code, bool applied) = _faults[at];
                    _faults.RemoveAt(at);
                    if (applied) Apply(command);
                    if (code == "throw") throw new TimeoutException("the stand-in threw");
                    return Task.FromResult(OverlayPinResult.Failure(code, "Stand-in", "stand-in failure"));
                }

                var reply = new JObject { ["ok"] = true };
                if (command == "list")
                {
                    var windows = new JArray();
                    if (Listed) windows.Add(new JObject { ["window"] = "browser", ["pinned"] = Pinned });
                    reply["windows"] = windows;
                }
                else
                {
                    reply["results"] = new JArray(new JObject { ["window"] = "browser", ["changed"] = Apply(command) });
                }
                return Task.FromResult(OverlayPinResult.Parse(
                    new JObject { ["ok"] = true, ["reply"] = reply }.ToString()));
            }
        }

        private bool Apply(string command)
        {
            bool target = command == "pin";
            if (command == "list" || Pinned == target) return false;
            Pinned = target;
            return true;
        }
    }

    /// <summary>The crash marker without a disk.</summary>
    internal sealed class MarkerStandIn : IOverlayPinMarker
    {
        public bool Present { get; private set; }
        public bool FromDeadRun { get; set; }
        public string WriteError { get; set; }
        public int Writes { get; private set; }

        public string Write()
        {
            if (WriteError != null) return WriteError;
            Writes++;
            Present = true;
            FromDeadRun = false;
            return null;
        }

        public void Delete()
        {
            Present = false;
            FromDeadRun = false;
        }

        public bool LeftByDeadRun() => FromDeadRun;

        public void LeaveFromDeadRun()
        {
            Present = true;
            FromDeadRun = true;
        }
    }
}
