using System;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class AgentMessagesTests
    {
        string m_Folder;
        string m_SavedFolder;
        string m_SavedEvents;

        [SetUp]
        public void PointAtAScratchFolder()
        {
            m_Folder = Path.Combine("Temp", "AgentMessagesTests", Path.GetRandomFileName());
            m_SavedFolder = AgentMessages.s_Folder;
            m_SavedEvents = EventLog.s_Path;
            AgentMessages.s_Folder = Path.Combine(m_Folder, "Messages");
            EventLog.s_Path = Path.Combine(m_Folder, "Events.jsonl");
        }

        [TearDown]
        public void PutBackTheRealFolder()
        {
            AgentMessages.s_Folder = m_SavedFolder;
            EventLog.s_Path = m_SavedEvents;
            if (Directory.Exists(m_Folder))
                Directory.Delete(m_Folder, true);
        }

        [Test]
        public void MessageReachesOnlyItsAddressee()
        {
            AgentMessages.Send("Save system", "Camera rig", "Leaving CameraController.cs to you.");
            var received = AgentMessages.ReadNew("Camera rig");
            Assert.That(received, Has.Count.EqualTo(1));
            Assert.That(received[0].From, Is.EqualTo("Save system"));
            Assert.That(received[0].Text, Is.EqualTo("Leaving CameraController.cs to you."));
            Assert.That(AgentMessages.PeekNew("Enemy waves"), Is.Empty);
        }

        [Test]
        public void BroadcastReachesEveryoneButTheSender()
        {
            AgentMessages.Send("Save system", AgentMessages.Everyone, "Refreshing in a minute.");
            Assert.That(AgentMessages.UnreadCount("Camera rig"), Is.EqualTo(1));
            Assert.That(AgentMessages.UnreadCount("Enemy waves"), Is.EqualTo(1));
            Assert.That(AgentMessages.UnreadCount("Save system"), Is.EqualTo(0));
        }

        [Test]
        public void MessagesReadOnceAreNotNewAgain()
        {
            AgentMessages.Send("A", "B", "one");
            AgentMessages.Send("A", AgentMessages.Everyone, "two");
            Assert.That(AgentMessages.ReadNew("B").ConvertAll(m => m.Text), Is.EqualTo(new[] { "one", "two" }));
            Assert.That(AgentMessages.ReadNew("B"), Is.Empty);
            AgentMessages.Send("C", "B", "three");
            Assert.That(AgentMessages.ReadNew("B").ConvertAll(m => m.Text), Is.EqualTo(new[] { "three" }));
            Assert.That(AgentMessages.History("B"), Has.Count.EqualTo(3));
        }

        [Test]
        public void PeekingLeavesMessagesUnread()
        {
            AgentMessages.Send("A", "B", "hello");
            Assert.That(AgentMessages.PeekNew("B"), Has.Count.EqualTo(1));
            Assert.That(AgentMessages.PeekNew("B"), Has.Count.EqualTo(1));
        }

        [Test]
        public void SessionNamedEveryoneDoesntGetTheBroadcastInbox()
        {
            Assert.That(AgentMessages.FileNameOf("everyone"), Is.Not.EqualTo("everyone"));
            Assert.That(AgentMessages.FileNameOf("a/b:c"), Is.EqualTo("a-b-c"));
        }

        [TestCase("", "B", "text")]
        [TestCase("A", "", "text")]
        [TestCase("A", "B", "  ")]
        public void MessageWithoutSenderAddresseeOrTextIsRefused(string from, string to, string text) =>
            Assert.Throws<ArgumentException>(() => AgentMessages.Send(from, to, text));

        [Test]
        public void SendingIsRecordedInTheEventLog()
        {
            AgentMessages.Send("A", "B", "hello");
            var entries = EventLog.ReadRecent();
            Assert.That(entries, Has.Count.EqualTo(1));
            Assert.That(entries[0].Kind, Is.EqualTo("message.sent"));
            Assert.That(entries[0].Detail, Does.Contain("to B"));
        }
    }
}
