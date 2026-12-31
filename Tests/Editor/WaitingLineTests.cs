using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace AgentCoordination.Tests
{
    public class WaitingLineTests
    {
        static readonly DateTime k_Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        [Test]
        public void MoreUrgentGoesFirstAndEqualsInTheOrderTheyCame()
        {
            var line = Line(("A", TurnPriority.P2), ("B", TurnPriority.P4), ("C", TurnPriority.P2), ("D", TurnPriority.P0), ("E", TurnPriority.P4));
            Assert.That(Owners(line), Is.EqualTo("D A C B E"));
        }

        [Test]
        public void OneThatWasCalledGoesBackAheadOfItsEquals()
        {
            var line = Line(("A", TurnPriority.P1), ("B", TurnPriority.P2), ("C", TurnPriority.P2));
            WaitingLine.AddFirst(line, Entry("X", TurnPriority.P2));
            Assert.That(Owners(line), Is.EqualTo("A X B C"));
        }

        [Test]
        public void AMoreUrgentEntryOutranksTheOneCalled()
        {
            var line = Line(("A", TurnPriority.P1), ("B", TurnPriority.P1), ("C", TurnPriority.P2));
            Assert.That(WaitingLine.MoreUrgentThan(line, Entry("X", TurnPriority.P2))?.Owner, Is.EqualTo("A"));
        }

        [Test]
        public void EqualsAndRefreshesDontOutrankTheOneCalled()
        {
            var refresh = Entry("R", TurnPriority.P0);
            refresh.Kind = TurnKind.Refresh;
            var line = Line(("A", TurnPriority.P2), ("B", TurnPriority.P3));
            WaitingLine.Add(line, refresh);
            Assert.That(WaitingLine.MoreUrgentThan(line, Entry("X", TurnPriority.P2)), Is.Null);
        }

        [Test]
        public void ANewPriorityPutsItBehindThoseWhoHadItAlready()
        {
            var line = Line(("A", TurnPriority.P1), ("B", TurnPriority.P2), ("C", TurnPriority.P3));
            WaitingLine.Reprioritize(line, line[2], TurnPriority.P1);
            Assert.That(Owners(line), Is.EqualTo("A C B"));
        }

        [Test]
        public void TheSamePriorityAgainKeepsItsPlace()
        {
            var line = Line(("A", TurnPriority.P2), ("B", TurnPriority.P2));
            WaitingLine.Reprioritize(line, line[0], TurnPriority.P2);
            Assert.That(Owners(line), Is.EqualTo("A B"));
        }

        [TestCase(null, TurnPriority.P3, TurnPriority.P0)]
        [TestCase(TurnPriority.P1, null, TurnPriority.P4)]
        [TestCase(TurnPriority.P0, TurnPriority.P4, TurnPriority.P2)]
        [TestCase(TurnPriority.P1, TurnPriority.P2, TurnPriority.P2)]
        [TestCase(TurnPriority.P2, TurnPriority.P2, TurnPriority.P2)]
        public void ADropTakesWhatsBetweenItsNeighbours(TurnPriority? above, TurnPriority? below, TurnPriority expected) =>
            Assert.That(WaitingLine.Between(above, below), Is.EqualTo(expected));

        [Test]
        public void ADroppedEntryLandsWhereItWasDropped()
        {
            var line = Line(("A", TurnPriority.P2), ("B", TurnPriority.P2), ("C", TurnPriority.P2), ("D", TurnPriority.P3));
            WaitingLine.Place(line, line[3], TurnPriority.P2, line[1]);
            Assert.That(Owners(line), Is.EqualTo("A D B C"));
            WaitingLine.Place(line, line[0], TurnPriority.P4, null);
            Assert.That(Owners(line), Is.EqualTo("D B C A"));
            WaitingLine.Place(line, line[3], TurnPriority.P0, line[0]);
            Assert.That(Owners(line), Is.EqualTo("A D B C"));
        }

        [Test]
        public void WaitingRaisesAPriorityOneLevelAtATimeButNeverToTheTop()
        {
            var line = Line(("A", TurnPriority.P1), ("B", TurnPriority.P3));
            Assert.That(WaitingLine.TryRaiseWaiting(line, k_Now.AddMinutes(14), 15), Is.False);
            Assert.That(WaitingLine.TryRaiseWaiting(line, k_Now.AddMinutes(15), 15), Is.True);
            Assert.That(line[1].Priority, Is.EqualTo(TurnPriority.P2));
            Assert.That(WaitingLine.TryRaiseWaiting(line, k_Now.AddMinutes(16), 15), Is.False, "its time starts over at each level");
            WaitingLine.TryRaiseWaiting(line, k_Now.AddMinutes(30), 15);
            WaitingLine.TryRaiseWaiting(line, k_Now.AddMinutes(90), 15);
            Assert.That(line.Select(w => w.Priority), Is.All.EqualTo(TurnPriority.P1));
        }

        [Test]
        public void WhatAPersonPlacedStaysThere()
        {
            var line = Line(("A", TurnPriority.P4));
            line[0].IsPriorityByPerson = true;
            Assert.That(WaitingLine.TryRaiseWaiting(line, k_Now.AddDays(1), 15), Is.False);
        }

        [Test]
        public void OneSessionCanHaveSeveralEntries()
        {
            var line = new List<PlayModeLock.Waiter>();
            foreach (string purpose in new[] { "Recompile the sleeve fix", "Sleeve tests" })
            {
                var entry = Entry("A", TurnPriority.P2);
                entry.Purpose = purpose;
                WaitingLine.Add(line, entry);
            }
            Assert.That(WaitingLine.Find(line, "A", "Sleeve tests"), Is.SameAs(line[1]));
            Assert.That(WaitingLine.Find(line, "A", "Something else"), Is.Null);
        }

        [Test]
        public void P0NeedsAReason()
        {
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("P0 needs a reason"));
            Assert.That(PlayModeLock.NewTurn("A", "Tests", TurnKind.Tests, TurnPriority.P0, " ").Priority, Is.EqualTo(TurnPriority.P1));
            Assert.That(PlayModeLock.NewTurn("A", "Tests", TurnKind.Tests, TurnPriority.P0, "Nothing compiles").Priority, Is.EqualTo(TurnPriority.P0));
        }

        [Test]
        public void ItsPurposeIsOneLine() =>
            Assert.That(PlayModeLock.CleanPurpose("  Sleeve\n tests  "), Is.EqualTo("Sleeve tests"));

        [Test]
        public void AnEntryFromBeforePrioritiesIsNormalWork()
        {
            var old = JsonUtility.FromJson<Lines>("{\"Queue\":[{\"Owner\":\"A\",\"Purpose\":\"Run\",\"QueuedUtcTicks\":5}]}");
            Assert.That(old.Queue[0].Priority, Is.EqualTo(TurnPriority.P2));
            Assert.That(old.Queue[0].AskedPriority, Is.EqualTo(TurnPriority.P2));
        }

        [Test]
        public void OnlyARecompileItAskedForSaysASessionIsDoneEditing()
        {
            var line = Line(("A", TurnPriority.P2), ("B", TurnPriority.P2), ("C", TurnPriority.P2));
            line[0].Kind = line[1].Kind = TurnKind.Refresh;
            line[1].IsAutomatic = true;
            Assert.That(WaitingLine.OwnersDoneEditing(line), Is.EqualTo(new[] { "A" }));
        }

        [Test]
        public void ALetGoClaimBringsOnlyItsOwnScripts()
        {
            var changed = new List<string> { "Assets/Hair/Braid.cs", "Assets/Hair/Editor/BraidEditor.cs", "Assets/Cloth/Sleeve.cs" };
            Assert.That(WaitingLine.CoveredBy(new[] { "Assets/Hair/" }, changed), Is.EqualTo(changed.Take(2)));
            Assert.That(WaitingLine.CoveredBy(new[] { "Assets/Scenes/Lab.unity" }, changed), Is.Empty);
        }

        [Test]
        public void EveryActionHasItsIcon()
        {
            foreach (PlayModeLock.WaitReason reason in Enum.GetValues(typeof(PlayModeLock.WaitReason)))
                Assert.That(ActionIcons.Find(ActionIcons.Of(reason)) != null, $"{reason}");
            foreach (TurnKind kind in Enum.GetValues(typeof(TurnKind)))
                Assert.That(ActionIcons.Find(ActionIcons.Of(kind)) != null, $"{kind}");
        }

        [Test]
        public void AnIconDrawnToOneSideIsMeasured()
        {
            // 4 by 4, with only the right half of the bottom row showing.
            var pixels = new Color32[16];
            pixels[2] = pixels[3] = new Color32(255, 255, 255, 255);
            var offset = ActionIcons.MeasureOffCentre(pixels, 4, 4);
            Assert.That(offset.x, Is.EqualTo(0.25f).Within(1e-5f), "to the right");
            Assert.That(offset.y, Is.EqualTo(0.375f).Within(1e-5f), "down");
            Assert.That(ActionIcons.MeasureOffCentre(new Color32[16], 4, 4), Is.EqualTo(Vector2.zero));
        }

        [Serializable]
        class Lines
        {
            public List<PlayModeLock.Waiter> Queue;
        }

        [Test]
        public void PauseNextGoesFirstAsP0()
        {
            var line = Line(("A", TurnPriority.P0), ("B", TurnPriority.P2));
            WaitingLine.AddPause(line, Pause());
            Assert.That(Owners(line), Is.EqualTo("Pause A B"));
            Assert.That(line[0].Priority, Is.EqualTo(TurnPriority.P0));
        }

        [Test]
        public void PauseAfterSitsRightBehindItsEntryWithItsPriority()
        {
            var line = Line(("A", TurnPriority.P1), ("B", TurnPriority.P2), ("C", TurnPriority.P3));
            WaitingLine.AddPause(line, Pause(), line[0]);
            Assert.That(Owners(line), Is.EqualTo("A Pause B C"));
            Assert.That(line[1].Priority, Is.EqualTo(TurnPriority.P1));
        }

        [Test]
        public void ANewcomerAsUrgentAsAPauseQueuesBehindIt()
        {
            var line = Line(("A", TurnPriority.P2));
            WaitingLine.AddPause(line, Pause(), line[0]);
            WaitingLine.Add(line, Entry("B", TurnPriority.P2));
            WaitingLine.Add(line, Entry("C", TurnPriority.P1));
            Assert.That(Owners(line), Is.EqualTo("C A Pause B"));
        }

        [Test]
        public void NobodyBehindAPauseTakesTheCall()
        {
            var line = Line(("A", TurnPriority.P2), ("B", TurnPriority.P1));
            WaitingLine.AddPause(line, Pause());
            Assert.That(Owners(line), Is.EqualTo("Pause B A"));
            Assert.That(WaitingLine.MoreUrgentThan(line, Entry("X", TurnPriority.P3)), Is.Null);
            Assert.That(WaitingLine.AheadOfPause(line), Is.Empty);
        }

        [Test]
        public void APauseIsDueOnceItIsFirstAndNobodyCalledIsStillToGo()
        {
            var line = Line(("A", TurnPriority.P2));
            WaitingLine.AddPause(line, Pause(), line[0]);
            Assert.That(WaitingLine.IsPauseDue(line, isAnyoneCalled: false), Is.False);
            line.RemoveAt(0);
            Assert.That(WaitingLine.IsPauseDue(line, isAnyoneCalled: true), Is.False);
            Assert.That(WaitingLine.IsPauseDue(line, isAnyoneCalled: false), Is.True);
        }

        [Test]
        public void APausePutInLineByAPersonNeverRisesByWaiting()
        {
            var line = Line(("A", TurnPriority.P3));
            WaitingLine.AddPause(line, Pause(), line[0]);
            Assert.That(WaitingLine.TryRaiseWaiting(line, k_Now.AddHours(1), 5), Is.True);
            Assert.That(Owners(line), Is.EqualTo("A Pause"));
            Assert.That(line[1].Priority, Is.EqualTo(TurnPriority.P3));
        }

        static PlayModeLock.Waiter Pause() => new()
        {
            Owner = "Pause",
            Purpose = "Pause 1",
            Kind = TurnKind.Pause,
            IsPriorityByPerson = true,
            QueuedUtcTicks = k_Now.Ticks,
            PrioritySinceUtcTicks = k_Now.Ticks,
            ExpiresUtcTicks = DateTime.MaxValue.Ticks
        };

        static PlayModeLock.Waiter Entry(string owner, TurnPriority priority) => new()
        {
            Owner = owner,
            Purpose = "Run",
            Priority = priority,
            AskedPriority = priority,
            QueuedUtcTicks = k_Now.Ticks,
            PrioritySinceUtcTicks = k_Now.Ticks
        };

        static List<PlayModeLock.Waiter> Line(params (string Owner, TurnPriority Priority)[] entries)
        {
            var line = new List<PlayModeLock.Waiter>();
            foreach (var (owner, priority) in entries)
                WaitingLine.Add(line, Entry(owner, priority));
            return line;
        }

        static string Owners(List<PlayModeLock.Waiter> line) => string.Join(" ", line.Select(w => w.Owner));
    }
}
