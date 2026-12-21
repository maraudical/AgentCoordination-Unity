using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class PlayModeWaitTests
    {
        [Test]
        public void ThePillNamesTheReasonAndTheSession()
        {
            var wait = new PlayModeLock.Wait(PlayModeLock.WaitReason.Compiling, new[] { "Camera rig" }, "Scripts are compiling.");
            Assert.That(wait.PillText, Is.EqualTo("Compiling - Camera rig"));
        }

        [Test]
        public void FurtherSessionsAreCounted()
        {
            var wait = new PlayModeLock.Wait(PlayModeLock.WaitReason.Editing, new[] { "Camera rig", "Save system", "Camera rig" }, null);
            Assert.That(wait.PillText, Is.EqualTo("Editing - Camera rig +1"));
        }

        [Test]
        public void AWaitOnNobodyInParticularSaysWhatItsFor()
        {
            // A person whose held Play asked for the refresh isn't a session being waited on.
            var wait = new PlayModeLock.Wait(PlayModeLock.WaitReason.Importing, new[] { PlayModeLock.ByHandOwner, null }, null);
            Assert.That(wait.Owner, Is.Null);
            Assert.That(wait.PillText, Is.EqualTo("Waiting for scripts to import"));
        }

        [Test]
        public void EveryReasonHasItsOwnHeadingAndOneWordAction()
        {
            var titles = new HashSet<string>();
            var actions = new HashSet<string>();
            foreach (PlayModeLock.WaitReason reason in Enum.GetValues(typeof(PlayModeLock.WaitReason)))
            {
                var wait = new PlayModeLock.Wait(reason, null, null);
                Assert.That(titles.Add(wait.Title), Is.True, reason.ToString());
                Assert.That(actions.Add(wait.Action), Is.True, reason.ToString());
                Assert.That(wait.Action, Does.Match("^[A-Z][a-z]+ing$"));
            }
        }

        [Test]
        public void TheEntryOnTopIsNotListedAgain()
        {
            var rows = LineRow.Build(null, Queue("A", "B", "C"), WaitOn("B"), out var acting);
            Assert.That(acting.Owner, Is.EqualTo("B"));
            Assert.That(rows.Select(r => r.Owner), Is.EqualTo(new[] { "A", "C" }));
        }

        [Test]
        public void ItsOtherEntriesStayInLine()
        {
            var queue = Queue("A", "B", "A");
            queue[2].Kind = TurnKind.Refresh;
            var rows = LineRow.Build(null, queue, WaitOn("A"), out var acting);
            Assert.That(acting.Waiter, Is.SameAs(queue[2]), "the refresh goes before the run that waits for it");
            Assert.That(rows.Select(r => r.Waiter), Is.EqualTo(new[] { queue[0], queue[1] }));
        }

        [Test]
        public void EveryEntryStaysWhileScriptsLoad()
        {
            var compiling = new PlayModeLock.Wait(PlayModeLock.WaitReason.Compiling, new[] { "A" }, null);
            var rows = LineRow.Build(null, Queue("A", "B"), compiling, out var acting);
            Assert.That(acting, Is.Null, "the refresh that's going has left the line, so A's entry is something else");
            Assert.That(rows, Has.Count.EqualTo(2));
        }

        [Test]
        public void ACalledSessionHeldBackIsFirstInLine()
        {
            var called = new PlayModeLock.Holder { Owner = "A", IsReserved = true, Place = new PlayModeLock.Waiter { Owner = "A" } };
            var rows = LineRow.Build(called, Queue("B", "C"), WaitOn("C"), out _);
            Assert.That(rows.Select(r => r.Owner), Is.EqualTo(new[] { "A", "B" }));
            Assert.That(rows[0].IsCalled, Is.True);

            LineRow.Build(called, Queue("B"), WaitOn("A"), out var acting);
            Assert.That(acting.IsCalled, Is.True);
        }

        [Test]
        public void ASessionThatIsNotInLineHasNoEntry()
        {
            var rows = LineRow.Build(null, Queue("A"), WaitOn("Z"), out var acting);
            Assert.That(acting, Is.Null);
            Assert.That(rows, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheRefreshAPersonsPlayAskedForIsNotListed()
        {
            var rows = LineRow.Build(null, Queue(PlayModeLock.ByHandOwner, "A"), null, out _);
            Assert.That(rows.Select(r => r.Owner), Is.EqualTo(new[] { "A" }));
        }

        [Test]
        public void ARowTakesItsPriorityFromTheOnesItsDroppedBetween()
        {
            var queue = Queue("A", "B", "C");
            queue[0].Priority = TurnPriority.P1;
            queue[1].Priority = TurnPriority.P3;
            queue[2].Priority = TurnPriority.P3;
            var rows = LineRow.Build(null, queue, null, out _);
            Assert.That(LineRow.PriorityBetween(null, rows[0]), Is.EqualTo(TurnPriority.P0));
            Assert.That(LineRow.PriorityBetween(rows[0], rows[1]), Is.EqualTo(TurnPriority.P2));
            Assert.That(LineRow.PriorityBetween(rows[1], rows[2]), Is.EqualTo(TurnPriority.P3));
            Assert.That(LineRow.PriorityBetween(rows[2], null), Is.EqualTo(TurnPriority.P4));
        }

        [Test]
        public void RightBelowACalledRowIsTheTop()
        {
            var called = new PlayModeLock.Holder { Owner = "A", IsReserved = true, Place = new PlayModeLock.Waiter { Owner = "A", Priority = TurnPriority.P2 } };
            var rows = LineRow.Build(called, Queue("B"), WaitOn("Z"), out _);
            Assert.That(LineRow.PriorityBetween(rows[0], rows[1]), Is.EqualTo(TurnPriority.P0));
        }

        [Test]
        public void AWaitWithoutATimeLimitHasNoEnd()
        {
            var ends = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Assert.That(new PlayModeLock.Wait(PlayModeLock.WaitReason.Holding, new[] { "A" }, null, ends).EndsUtc, Is.EqualTo(ends));
            Assert.That(new PlayModeLock.Wait(PlayModeLock.WaitReason.CompileErrors, new[] { "A" }, null).EndsUtc, Is.Null);
        }

        [Test]
        public void EditingEndsWhenTheLastClaimGoesStale()
        {
            var written = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var claims = new List<EditClaims.Claim>
            {
                new() { Owner = "A", WrittenUtc = written },
                new() { Owner = "B", WrittenUtc = written.AddMinutes(5) },
                new() { Owner = "C", WrittenUtc = written.AddMinutes(9) },
                new() { Owner = "D", WrittenUtc = written.AddMinutes(-60), IsStale = true }
            };
            Assert.That(EditClaims.ExpiryOf(claims, new[] { "A", "B" }, 20), Is.EqualTo(written.AddMinutes(25)));
            Assert.That(EditClaims.ExpiryOf(claims, new[] { "D" }, 20), Is.Null);
        }

        static PlayModeLock.Wait WaitOn(string owner) => new(PlayModeLock.WaitReason.Editing, new[] { owner }, null);

        static List<PlayModeLock.Waiter> Queue(params string[] owners) => owners.Select(o => new PlayModeLock.Waiter { Owner = o }).ToList();
    }
}
