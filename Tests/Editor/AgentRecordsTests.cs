using System;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class AgentRecordsTests
    {
        static readonly DateTime k_Now = new DateTime(2026, 12, 22, 23, 0, 0, DateTimeKind.Utc);
        string m_Folder;

        [SetUp]
        public void CreateFolder() => m_Folder = Path.Combine(Path.GetTempPath(), "AgentRecordsTests-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void DeleteFolder()
        {
            if (Directory.Exists(m_Folder))
                Directory.Delete(m_Folder, true);
        }

        static AgentRecords.Record Named(string owner, string agent, DateTime at) =>
            new AgentRecords.Record { Owner = owner, Agent = agent, NamedUtcTicks = at.Ticks };

        [Test]
        public void ARecordIsFoundAgainAfterItsWritten()
        {
            AgentRecords.Write(m_Folder, Named("Head mesh: setup", "Claude", k_Now), k_Now);
            Assert.That(AgentRecords.Find(m_Folder, "Head mesh: setup", k_Now)?.Agent, Is.EqualTo("Claude"));
        }

        [Test]
        public void ARecordOlderThanAWeekIsForgotten()
        {
            AgentRecords.Write(m_Folder, Named("Old session", "Gemini", k_Now.AddDays(-8)), k_Now);
            Assert.That(AgentRecords.Find(m_Folder, "Old session", k_Now), Is.Null);
        }

        [Test]
        public void ASessionWithNoRecordHasNone() =>
            Assert.That(AgentRecords.Find(m_Folder, "Never seen", k_Now), Is.Null);
    }
}
