using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AgentCoordination.Tests
{
    public class StateFileTests
    {
        string m_Folder;

        [SetUp]
        public void MakeFolder()
        {
            m_Folder = Path.Combine("Temp", "StateFileTests", Path.GetRandomFileName());
        }

        [TearDown]
        public void DeleteFolder()
        {
            if (Directory.Exists(m_Folder))
                Directory.Delete(m_Folder, true);
        }

        [Test]
        public void WrittenTextReadsBackWholeWithNothingLeftBeside()
        {
            string path = Path.Combine(m_Folder, "nested", "state.json");
            Assert.That(StateFile.TryWrite(path, "first"), Is.True);
            Assert.That(StateFile.TryWrite(path, "second"), Is.True);
            Assert.That(StateFile.TryRead(path, out string text), Is.True);
            Assert.That(text, Is.EqualTo("second"));
            Assert.That(File.Exists(path + ".tmp"), Is.False);
        }

        [Test]
        public void FileHeldOpenByAReaderIsStillWritten()
        {
            string path = Path.Combine(m_Folder, "held.state");
            StateFile.TryWrite(path, "old");
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                Assert.That(StateFile.TryWrite(path, "new"), Is.True);
            StateFile.TryRead(path, out string text);
            Assert.That(text, Is.EqualTo("new"));
        }

        [Test]
        public void MissingFileReadsAsNothing()
        {
            Assert.That(StateFile.TryRead(Path.Combine(m_Folder, "missing.state"), out string text), Is.False);
            Assert.That(text, Is.Null);
        }

        [Test]
        public void UnreadableFileIsKeptBesideIt()
        {
            string path = Path.Combine(m_Folder, "broken.json");
            StateFile.TryWrite(path, "{ not json");
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("couldn't be read"));
            string copy = StateFile.KeepUnreadable(path, "test");
            Assert.That(copy, Is.Not.Null);
            Assert.That(File.ReadAllText(copy), Is.EqualTo("{ not json"));
        }
    }
}
