using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class BridgePinTests
    {
        const string k_Relay = "C:\\Users\\someone\\.unity/relay\\relay_win.exe";
        string m_Root;
        string m_Home;
        string m_Project;

        [SetUp]
        public void MakeFolders()
        {
            m_Root = Path.GetFullPath(Path.Combine("Temp", "BridgePinTests", Path.GetRandomFileName()));
            m_Home = Path.Combine(m_Root, "home");
            m_Project = Path.Combine(m_Root, "project").Replace('\\', '/');
            Directory.CreateDirectory(m_Home);
            Directory.CreateDirectory(m_Project);
        }

        [TearDown]
        public void RemoveFolders()
        {
            if (Directory.Exists(m_Root))
                Directory.Delete(m_Root, true);
        }

        void WriteClaudeConfig(string extraServer = "") => File.WriteAllText(Path.Combine(m_Home, ".claude.json"),
            "{\"numStartups\": 12, \"mcpServers\": {\"unity-mcp\": {\"command\": \"" + k_Relay.Replace("\\", "\\\\") + "\", \"args\": [\"--mcp\"], \"env\": {}}" + extraServer + "}, " +
            "\"projects\": {\"" + m_Project + "\": {\"allowedTools\": []}}}");

        MiniJson.Object ClaudeProject()
        {
            var root = (MiniJson.Object)MiniJson.Parse(File.ReadAllText(Path.Combine(m_Home, ".claude.json")));
            return (MiniJson.Object)((MiniJson.Object)root["projects"])[m_Project];
        }

        [Test]
        public void ClaudeCodeGetsAPinnedServerOfTheSameNameForThisProjectOnly()
        {
            WriteClaudeConfig();
            BridgePin.Sync(m_Project, m_Home, isOn: true);

            var server = (MiniJson.Object)((MiniJson.Object)ClaudeProject()["mcpServers"])["unity-mcp"];
            Assert.That(server["command"], Is.EqualTo(k_Relay));
            Assert.That((List<object>)server["args"], Is.EqualTo(new List<object> { "--mcp", "--project-path", m_Project }));
            var root = (MiniJson.Object)MiniJson.Parse(File.ReadAllText(Path.Combine(m_Home, ".claude.json")));
            Assert.That((List<object>)((MiniJson.Object)((MiniJson.Object)root["mcpServers"])["unity-mcp"])["args"], Is.EqualTo(new List<object> { "--mcp" }), "the user-wide server stays as it was");
            Assert.That(root["numStartups"], Is.EqualTo(12d), "the rest of the file stays as it was");
        }

        [Test]
        public void TurningThePinOffTakesOutOnlyThePackagesEntry()
        {
            WriteClaudeConfig();
            BridgePin.Sync(m_Project, m_Home, isOn: true);
            BridgePin.Sync(m_Project, m_Home, isOn: false);

            var project = ClaudeProject();
            Assert.That(project["mcpServers"], Is.Null);
            Assert.That(project["allowedTools"], Is.Not.Null);
        }

        [Test]
        public void ServersThatDontStartTheRelayAreLeftAlone()
        {
            WriteClaudeConfig(", \"other\": {\"command\": \"node\", \"args\": [\"server.js\"]}");
            BridgePin.Sync(m_Project, m_Home, isOn: true);

            var servers = (MiniJson.Object)ClaudeProject()["mcpServers"];
            Assert.That(servers["other"], Is.Null);
            Assert.That(servers["unity-mcp"], Is.Not.Null);
        }

        [Test]
        public void APinToAnotherProjectOrEditorIsReplacedByThisProject()
        {
            var server = new MiniJson.Object();
            server["command"] = k_Relay;
            server["args"] = new List<object> { "--mcp", "--instance-id", "123", "--project-path", "C:/Elsewhere", "--debug" };

            var pinned = BridgePin.Pinned(server, m_Project);

            Assert.That((List<object>)pinned["args"], Is.EqualTo(new List<object> { "--mcp", "--debug", "--project-path", m_Project }));
        }

        [Test]
        public void GeminiGetsThePinInTheProjectsOwnSettings()
        {
            Directory.CreateDirectory(Path.Combine(m_Home, ".gemini"));
            File.WriteAllText(Path.Combine(m_Home, ".gemini", "settings.json"),
                "{\"mcpServers\": {\"unity-mcp\": {\"command\": \"" + k_Relay.Replace("\\", "\\\\") + "\", \"args\": [\"--mcp\"]}}}");

            Directory.CreateDirectory(Path.Combine(m_Project, ".gemini"));
            BridgePin.Sync(m_Project, m_Home, isOn: true);

            var root = (MiniJson.Object)MiniJson.Parse(File.ReadAllText(Path.Combine(m_Project, ".gemini", "settings.json")));
            var server = (MiniJson.Object)((MiniJson.Object)root["mcpServers"])["unity-mcp"];
            Assert.That(BridgePin.PinnedProject(server), Is.EqualTo(m_Project));
        }

        [Test]
        public void NoToolFolderIsMadeInTheProject()
        {
            Directory.CreateDirectory(Path.Combine(m_Home, ".cursor"));
            File.WriteAllText(Path.Combine(m_Home, ".cursor", "mcp.json"),
                "{\"mcpServers\": {\"unity-mcp\": {\"command\": \"" + k_Relay.Replace("\\", "\\\\") + "\", \"args\": [\"--mcp\"]}}}");

            BridgePin.Sync(m_Project, m_Home, isOn: true);

            Assert.That(Directory.Exists(Path.Combine(m_Project, ".cursor")), Is.False);
        }

        [Test]
        public void ACloneFolderNamesItsMainProject()
        {
            Assert.That(CloneEditor.MainProjectOf("C:/Game/Library/VP/mppm1234"), Is.EqualTo("C:/Game"));
            Assert.That(CloneEditor.MainProjectOf("C:\\Game\\Library\\VP\\mppm1234\\"), Is.EqualTo("C:/Game"));
            Assert.That(CloneEditor.MainProjectOf("C:/Game"), Is.Null);
        }

        [Test]
        public void TheMainEditorIsNotAClone()
        {
            Assert.That(CloneEditor.IsClone, Is.False);
        }
    }
}
