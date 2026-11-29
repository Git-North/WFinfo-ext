using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Tests.ScanPasses
{
    /// <summary>
    /// The keep-last-good rule on a temporary scans folder (the publisher takes
    /// its folder as an argument, so no test touches the app dir).
    /// </summary>
    public sealed class ScanPublisherTests : IDisposable
    {
        private static readonly DateTime At1432 = new DateTime(2026, 11, 27, 14, 32, 5, DateTimeKind.Local);
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "wfinfo-passes-" + Guid.NewGuid().ToString("N"));
        private readonly ScanPublisher _publisher;

        public ScanPublisherTests()
        {
            Directory.CreateDirectory(_dir);
            _publisher = new ScanPublisher(_dir, processId: 4242);
        }

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        private ScanResult Publish(ScanResult attempt, string screenshotBytes, out bool kept)
        {
            if (screenshotBytes != null) File.WriteAllText(_publisher.PendingScreenshot, screenshotBytes);
            return _publisher.Publish(attempt, At1432, out kept);
        }

        // A killed scan's screenshot: if this fails, it stays on disk for good, or a
        // live scan's capture (or last.png) is deleted. [Claude Sonnet 5.5, 2026-11-29]
        [Fact]
        public void CapturesOfKilledScansAreDeletedAndOthersStay()
        {
            int dead;
            using (var process = System.Diagnostics.Process.Start("dotnet", "--version"))
            {
                process.WaitForExit();
                dead = process.Id;
            }
            string Touch(string name, int minutesOld = 0)
            {
                string path = Path.Combine(_dir, name);
                File.WriteAllText(path, "x");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesOld));
                return path;
            }
            string orphan = Touch($"capture-{dead}-1.png");
            string ownOld = Touch("capture-4242-1.png", 11);
            string[] kept = { Touch("capture-4242-2.png"), Touch("capture-x-1.png", 11), Touch("last.png", 11),
                Touch($"capture-{dead}-1.png.bak", 11) };

            _publisher.DeleteStalePending();

            Assert.False(File.Exists(orphan));
            Assert.False(File.Exists(ownOld));
            Assert.All(kept, path => Assert.True(File.Exists(path), path));
        }

        private ScanResult Latest() =>
            JsonConvert.DeserializeObject<ScanResult>(File.ReadAllText(_publisher.LatestPath));

        private ScanResult[] History() =>
            Directory.GetFiles(_dir, "scan-*.json").OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => JsonConvert.DeserializeObject<ScanResult>(File.ReadAllText(f))).ToArray();

        [Fact]
        public void NothingFoundKeepsTheLastGoodRecordAndScreenshot()
        {
            ScanResult good = ScanNewsTests.Record("Forma Blueprint");
            good.ScanId = "good";
            Publish(good, "good-png", out bool keptFirst);
            Assert.False(keptFirst);

            ScanResult empty = ScanNewsTests.Record();
            empty.ScanId = "empty";
            ScanResult published = Publish(empty, "empty-png", out bool kept);

            Assert.True(kept);
            Assert.Equal("good", published.ScanId);
            Assert.Equal("Last scan found nothing at 14:32", Latest().Notice);
            Assert.Equal("good", Latest().ScanId);
            Assert.Equal("good-png", File.ReadAllText(_publisher.ScreenshotPath));
            Assert.False(File.Exists(_publisher.PendingScreenshot));
            Assert.False(File.Exists(_publisher.PendingRecord));

            ScanResult[] history = History();
            Assert.Equal(2, history.Length);
            Assert.Equal("empty", history[1].ScanId);
            Assert.Equal("SCN-001", history[1].ErrorCode);
            Assert.Equal("Hollow", history[1].ErrorName);
            Assert.Null(history[1].Error);
            Assert.Null(history[1].Notice);
        }

        [Fact]
        public void FailureNoticeNamesTheCode()
        {
            Publish(ScanNewsTests.Record("Forma Blueprint"), "good-png", out _);
            var failed = new ScanResult { Error = "Screen Recording is off", ErrorCode = "CAP-001", ErrorName = "Shutter" };
            Publish(failed, null, out bool kept);

            Assert.True(kept);
            Assert.Equal("Last scan failed at 14:32: CAP-001 Shutter", Latest().Notice);
            Assert.Equal("CAP-001", History()[1].ErrorCode);
        }

        [Fact]
        public void WithoutAGoodRecordTheEmptyRecordIsPublished()
        {
            ScanResult empty = ScanNewsTests.Record();
            empty.ScanId = "empty";
            Publish(empty, "empty-png", out bool kept);

            Assert.False(kept);
            Assert.Equal("empty", Latest().ScanId);
            Assert.Equal("SCN-001", Latest().ErrorCode);
            Assert.Null(Latest().Notice);
            Assert.Equal("empty-png", File.ReadAllText(_publisher.ScreenshotPath));
        }

        [Fact]
        public void ANewGoodRecordClearsTheNotice()
        {
            Publish(ScanNewsTests.Record("Forma Blueprint"), "a", out _);
            Publish(ScanNewsTests.Record(), "b", out _);
            Assert.NotNull(Latest().Notice);

            ScanResult next = ScanNewsTests.Record("Volt Prime Blueprint");
            next.ScanId = "next";
            Publish(next, "c", out bool kept);

            Assert.False(kept);
            Assert.Equal("next", Latest().ScanId);
            Assert.Null(Latest().Notice);
            Assert.Equal("c", File.ReadAllText(_publisher.ScreenshotPath));
            Assert.Equal(3, History().Length);
        }

        // Late notices: if these fail, the reason a pin failed vanishes when the
        // deep record replaces the fast one. [Claude Sonnet 5.5, 2026-11-29]
        private const string PinFailed = "Overlay pin failed: PLG-001 Doormat";

        private static ScanResult Scan(string scanId, params string[] parts)
        {
            ScanResult record = ScanNewsTests.Record(parts);
            record.ScanId = scanId;
            return record;
        }

        [Fact]
        public void ANoticeAddedBeforeTheDeepRecordStaysOnItAndInItsHistory()
        {
            Publish(Scan("s1", "Forma Blueprint"), "a", out _);
            _publisher.AddNotice("s1", PinFailed);
            ScanResult published = Publish(Scan("s1", "Forma Blueprint"), "b", out _);

            Assert.Equal(PinFailed, Latest().Notice);
            Assert.Equal(PinFailed, published.Notice);
            Assert.Equal(PinFailed, History()[1].Notice);
        }

        [Fact]
        public void ANoticeForARecordNotYetPublishedIsKeptForIt()
        {
            Publish(Scan("s0", "Forma Blueprint"), "a", out _);
            _publisher.AddNotice("s1", PinFailed);
            Assert.Null(Latest().Notice);

            Publish(Scan("s1", "Forma Blueprint"), "b", out _);

            Assert.Equal(PinFailed, Latest().Notice);
        }

        [Fact]
        public void ANoticeAddedAfterTheDeepRecordGoesOnItOnce()
        {
            ScanResult deep = Scan("s1", "Forma Blueprint");
            deep.Notice = "Deep note";
            Publish(deep, "a", out _);

            _publisher.AddNotice("s1", PinFailed);
            _publisher.AddNotice("s1", PinFailed);

            Assert.Equal("Deep note; " + PinFailed, Latest().Notice);
        }

        [Fact]
        public void ADeepRecordWithItsOwnNoticeKeepsBoth()
        {
            Publish(Scan("s1", "Forma Blueprint"), "a", out _);
            _publisher.AddNotice("s1", PinFailed);
            ScanResult deep = Scan("s1", "Forma Blueprint");
            deep.Notice = "Deep pass failed (OCR-001 X); this is the fast result";

            Publish(deep, "b", out _);

            Assert.Equal("Deep pass failed (OCR-001 X); this is the fast result; " + PinFailed, Latest().Notice);
        }

        [Fact]
        public void AFailedDeepRecordThatKeepsTheFastOneKeepsTheNotice()
        {
            Publish(Scan("s1", "Forma Blueprint"), "a", out _);
            _publisher.AddNotice("s1", PinFailed);

            Publish(Scan("s1"), "b", out bool kept);

            Assert.True(kept);
            Assert.Equal("Last scan found nothing at 14:32; " + PinFailed, Latest().Notice);
            Assert.Equal(PinFailed, History()[1].Notice);
        }

        [Fact]
        public void AnotherScansRecordDoesNotGetTheNotice()
        {
            Publish(Scan("s1", "Forma Blueprint"), "a", out _);
            _publisher.AddNotice("s1", PinFailed);

            Publish(Scan("s2", "Volt Prime Blueprint"), "b", out _);

            Assert.Null(Latest().Notice);
            Assert.Null(History()[1].Notice);
        }

        // The Stale mark: if wrong, old prices pass as current, or the reverse.
        // [Claude Sonnet 5.5, 2026-11-29]
        [Fact]
        public void OnlyAKeptRecordOfAnEarlierScanIsStale()
        {
            Publish(Scan("s1", "Forma Blueprint"), "a", out _);
            Assert.False(Latest().Stale);

            Publish(Scan("s2"), "b", out _);
            Assert.True(Latest().Stale);
            Assert.False(History()[1].Stale); // the attempt itself is not old

            // A second miss keeps the same record, still old.
            Publish(Scan("s3"), "c", out _);
            Assert.True(Latest().Stale);

            Publish(Scan("s4", "Volt Prime Blueprint"), "d", out _);
            Assert.False(Latest().Stale);
        }

        [Fact]
        public void AKeptRecordOfTheSameScanIsNotStale()
        {
            ScanResult fast = Scan("s1", "Forma Blueprint");
            ScanResult kept = ScanPublisher.Decide(Scan("s1"), fast, At1432, out bool keptPrevious);

            Assert.True(keptPrevious);
            Assert.False(kept.Stale);
        }

        [Fact]
        public void DecideIsPureAndCopiesThePreviousRecord()
        {
            ScanResult previous = ScanNewsTests.Record("Forma Blueprint");
            ScanResult kept = ScanPublisher.Decide(ScanNewsTests.Record(), previous, At1432, out bool keptPrevious);
            Assert.True(keptPrevious);
            Assert.NotSame(previous, kept);
            Assert.Null(previous.Notice);
            Assert.False(previous.Stale);
            Assert.True(kept.Stale); // no ids to compare: old
            Assert.Equal("Last scan found nothing at 14:32", kept.Notice);
        }
    }
}
