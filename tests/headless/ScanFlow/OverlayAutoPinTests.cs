using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Tests.ScanPasses
{
    /// <summary>
    /// The overlay pin rules, with a stand-in for the plugin. A failure here
    /// means a window can stay pinned over the game, or a window the user
    /// pinned gets unpinned. [Claude Sonnet 5.5, 2026-11-29]
    /// </summary>
    public sealed class OverlayAutoPinTests
    {
        private readonly PluginStandIn _plugin = new PluginStandIn();
        private readonly MarkerStandIn _marker = new MarkerStandIn();
        private readonly List<string> _failures = new List<string>();
        private bool _enabled = true;

        private OverlayAutoPin Create(Func<string, Task<OverlayPinResult>> send = null, TimeSpan? flushLimit = null) =>
            new OverlayAutoPin(
                () => _enabled,
                send ?? _plugin.Send,
                (command, result, record) => _failures.Add(command + " " + result.ErrorCode),
                _marker,
                retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero },
                flushLimit: flushLimit);

        private static void Publish(OverlayAutoPin pin, string part = "Forma Blueprint") =>
            pin.OnPublished(ScanNewsTests.Record(part));

        [Fact]
        public async Task NewNamesPinOnceAndTheScreenEndUnpins()
        {
            OverlayAutoPin pin = Create();
            Publish(pin);
            Publish(pin); // the same answer again
            await pin.FlushAsync();

            Assert.Equal(new[] { "list", "pin", "unpin" }, _plugin.Sent);
            Assert.False(_plugin.Pinned);
            Assert.False(_marker.Present);
            Assert.Empty(_failures);
        }

        [Fact]
        public async Task NothingNewSendsNothing()
        {
            OverlayAutoPin pin = Create();
            pin.OnPublished(ScanNewsTests.Record());
            await pin.FlushAsync();

            Assert.Empty(_plugin.Sent);
        }

        [Fact]
        public async Task TheSettingOffSendsNothing()
        {
            _enabled = false;
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Empty(_plugin.Sent);
        }

        [Fact]
        public async Task AWindowTheUserPinnedIsLeftAlone()
        {
            _plugin.Pinned = true;
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list" }, _plugin.Sent);
            Assert.True(_plugin.Pinned);
            Assert.Equal(0, _marker.Writes);
        }

        // For each end line: if this fails, a window the user pinned before the
        // reward screen is taken away. [Claude Sonnet 5.5, 2026-11-30]
        [Theory]
        [InlineData("2.0 Script [Info]: Relic timer closed")]
        [InlineData("3.0 Sys [Info]: MatchingService::EndSession")]
        public async Task AnEndLineNeverUnpinsTheUsersPin(string line)
        {
            _plugin.Pinned = true;
            OverlayAutoPin pin = Create();
            Publish(pin);
            Assert.NotNull(EeLog.MatchRewardEnd(line)); // what makes the watch call this
            pin.OnRewardScreenEnded();
            await pin.FlushAsync();

            Assert.Equal(0, _plugin.Count("unpin"));
            Assert.True(_plugin.Pinned);
        }

        // Both lines can come for one screen. After ours is off, a pin the user
        // then makes must survive the second line and the exit.
        // [Claude Sonnet 5.5, 2026-11-30]
        [Fact]
        public async Task AUsersLaterPinSurvivesTheSecondEndLine()
        {
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded(); // "Relic timer closed": ours goes off
            await pin.IdleAsync();
            Assert.False(_plugin.Pinned);

            _plugin.Pinned = true; // the user
            pin.OnRewardScreenEnded(); // MatchingService::EndSession
            await pin.FlushAsync();

            Assert.Equal(1, _plugin.Count("unpin"));
            Assert.True(_plugin.Pinned);
        }

        [Fact]
        public async Task AFailedListMeansNoPinAndIsReportedAsTheFailedPin()
        {
            _plugin.Fail("list", "PLG-001");
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list" }, _plugin.Sent);
            Assert.Equal(new[] { "pin PLG-001" }, _failures);
        }

        [Fact]
        public async Task ABrowserThatIsNotListedStillGetsThePinSoThePluginSaysWhy()
        {
            _plugin.Listed = false;
            _plugin.Fail("pin", "PLG-008");
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list", "pin" }, _plugin.Sent);
            Assert.Equal(new[] { "pin PLG-008" }, _failures);
            Assert.False(_marker.Present);
        }

        [Fact]
        public async Task ARefusedPinIsNotUnpinned()
        {
            _plugin.Fail("pin", "PLG-006");
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list", "pin" }, _plugin.Sent);
            Assert.Equal(new[] { "pin PLG-006" }, _failures);
            Assert.False(_marker.Present);
        }

        [Theory]
        [InlineData("PLG-003")]
        [InlineData("PLG-004")]
        [InlineData("PLG-005")]
        [InlineData("PLG-010")]
        [InlineData("PLG-011")]
        [InlineData("PLG-017")]
        [InlineData("GEN-0a1b2c")]
        [InlineData("throw")]
        public async Task APinThatMayHaveHappenedIsUnpinned(string code)
        {
            _plugin.Fail("pin", code, applied: true);
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list", "pin", "unpin" }, _plugin.Sent);
            Assert.False(_plugin.Pinned);
            // A call that threw has a code too (a generated one).
            Assert.StartsWith(code == "throw" ? "pin GEN-" : "pin " + code, Assert.Single(_failures));
        }

        [Fact]
        public async Task AFailedUnpinIsTriedAgain()
        {
            _plugin.Fail("unpin", "PLG-004", times: 2);
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(3, _plugin.Count("unpin"));
            Assert.False(_plugin.Pinned);
            Assert.Empty(_failures);
            Assert.False(_marker.Present);
        }

        [Fact]
        public async Task AnUnpinThatKeepsFailingIsReportedOnceAndTriedAtTheNextEnd()
        {
            _plugin.Fail("unpin", "PLG-004", times: 3);
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            await pin.IdleAsync();

            Assert.Equal(3, _plugin.Count("unpin"));
            Assert.Equal(new[] { "unpin PLG-004" }, _failures);
            Assert.True(_plugin.Pinned);
            Assert.True(_marker.Present, "a pin that is still on stays recorded");

            await pin.FlushAsync();

            Assert.Equal(4, _plugin.Count("unpin"));
            Assert.False(_plugin.Pinned);
            Assert.False(_marker.Present);
        }

        [Theory]
        [InlineData("PLG-001")]
        [InlineData("PLG-002")]
        public async Task WithSteamGoneTheUnpinIsTriedOnceAndForgotten(string code)
        {
            _plugin.Fail("unpin", code);
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            await pin.IdleAsync();

            Assert.Equal(1, _plugin.Count("unpin"));
            await pin.FlushAsync();
            Assert.Equal(1, _plugin.Count("unpin"));
            Assert.False(_marker.Present);
        }

        // The unpin answer says our pin is gone with its window or with Steam.
        // If this fails, a pin the user makes later is taken away.
        // [Claude Sonnet 5.5, 2026-11-30]
        [Theory]
        [InlineData("PLG-001")]
        [InlineData("PLG-002")]
        [InlineData("PLG-008")]
        public async Task AUsersPinMadeAfterOursIsGoneSurvives(string code)
        {
            _plugin.Fail("unpin", code);
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            await pin.IdleAsync();

            Assert.False(_marker.Present);
            Assert.Equal(new[] { "unpin " + code }, _failures);

            _plugin.Pinned = true; // the user, in a new window or a new Steam
            pin.OnRewardScreenEnded();
            await pin.FlushAsync();

            Assert.Equal(1, _plugin.Count("unpin"));
            Assert.True(_plugin.Pinned);
        }

        // The same answers can come to the next screen's list or pin, while an
        // unpin is still owed after a lost answer. [Claude Sonnet 5.5, 2026-11-30]
        [Theory]
        [InlineData("list", "PLG-001")]
        [InlineData("list", "PLG-002")]
        [InlineData("pin", "PLG-001")]
        [InlineData("pin", "PLG-002")]
        [InlineData("pin", "PLG-008")]
        public async Task AnyAnswerThatOursIsGoneEndsTheOwedUnpin(string command, string code)
        {
            _plugin.Fail("unpin", "PLG-004", times: 3);
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            await pin.IdleAsync();
            _plugin.Listed = false; // so a pin is sent when the list answers
            _plugin.Fail(command, code);
            Publish(pin, "Lex Prime Barrel");
            await pin.IdleAsync();

            Assert.False(_marker.Present);

            _plugin.Pinned = true; // the user
            await pin.FlushAsync();

            Assert.Equal(3, _plugin.Count("unpin"));
            Assert.True(_plugin.Pinned);
        }

        [Fact]
        public async Task OurPinThatCouldNotBeRemovedIsNotTakenForTheUsers()
        {
            _plugin.Fail("unpin", "PLG-004", times: 3); // lost answers: still ours
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            Publish(pin, "Lex Prime Barrel"); // the next screen: the browser is still pinned
            await pin.FlushAsync();

            Assert.Equal(1, _plugin.Count("pin"));
            Assert.False(_plugin.Pinned);
        }

        [Fact]
        public async Task APinThatChangesNothingDoesNotGiveOurPinAway()
        {
            _plugin.Fail("unpin", "PLG-004", times: 3); // lost answers: still ours
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            await pin.IdleAsync();
            _plugin.Listed = false; // so the pin is sent; it answers changed=false
            Publish(pin, "Lex Prime Barrel");
            await pin.FlushAsync();

            Assert.Equal(2, _plugin.Count("pin"));
            Assert.False(_plugin.Pinned);
        }

        [Fact]
        public async Task ARefusedSecondPinDoesNotForgetTheFirst()
        {
            _plugin.Fail("unpin", "PLG-004", times: 3); // lost answers: still ours
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            await pin.IdleAsync();
            _plugin.Listed = false;
            _plugin.Fail("pin", "PLG-006");
            Publish(pin, "Lex Prime Barrel");
            await pin.FlushAsync();

            Assert.False(_plugin.Pinned);
        }

        [Fact]
        public async Task TheNextScreenPinsAgainEvenWithTheSameNames()
        {
            OverlayAutoPin pin = Create();
            Publish(pin);
            pin.OnRewardScreenEnded();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list", "pin", "unpin", "list", "pin", "unpin" }, _plugin.Sent);
        }

        [Fact]
        public async Task TheMarkerIsThereBeforeThePinIsSent()
        {
            bool? markedAtPin = null;
            OverlayAutoPin pin = Create(command =>
            {
                if (command == "pin") markedAtPin = _marker.Present;
                return _plugin.Send(command);
            });
            Publish(pin);
            await pin.FlushAsync();

            Assert.True(markedAtPin);
        }

        [Fact]
        public async Task WithoutAMarkerThereIsNoPin()
        {
            _marker.WriteError = "read-only";
            OverlayAutoPin pin = Create();
            Publish(pin);
            await pin.FlushAsync();

            Assert.Equal(new[] { "list" }, _plugin.Sent);
            Assert.Equal(new[] { "pin DAT-005" }, _failures);
        }

        [Fact]
        public async Task APinLeftByACrashIsRemovedAtStartEvenWithTheSettingOff()
        {
            _enabled = false;
            _plugin.Pinned = true;
            _marker.LeaveFromDeadRun();
            OverlayAutoPin pin = Create();

            pin.RecoverAfterCrash();
            await pin.IdleAsync();

            Assert.Equal(new[] { "unpin" }, _plugin.Sent);
            Assert.False(_plugin.Pinned);
            Assert.False(_marker.Present);
        }

        [Fact]
        public async Task AFailedCrashCleanUpIsOneTryNowAndAnotherAtTheEnd()
        {
            _plugin.Pinned = true;
            _plugin.Fail("unpin", "PLG-004");
            _marker.LeaveFromDeadRun();
            OverlayAutoPin pin = Create();

            pin.RecoverAfterCrash();
            await pin.IdleAsync();

            Assert.Equal(1, _plugin.Count("unpin"));
            Assert.True(_marker.Present);
            Assert.Equal(new[] { "unpin PLG-004" }, _failures);

            await pin.FlushAsync();
            Assert.False(_plugin.Pinned);
            Assert.False(_marker.Present);
        }

        [Fact]
        public async Task WithoutALeftMarkerTheStartSendsNothing()
        {
            _plugin.Pinned = true;
            OverlayAutoPin pin = Create();
            pin.RecoverAfterCrash();
            await pin.FlushAsync();

            Assert.Empty(_plugin.Sent);
        }

        [Fact]
        public async Task TheFlushGivesUpOnAPluginThatNeverAnswers()
        {
            var never = new TaskCompletionSource<OverlayPinResult>();
            OverlayAutoPin pin = Create(command => never.Task, flushLimit: TimeSpan.FromMilliseconds(200));
            Publish(pin);

            Task flush = pin.FlushAsync();

            Assert.Same(flush, await Task.WhenAny(flush, Task.Delay(TimeSpan.FromSeconds(10))));
            await flush; // and it does not throw
        }

        [Fact]
        public async Task AThrowingFailureReportDoesNotStopLaterCalls()
        {
            _plugin.Fail("pin", "PLG-006");
            var pin = new OverlayAutoPin(() => true, _plugin.Send,
                (command, result, record) => throw new InvalidOperationException("report failed"),
                _marker, retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });

            Publish(pin);
            pin.OnRewardScreenEnded();
            Publish(pin, "Lex Prime Barrel");
            await pin.FlushAsync();

            Assert.Equal(new[] { "list", "pin", "list", "pin", "unpin" }, _plugin.Sent);
        }

        [Fact]
        public void ALateNoticeNeverReplacesANewerRecord()
        {
            string dir = Path.Combine(Path.GetTempPath(), "wfinfo-autopin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var publisher = new ScanPublisher(dir, processId: 4444);
                var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
                for (int i = 0; i < 300; i++)
                {
                    ScanResult older = ScanNewsTests.Record("Forma Blueprint");
                    older.ScanId = "old-" + i;
                    publisher.Publish(older, DateTime.Now, out _);
                    ScanResult newer = ScanNewsTests.Record("Lex Prime Barrel");
                    newer.ScanId = "new-" + i;

                    Parallel.Invoke(
                        () => { try { publisher.AddNotice(older.ScanId, "late"); } catch (Exception ex) { errors.Enqueue(ex); } },
                        () => { try { publisher.Publish(newer, DateTime.Now, out _); } catch (Exception ex) { errors.Enqueue(ex); } });

                    Assert.Empty(errors);
                    Assert.Equal(newer.ScanId, publisher.ReadLatest().ScanId);
                }
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Theory]
        [InlineData("1.0 Sys [Info]: MatchingService::EndSession", "MatchingService::EndSession")]
        [InlineData("2.0 Script [Info]: Relic timer closed", "Relic timer closed")]
        public void TheEndLinesMatchAndOnlyTheirPhraseLeaves(string line, string phrase)
        {
            Assert.Equal(phrase, EeLog.MatchRewardEnd(line));
            Assert.Equal(phrase, EeLog.MatchWatchLine(line));
            Assert.Null(EeLog.MatchTrigger(line));
        }

        [Fact]
        public void APrivateLineMatchesNothing()
        {
            Assert.Null(EeLog.MatchWatchLine("3.0 Sys [Info]: Account email someone@example.invalid"));
        }

        [Fact]
        public void ALateNoticeIsAddedOnlyToItsOwnScan()
        {
            string dir = Path.Combine(Path.GetTempPath(), "wfinfo-autopin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var publisher = new ScanPublisher(dir, processId: 4343);
                ScanResult record = ScanNewsTests.Record("Forma Blueprint");
                record.ScanId = "mine";
                publisher.Publish(record, DateTime.Now, out _);

                publisher.AddNotice("someone-else", "wrong");
                Assert.Null(JsonConvert.DeserializeObject<ScanResult>(File.ReadAllText(publisher.LatestPath)).Notice);

                publisher.AddNotice("mine", "Overlay pin failed: PLG-006 Signpost");
                Assert.Equal("Overlay pin failed: PLG-006 Signpost",
                    JsonConvert.DeserializeObject<ScanResult>(File.ReadAllText(publisher.LatestPath)).Notice);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
