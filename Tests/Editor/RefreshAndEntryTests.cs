using System;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class RefreshAndEntryTests
    {
        string m_Project;

        [SetUp]
        public void MakeProject() => m_Project = Path.GetFullPath(Path.Combine("Temp", "RefreshAndEntryTests", Path.GetRandomFileName()));

        [TearDown]
        public void DeleteProject()
        {
            if (Directory.Exists(m_Project))
                Directory.Delete(m_Project, true);
        }

        [Test]
        public void OthersStillEditingHoldTheRefreshBack()
        {
            string reason = SharedRefresh.EditingHoldReason(new[] { "Camera rig", "Save system" }, new[] { "Save system" });
            Assert.That(reason, Is.EqualTo("still editing: Camera rig"));
        }

        [Test]
        public void SessionsInTheRefreshLineDontHoldItBack() =>
            Assert.That(SharedRefresh.EditingHoldReason(new[] { "Save system" }, new[] { "Save system" }), Is.Null);

        [TestCase("Assets/Player.cs", true)]
        [TestCase("Assets/Game.asmdef", true)]
        [TestCase("Assets/Game.ASMREF", true)]
        [TestCase("Assets/Player.cs.meta", false)]
        [TestCase("Assets/Hero.prefab", false)]
        public void OnlyFilesThatDecideTheCompileAreScripts(string path, bool isScript) =>
            Assert.That(PlayModeLock.IsScriptPath(path), Is.EqualTo(isScript));

        [Test]
        public void ChangedScriptsAreFoundInAssetsAndEmbeddedPackagesOnly()
        {
            var since = DateTime.UtcNow.AddMinutes(-1);
            Write("Assets/Scripts/New.cs");
            Write("Assets/Scripts/Notes.txt");
            Write("Assets/Samples~/Hidden.cs");
            Write("Assets/.git/Hidden.cs");
            Write("Packages/com.example.tool/package.json");
            Write("Packages/com.example.tool/Editor/Tool.asmdef");
            Write("Packages/NotAPackage/Loose.cs");
            string old = Write("Assets/Scripts/Old.cs");
            File.SetLastWriteTimeUtc(old, since.AddMinutes(-10));

            var changed = PlayModeLock.ChangedScripts(since, m_Project);
            Assert.That(changed, Is.EquivalentTo(new[] { "Assets/Scripts/New.cs", "Packages/com.example.tool/Editor/Tool.asmdef" }));
        }

        string Write(string relative)
        {
            string path = Path.Combine(m_Project, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "x");
            return path;
        }
    }
}
