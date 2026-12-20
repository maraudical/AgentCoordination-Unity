using System.IO;
using NUnit.Framework;
using AgentCoordination;

namespace AgentCoordination.Tests
{
    public class PlayModeLockAgentTests
    {
        [TestCase("Claude Code", "Claude")]
        [TestCase("claude-code", "Claude")]
        [TestCase("Claude Desktop", "Claude")]
        [TestCase("MyClaudeRun", "Claude")]
        [TestCase("Codex", "OpenAI")]
        [TestCase("GPT-5", "OpenAI")]
        [TestCase("gemini", "Gemini")]
        [TestCase("Gemini CLI", "Gemini")]
        [TestCase("VSCode GitHub Copilot", "GitHub Copilot")]
        [TestCase("Copilot (GPT-5)", "GitHub Copilot")]
        [TestCase("Unity AI Assistant", "Unity AI")]
        [TestCase("xAI Grok", "Grok")]
        [TestCase("xAI", "Grok")]
        [TestCase("DeepSeek", "DeepSeek")]
        [TestCase("OpenAI", "OpenAI")]
        [TestCase("ChatGPT", "OpenAI")]
        [TestCase("Windsurf", "Windsurf")]
        public void AgentNamesMatchTheirAI(string name, string expected)
        {
            Assert.That(PlayModeLock.IdentifyAgent(name)?.Name, Is.EqualTo(expected));
        }

        [TestCase("Shadow pass fix")]
        [TestCase("Unity")]
        [TestCase("recursor test")]
        [TestCase("")]
        [TestCase(null)]
        public void NamesWithoutAnAIMatchNone(string name)
        {
            Assert.That(PlayModeLock.IdentifyAgent(name), Is.Null);
        }

        [Test]
        public void CallsNoAIMadeHaveNoAgent()
        {
            Assert.That(PlayModeLock.DetectCallingAgent(out bool isFromMcp), Is.Null);
            Assert.That(isFromMcp, Is.False);
        }

        [Test]
        public void EveryAgentHasAnIconForBothSkins()
        {
            foreach (var agent in PlayModeLock.KnownAgents)
                AssertHasIcons(agent);
            AssertHasIcons(PlayModeLock.OtherAgent);
        }

        static void AssertHasIcons(PlayModeLock.Agent agent)
        {
            string folder = PlayModeLock.AgentIconFolder;
            bool hasOne = File.Exists($"{folder}/{agent.IconName}.png");
            bool hasBoth = File.Exists($"{folder}/{agent.IconName}-light.png") && File.Exists($"{folder}/{agent.IconName}-dark.png");
            Assert.That(hasOne || hasBoth, $"{agent.Name} has no icon in {folder}");
        }

        [Test]
        public void OwnerWithNoKnownAIStillGetsAnIcon() =>
            Assert.That(PlayModeLock.IconOf(null), Is.EqualTo(PlayModeLock.IconOf(PlayModeLock.OtherAgent)));
    }
}
