// The crash marker on disk. A wrong "left by a dead run" answer either unpins a
// window while another watch uses it, or leaves a crash's pin on for ever.
// Why no sandbox: the marker takes its path. [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json.Linq;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Tests.ScanPasses
{
    public sealed class OverlayPinMarkerTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "wfinfo-marker-" + Guid.NewGuid().ToString("N"));
        private readonly string _path;

        public OverlayPinMarkerTests()
        {
            Directory.CreateDirectory(_dir);
            _path = Path.Combine(_dir, "overlay-pin.json");
        }

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        private void Leave(int pid, DateTime startedUtc) =>
            File.WriteAllText(_path, new JObject { ["pid"] = pid, ["started"] = startedUtc.ToString("o") }.ToString());

        private static DateTime StartOfThisProcess()
        {
            using Process self = Process.GetCurrentProcess();
            return self.StartTime.ToUniversalTime();
        }

        [Fact]
        public void OurOwnMarkerIsNotACrashAndIsDeletedByUs()
        {
            var marker = new OverlayPinMarker(_path);
            Assert.False(marker.LeftByDeadRun());

            Assert.Null(marker.Write());

            Assert.Equal(Environment.ProcessId, (int)JObject.Parse(File.ReadAllText(_path))["pid"]);
            Assert.False(marker.LeftByDeadRun());
            Assert.Single(Directory.GetFiles(_dir)); // no temporary file left
            marker.Delete();
            Assert.False(File.Exists(_path));
        }

        [Fact]
        public void AProcessThatIsGoneLeftIt()
        {
            Leave(int.MaxValue - 7, DateTime.UtcNow.AddHours(-1));
            Assert.True(new OverlayPinMarker(_path).LeftByDeadRun());
        }

        [Fact]
        public void AReusedProcessIdIsNotTheOwner()
        {
            Leave(Environment.ProcessId, StartOfThisProcess().AddDays(-1));
            Assert.True(new OverlayPinMarker(_path).LeftByDeadRun());
        }

        [Fact]
        public void AnotherRunningOwnerKeepsItsMarker()
        {
            // Seen from another process id, this test process is "the other watch".
            Leave(Environment.ProcessId, StartOfThisProcess());
            var other = new OverlayPinMarker(_path, processId: Environment.ProcessId + 1);

            Assert.False(other.LeftByDeadRun());
            other.Delete();
            Assert.True(File.Exists(_path));
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("{}")]
        [InlineData("[1]")]
        public void AnUnreadableMarkerIsDeleted(string text)
        {
            File.WriteAllText(_path, text);

            Assert.False(new OverlayPinMarker(_path).LeftByDeadRun());
            Assert.False(File.Exists(_path));
        }

        [Fact]
        public void AMarkerThatCannotBeWrittenSaysWhy()
        {
            var marker = new OverlayPinMarker(Path.Combine(_dir, "no-such-folder", "overlay-pin.json"));
            Assert.False(string.IsNullOrEmpty(marker.Write()));
        }
    }
}
