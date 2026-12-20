using System;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class EventLogTests
    {
        string m_Folder;
        string m_SavedPath;

        [SetUp]
        public void PointAtAScratchFile()
        {
            m_Folder = Path.Combine("Temp", "EventLogTests", Path.GetRandomFileName());
            m_SavedPath = EventLog.s_Path;
            EventLog.s_Path = Path.Combine(m_Folder, "Events.jsonl");
        }

        [TearDown]
        public void PutBackTheRealFile()
        {
            EventLog.s_Path = m_SavedPath;
            if (Directory.Exists(m_Folder))
                Directory.Delete(m_Folder, true);
        }

        [Test]
        public void EntriesReadBackOldestFirst()
        {
            EventLog.Write("lock.taken", "A", "first run");
            EventLog.Write("lock.released", "A");
            EventLog.Write("refresh.done", "");
            var entries = EventLog.ReadRecent();
            Assert.That(entries.ConvertAll(e => e.Kind), Is.EqualTo(new[] { "lock.taken", "lock.released", "refresh.done" }));
            Assert.That(entries[0].Detail, Is.EqualTo("first run"));
            Assert.That(entries[0].TimeUtc, Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(1)));
        }

        [Test]
        public void OnlyTheLastAskedForAreRead()
        {
            for (int i = 0; i < 30; i++)
                EventLog.Write("claim.written", "A", i.ToString());
            var entries = EventLog.ReadRecent(5);
            Assert.That(entries.ConvertAll(e => e.Detail), Is.EqualTo(new[] { "25", "26", "27", "28", "29" }));
        }

        [Test]
        public void LineCutShortByACrashIsSkipped()
        {
            EventLog.Write("lock.taken", "A");
            File.AppendAllText(EventLog.s_Path, "{\"Time\":\"2026-12-19T10:00:00Z\",\"Kind\":\"lock.rel");
            File.AppendAllText(EventLog.s_Path, "\n");
            EventLog.Write("lock.taken", "B");
            Assert.That(EventLog.ReadRecent().ConvertAll(e => e.Owner), Is.EqualTo(new[] { "A", "B" }));
        }

        [Test]
        public void LastActivityIsEachSessionsLatest()
        {
            File.WriteAllText(EnsureFolder(),
                "{\"Time\":\"2026-12-19T10:00:00.0000000Z\",\"Kind\":\"lock.taken\",\"Owner\":\"A\",\"Detail\":\"\"}\n" +
                "{\"Time\":\"2026-12-19T11:00:00.0000000Z\",\"Kind\":\"claim.written\",\"Owner\":\"B\",\"Detail\":\"\"}\n" +
                "{\"Time\":\"2026-12-19T12:00:00.0000000Z\",\"Kind\":\"lock.released\",\"Owner\":\"A\",\"Detail\":\"\"}\n" +
                "{\"Time\":\"2026-12-19T12:30:00.0000000Z\",\"Kind\":\"refresh.done\",\"Owner\":\"\",\"Detail\":\"\"}\n");
            var last = EventLog.LastActivity();
            Assert.That(last.Keys, Is.EquivalentTo(new[] { "A", "B" }));
            Assert.That(last["A"], Is.EqualTo(new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc)));
            Assert.That(last["b"], Is.EqualTo(new DateTime(2026, 12, 19, 11, 0, 0, DateTimeKind.Utc)), "Owner names match whatever their case.");
        }

        string EnsureFolder()
        {
            Directory.CreateDirectory(m_Folder);
            return EventLog.s_Path;
        }
    }
}
