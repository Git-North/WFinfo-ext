// The stand-in plugin on a real Unix socket, so a test goes through the C
// interface and the overlay client as a watch does. Why temporary: no test may
// reach the real plugin. [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WFInfo.Scan;
using WFInfo.Tests.ScanPasses;
using Xunit;

namespace WFInfo.Headless.Tests
{
    /// <summary>One request line in, one answer line out, as the plugin does.</summary>
    internal sealed class PluginSocket : IDisposable
    {
        private readonly TempDir _dir = new TempDir();
        private readonly Socket _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly Thread _server;
        private volatile bool _stopping;

        public PluginSocket()
        {
            Path = _dir.File("p.sock");
            _listener.Bind(new UnixDomainSocketEndPoint(Path));
            _listener.Listen(8);
            _server = new Thread(Serve) { IsBackground = true };
            _server.Start();
        }

        public string Path { get; }

        public PluginStandIn Plugin { get; } = new PluginStandIn();

        private void Serve()
        {
            while (true)
            {
                try
                {
                    using Socket client = _listener.Accept();
                    if (_stopping) return;
                    using var stream = new NetworkStream(client);
                    string line = new StreamReader(stream, new UTF8Encoding(false)).ReadLine();
                    if (line == null) continue;
                    OverlayPinResult result = Plugin.Send((string)JObject.Parse(line)["cmd"]).Result;
                    byte[] answer = Encoding.UTF8.GetBytes(result.Reply.ToString(Formatting.None) + "\n");
                    stream.Write(answer, 0, answer.Length);
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
                {
                    return; // disposed
                }
                catch (IOException)
                {
                    // the client went away; serve the next one
                }
            }
        }

        /// <summary>
        /// Wakes the blocked accept with a connection of our own, then closes.
        /// Why: closing a listening Unix socket under a blocked accept hung the
        /// test run here. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        public void Dispose()
        {
            _stopping = true;
            using (var wake = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                try
                {
                    wake.Connect(new UnixDomainSocketEndPoint(Path));
                }
                catch (SocketException)
                {
                    // the server thread already ended
                }
            }
            _server.Join(TimeSpan.FromSeconds(5));
            _listener.Dispose();
            _dir.Dispose();
        }
    }

    /// <summary>Linux and macOS with the overlay client built (it needs cargo).</summary>
    public sealed class OverlayClientFactAttribute : FactAttribute
    {
        public OverlayClientFactAttribute() => Skip = Needs.Unix ?? Needs.OverlayClient;
    }

    /// <summary>A real watch process: macOS, the sandbox app-data folder and the overlay client.</summary>
    public sealed class MacWatchFactAttribute : FactAttribute
    {
        public MacWatchFactAttribute() => Skip = Needs.Mac ?? Needs.Sandbox ?? Needs.OverlayClient;
    }
}
