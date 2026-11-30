// A slow warframe.market must not hold back the first answer and the pin. Why a
// handler that answers only when told, and --refresh: every price needs a
// request, and no test waits for a real timeout. [Claude Sonnet 5.5, 2026-11-29]

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WFInfo.MacOS;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Headless.Tests
{
    public sealed class PriceBudgetTests : IClassFixture<RewardScreen>, IDisposable
    {
        private const string RewardLine = "1.0 Script [Info]: Got rewards\n";
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        private readonly RewardScreen _screen;
        private readonly TempDir _dir = new TempDir();
        private readonly SlowMarket _market = new SlowMarket();
        private readonly EnvScope _env = new EnvScope(
            ("WFINFO_OCR_ENGINE", null), ("WFINFO_DATA_DIR", null), ("WFINFO_VISION_DEVICE", null),
            ("WFINFO_EE_LOG", null), (MacHelper.Variable, null), ("OVERLAY_AUTOPIN_SOCKET", "/nonexistent/wfinfo-test.sock"));

        public PriceBudgetTests(RewardScreen screen)
        {
            _screen = screen;
            if (Sandbox.Active) Sandbox.ResetAppDir();
            HeadlessProgram.PriceHandler = _market;
        }

        public void Dispose()
        {
            _market.Release.TrySetResult(true);
            HeadlessProgram.PriceHandler = null;
            ScanRunner.FastPriceBudget = ScanRunner.DefaultFastPriceBudget;
            ScanRunner.LastPriceBudget = ScanRunner.DefaultLastPriceBudget;
            _env.Dispose();
            _dir.Dispose();
        }

        private sealed class SlowMarket : HttpMessageHandler
        {
            public readonly TaskCompletionSource<bool> Release =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();
            public volatile bool FirstAnswersFail;
            public volatile int FailUpTo;
            public int Answered => Volatile.Read(ref _answered);
            private int _answered;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Requests.Enqueue(request.RequestUri.ToString());
                int number = Requests.Count;
                await Release.Task.WaitAsync(token);
                Interlocked.Increment(ref _answered);
                if (FirstAnswersFail && number <= FailUpTo) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"payload":{"statistics_closed":{"48hours":[{"median":33,"volume":1}]}}}"""),
                };
            }
        }

        private FakeCaptureHelper Capture()
        {
            var fake = new FakeCaptureHelper();
            fake.Answer("fast", _screen.Reading, withLines: true);
            fake.Answer("file", _screen.Reading, withLines: true);
            fake.Answer("display-2", _screen.Reading, withLines: true);
            fake.Answer("display-1", _screen.Reading, withLines: true);
            _env.Set(MacHelper.Variable, fake.Path);
            return fake;
        }

        private Task<int> Watch(ConsoleCapture console, string log)
        {
            Task<int> run = Task.Run(() => HeadlessProgram.Main(new[]
                { "--scan", "--watch", "--once", "--refresh", "--no-notify", "--log", log, "--ui-scale", "0.9" }));
            console.Out.WaitFor("trigger:");
            File.AppendAllText(log, RewardLine);
            return run;
        }

        private static JObject[] History() =>
            Directory.GetFiles(ScanPaths.ScansDir, "scan-*.json").OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => JObject.Parse(File.ReadAllText(f))).ToArray();

        private static string[] Sources(JObject record) =>
            record["Choices"].Select(c => (string)c["PlatSource"]).ToArray();

        [MacSandboxFact]
        public async Task A_silent_market_delays_neither_record_and_is_asked_once_per_part()
        {
            ScanRunner.FastPriceBudget = ScanRunner.LastPriceBudget = TimeSpan.Zero;
            using FakeCaptureHelper fake = Capture();
            using var console = new ConsoleCapture();

            // A limit well under the 12 s request timeout: without the budget this fails.
            int exit = await Watch(console, _dir.Write("wf/EE.log", "")).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(exit == 0, console.ToString());
            JObject[] records = History();
            Assert.Equal(new[] { "fast", "deep" }, records.Select(r => (string)r["Stage"]).ToArray());
            Assert.All(records, r => Assert.DoesNotContain(ScanChoice.SourceLive, Sources(r)));
            Assert.Contains("sheet", Sources(records[0]));
            Assert.Null((string)records[0]["Notice"]);
            Assert.Contains("Some prices did not arrive in time (NET-001", (string)records[1]["Notice"]);
            Assert.Equal(_market.Requests.Distinct().Count(), _market.Requests.Count);
            Assert.NotEmpty(_market.Requests);
        }

        [MacSandboxFact]
        public async Task A_price_that_arrives_between_the_passes_is_live_on_the_deep_record()
        {
            ScanRunner.FastPriceBudget = TimeSpan.Zero;
            ScanRunner.LastPriceBudget = Limit;
            using FakeCaptureHelper fake = Capture();
            using var console = new ConsoleCapture();
            Task<int> run = Watch(console, _dir.Write("wf/EE.log", ""));

            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!Directory.Exists(ScanPaths.ScansDir) || Directory.GetFiles(ScanPaths.ScansDir, "scan-*.json").Length == 0)
            {
                Assert.True(waited.Elapsed < Limit, console.ToString());
                await Task.Delay(20);
            }
            _market.Release.SetResult(true);

            Assert.True(await run.WaitAsync(Limit) == 0, console.ToString());
            JObject[] records = History();
            Assert.DoesNotContain(ScanChoice.SourceLive, Sources(records[0]));
            Assert.Contains(ScanChoice.SourceLive, Sources(records[1]));
            Assert.Null((string)records[1]["Notice"]);
        }

        [MacSandboxFact]
        public async Task A_manual_scan_waits_for_the_market()
        {
            ScanRunner.FastPriceBudget = ScanRunner.LastPriceBudget = TimeSpan.Zero;
            using FakeCaptureHelper fake = Capture();
            using var console = new ConsoleCapture();
            Task<int> run = Task.Run(() => HeadlessProgram.Main(new[]
                { "--scan", "--refresh", "--no-notify", "--ui-scale", "0.9" }));

            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (_market.Requests.IsEmpty)
            {
                Assert.True(waited.Elapsed < Limit, console.ToString());
                await Task.Delay(20);
            }
            _market.Release.SetResult(true);

            Assert.True(await run.WaitAsync(Limit) == 0, console.ToString());
            Assert.Contains(ScanChoice.SourceLive, Sources(Assert.Single(History())));
        }

        private static async Task Until(Func<bool> done, ConsoleCapture console)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(waited.Elapsed < Limit, console.ToString());
                await Task.Delay(20);
            }
        }

        private static int Records() => Directory.Exists(ScanPaths.ScansDir)
            ? Directory.GetFiles(ScanPaths.ScansDir, "scan-*.json").Length : 0;

        // A request outlives its scan's budget and fails later. If this fails, the
        // next reward screen says that its own prices were not fetched.
        // [Claude Sonnet 5.5, 2026-11-30]
        [MacSandboxFact]
        public async Task A_request_that_fails_after_its_scan_does_not_mark_the_next_one()
        {
            ScanRunner.FastPriceBudget = ScanRunner.LastPriceBudget = TimeSpan.Zero;
            using FakeCaptureHelper fake = Capture();
            using var console = new ConsoleCapture();
            string log = _dir.Write("wf/EE.log", "");
            Task<int> run = Task.Run(() => HeadlessProgram.Main(new[]
                { "--scan", "--watch", "--cooldown", "0", "--refresh", "--no-notify", "--log", log, "--ui-scale", "0.9" }));
            console.Out.WaitFor("trigger:");

            File.AppendAllText(log, RewardLine);
            await Until(() => Records() == 2, console);
            await Task.Delay(500); // the first scan is over
            int asked = _market.Requests.Count;
            _market.FailUpTo = asked;
            _market.FirstAnswersFail = true;
            _market.Release.SetResult(true);
            await Until(() => _market.Answered == asked, console);
            await Task.Delay(500); // the failures are noted

            ScanRunner.FastPriceBudget = ScanRunner.LastPriceBudget = Limit;
            File.AppendAllText(log, RewardLine);
            await Until(() => Records() >= 4, console);

            // The one way to end an in-process watch: its next read of the log fails.
            // Before the assert, so a failure leaves no watch running.
            await Task.Delay(500);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(log, UnixFileMode.None);
            await run.WaitAsync(Limit);

            Assert.All(History().Skip(2), r => Assert.Null((string)r["Notice"]));
        }

        [Fact]
        public async Task A_taken_failure_does_not_mark_a_later_scan()
        {
            _market.Release.SetResult(true);
            using var http = new HttpClient(new Down());
            var cache = new PriceCache(Path.Combine(_dir.Root, "price_cache.json"), http);

            Assert.Null(await cache.ResolveAsync("a_part", TimeSpan.Zero, refresh: true));

            Assert.Equal("NET-001", cache.TakeFailureCode());
            Assert.Null(cache.TakeFailureCode());
        }

        private sealed class Down : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
