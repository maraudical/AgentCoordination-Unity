using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class EditGuardTests
    {
        const string k_Script = "C:/Project/Packages/com.maraudical.agent-coordination/Recovery~/edit-guard.ps1";
        string m_Project;

        [SetUp]
        public void MakeProject()
        {
            m_Project = Path.GetFullPath(Path.Combine("Temp", "EditGuardTests", Path.GetRandomFileName()));
            Directory.CreateDirectory(m_Project);
            // Its own repository, so the search for one stops here and never reaches the real project's.
            Directory.CreateDirectory(Path.Combine(m_Project, ".git", "hooks"));
        }

        [TearDown]
        public void DeleteProject()
        {
            if (Directory.Exists(m_Project))
                Directory.Delete(m_Project, true);
        }

        [Test]
        public void JsonReadsBackWithItsKeysInOrder()
        {
            const string text = "{\n  \"b\": 1,\n  \"a\": [\n    true,\n    null,\n    \"x\\\"y\"\n  ],\n  \"c\": {}\n}\n";
            Assert.That(MiniJson.Write(MiniJson.Parse(text)), Is.EqualTo(text));
        }

        [Test]
        public void JsonWithCommentsAndTrailingCommasStillReads()
        {
            var root = (MiniJson.Object)MiniJson.Parse("{ // a note\n \"a\": [1, 2,], /* more */ \"b\": \"c\", }");
            Assert.That(root["b"], Is.EqualTo("c"));
            Assert.That(((List<object>)root["a"]).Count, Is.EqualTo(2));
        }

        [Test]
        public void GuardIsAddedBesideOthersHooksAndTakenOutLeavingThem()
        {
            const string theirs = "{\n  \"model\": \"opus\",\n  \"hooks\": {\n    \"PreToolUse\": [\n      {\n        \"matcher\": \"Bash\",\n        \"hooks\": [\n          {\n            \"type\": \"command\",\n            \"command\": \"lint.sh\"\n          }\n        ]\n      }\n    ]\n  }\n}\n";
            var root = (MiniJson.Object)MiniJson.Parse(theirs);
            var group = Group();

            Assert.That(EditGuard.SetHookGroup(root, new[] { "hooks", "PreToolUse" }, true, group), Is.True);
            var groups = (List<object>)((MiniJson.Object)root["hooks"])["PreToolUse"];
            Assert.That(groups, Has.Count.EqualTo(2));
            Assert.That(EditGuard.SetHookGroup(root, new[] { "hooks", "PreToolUse" }, true, Group()), Is.False, "Already there: nothing changes.");

            Assert.That(EditGuard.SetHookGroup(root, new[] { "hooks", "PreToolUse" }, false, Group()), Is.True);
            Assert.That(MiniJson.Write(root), Is.EqualTo(theirs));
        }

        [Test]
        public void TakingTheGuardOutRemovesWhatOnlyItNeeded()
        {
            var root = new MiniJson.Object();
            root["model"] = "opus";
            EditGuard.SetHookGroup(root, new[] { "hooks", "PreToolUse" }, true, Group());
            EditGuard.SetHookGroup(root, new[] { "hooks", "PreToolUse" }, false, Group());
            Assert.That(MiniJson.Write(root), Is.EqualTo("{\n  \"model\": \"opus\"\n}\n"));
        }

        [Test]
        public void GuardIsRegisteredForEachToolTheProjectUses()
        {
            Directory.CreateDirectory(Path.Combine(m_Project, ".claude"));
            Directory.CreateDirectory(Path.Combine(m_Project, ".gemini"));
            var outcomes = EditGuard.Sync(m_Project, true, k_Script);

            Assert.That(outcomes.Keys, Is.EquivalentTo(new[] { ".claude/settings.local.json", ".gemini/settings.json", ".git/hooks/pre-commit" }));
            Assert.That(outcomes.Values, Has.All.EqualTo("registered"));
            Assert.That(File.ReadAllText(Path.Combine(m_Project, ".claude/settings.local.json")), Does.Contain("PreToolUse").And.Contain("edit-guard.ps1"));
            Assert.That(File.ReadAllText(Path.Combine(m_Project, ".gemini/settings.json")), Does.Contain("BeforeTool"));
            Assert.That(File.ReadAllText(Path.Combine(m_Project, ".git/hooks/pre-commit")), Does.Contain("precommit"));
            Assert.That(File.Exists(Path.Combine(m_Project, ".codex/hooks.json")), Is.False, "No .codex folder, so Codex isn't set up.");

            Assert.That(EditGuard.Sync(m_Project, true, k_Script).Values, Has.All.EqualTo("guarding"));
            EditGuard.Sync(m_Project, false, k_Script);
            Assert.That(File.Exists(Path.Combine(m_Project, ".git/hooks/pre-commit")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(m_Project, ".claude/settings.local.json")), Does.Not.Contain("edit-guard"));
        }

        [Test]
        public void RepositorysOwnPreCommitHookIsLeftAlone()
        {
            string hook = Path.Combine(m_Project, ".git/hooks/pre-commit");
            File.WriteAllText(hook, "#!/bin/sh\nnpm test\n");
            var outcomes = EditGuard.Sync(m_Project, true, k_Script);
            Assert.That(outcomes[".git/hooks/pre-commit"], Does.Contain("of its own"));
            Assert.That(File.ReadAllText(hook), Is.EqualTo("#!/bin/sh\nnpm test\n"));
        }

        [Test]
        public void SettingsThatArentJsonAreLeftAlone()
        {
            Directory.CreateDirectory(Path.Combine(m_Project, ".claude"));
            string path = Path.Combine(m_Project, ".claude/settings.local.json");
            File.WriteAllText(path, "not json at all");
            Assert.That(EditGuard.Sync(m_Project, true, k_Script)[".claude/settings.local.json"], Does.Contain("isn't plain JSON"));
            Assert.That(File.ReadAllText(path), Is.EqualTo("not json at all"));
        }

        static MiniJson.Object Group()
        {
            var hook = new MiniJson.Object();
            hook["type"] = "command";
            hook["command"] = EditGuard.Command(k_Script);
            var group = new MiniJson.Object();
            group["matcher"] = "Edit|Write";
            group["hooks"] = new List<object> { hook };
            return group;
        }
    }
}
