using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class AgentPresenceTests
    {
        static readonly DateTime k_Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

        static PlayModeLock.Waiter Waiter(string owner, int minutesAgo) =>
            new() { Owner = owner, Purpose = "run", QueuedUtcTicks = k_Now.AddMinutes(-minutesAgo).Ticks, ExpiresUtcTicks = k_Now.AddHours(1).Ticks };

        [Test]
        public void HolderComesFirstThenTheLineThenTheRestLatestFirst()
        {
            var holder = new PlayModeLock.Holder { Owner = "Playing", Purpose = "run", AcquiredUtcTicks = k_Now.AddMinutes(-1).Ticks };
            var queue = new List<PlayModeLock.Waiter> { Waiter("Second", 3), Waiter("Third", 2) };
            var activity = new Dictionary<string, DateTime> { ["Quiet"] = k_Now.AddMinutes(-50), ["Busy"] = k_Now.AddMinutes(-5) };
            var sessions = AgentPresence.Build(holder, queue, new List<EditClaims.Claim>(), activity, k_Now, _ => 0);
            Assert.That(sessions.ConvertAll(s => s.Owner), Is.EqualTo(new[] { "Playing", "Second", "Third", "Busy", "Quiet" }));
            Assert.That(sessions[0].State, Is.EqualTo("Holding play mode"));
            Assert.That(sessions[1].State, Is.EqualTo("In line, 1st"));
            Assert.That(sessions[2].State, Is.EqualTo("In line, 2nd"));
            Assert.That(sessions[3].State, Is.EqualTo("Idle"));
        }

        [Test]
        public void ClaimShowsAsEditingWithItsEntries()
        {
            var claims = new List<EditClaims.Claim>
            {
                new() { Owner = "Editor", WrittenUtc = k_Now.AddMinutes(-2), Entries = { "Assets/A.cs", "Assets/Prefabs/" } }
            };
            var sessions = AgentPresence.Build(null, null, claims, null, k_Now, owner => owner == "Editor" ? 2 : 0);
            Assert.That(sessions, Has.Count.EqualTo(1));
            Assert.That(sessions[0].State, Is.EqualTo("Editing 2 files"));
            Assert.That(sessions[0].Claims, Has.Count.EqualTo(2));
            Assert.That(sessions[0].UnreadMessages, Is.EqualTo(2));
            Assert.That(sessions[0].LastActiveUtc, Is.EqualTo(k_Now.AddMinutes(-2)));
        }

        [Test]
        public void SessionsLongIdleAreLeftOut()
        {
            var claims = new List<EditClaims.Claim>
            {
                new() { Owner = "Forgotten", IsStale = true, WrittenUtc = k_Now.AddHours(-5), Entries = { "Assets/A.cs" } }
            };
            var activity = new Dictionary<string, DateTime> { ["Yesterday"] = k_Now.AddDays(-1) };
            Assert.That(AgentPresence.Build(null, null, claims, activity, k_Now, null), Is.Empty);
        }

        [Test]
        public void PersonPlayingIsNotASession()
        {
            var holder = new PlayModeLock.Holder { Owner = PlayModeLock.ByHandOwner, IsByHand = true, AcquiredUtcTicks = k_Now.Ticks };
            Assert.That(AgentPresence.Build(holder, null, null, null, k_Now, null), Is.Empty);
        }

        [Test]
        public void SessionWithNoKnownAIStillGetsAnIcon() =>
            Assert.That(PlayModeLock.IconOf(null), Is.EqualTo(PlayModeLock.IconOf(PlayModeLock.OtherAgent)));

        [TestCase(10, "just now")]
        [TestCase(4 * 60, "4m ago")]
        [TestCase(3 * 3600, "3h ago")]
        [TestCase(72 * 3600, "3d ago")]
        public void AgoReadsAtAGlance(int secondsAgo, string expected) =>
            Assert.That(AgentPresence.Ago(k_Now.AddSeconds(-secondsAgo), k_Now), Is.EqualTo(expected));
    }
}
