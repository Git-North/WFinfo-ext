using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WFInfo.Headless.Tests;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Tests.ScanPasses
{
    /// <summary>Failures that must end with their catalog code, never silently.</summary>
    public sealed class FailurePathTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "wfinfo-failures-" + Guid.NewGuid().ToString("N"));

        public FailurePathTests() => Directory.CreateDirectory(_root);

        public void Dispose() => Directory.Delete(_root, recursive: true);

        private sealed class Answer : HttpMessageHandler
        {
            private readonly Func<HttpResponseMessage> _make;

            public Answer(Func<HttpResponseMessage> make) => _make = make;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                Task.FromResult(_make());
        }

        private async Task<PriceCache> Fetch(Func<HttpResponseMessage> answer)
        {
            var cache = new PriceCache(Path.Combine(_root, "price_cache.json"), new HttpClient(new Answer(answer)));
            Assert.Null(await cache.ResolveAsync("forma_blueprint", TimeSpan.FromHours(1), refresh: true));
            Assert.Equal(1, cache.Failed);
            return cache;
        }

        [Fact]
        public async Task AnUnreachableMarketIsNet001()
        {
            Assert.Equal("NET-001", (await Fetch(() => throw new HttpRequestException("no route"))).FailureCode);
            Assert.Equal("NET-001",
                (await Fetch(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))).FailureCode);
        }

        [Fact]
        public async Task AnUnreadableMarketAnswerIsNet002()
        {
            Assert.Equal("NET-002",
                (await Fetch(() => new HttpResponseMessage { Content = new StringContent("<html>") })).FailureCode);
        }

        /// <summary>
        /// The real runner on a sandboxed HOME (never the real app dir): the
        /// record cannot be written, and EE.cfg does not exist.
        /// </summary>
        [MacFact]
        public void AnUnsavedRecordFailsWithDat004AndAnUnknownScaleSaysLog003()
        {
            string bin = null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && bin == null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "headless", "WFInfo.Headless.csproj")))
                    bin = Path.Combine(dir.FullName, "headless", "bin", "Debug", "net9.0");
            }
            Assert.True(File.Exists(Path.Combine(bin, "wfinfo-mac")), "build headless first");

            string appDir = Path.Combine(_root, "Library", "Application Support", "WFInfo");
            Directory.CreateDirectory(Path.Combine(appDir, "scans", "latest.json")); // a folder: no record can land
            foreach (string name in new[] { "market_items.json", "market_data.json", "name_data.json" })
                File.WriteAllText(Path.Combine(appDir, name), "{}");
            string png = Path.Combine(_root, "synth.png");
            (int synth, string synthOut) = Run(Path.Combine(bin, "wfinfo-mac"),
                new[] { "synth", "--out", png, "--names", "Forma Blueprint", "--ui-scale", "1.0" });
            Assert.True(synth == 0, synthOut);

            (int exit, string output) = Run("dotnet", new[]
            {
                Path.Combine(bin, "WFInfo.Headless.dll"), "--scan", "--no-notify", "--file", png,
            });

            Assert.True(exit == 1, "exit " + exit + "\n" + output);
            Assert.Contains("DAT-004", output);
            Assert.Contains("LOG-003", output);
            Assert.DoesNotContain("saved:", output);
        }

        private (int Exit, string Output) Run(string file, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            psi.Environment["HOME"] = _root;
            psi.Environment["CFFIXED_USER_HOME"] = _root;
            psi.Environment["WFINFO_DATA_DIR"] = Path.Combine(_root, ".config");
            using Process process = Process.Start(psi);
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            string stderr = process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(170000), "runner timed out");
            return (process.ExitCode, stdout.Result + stderr);
        }
    }
}
