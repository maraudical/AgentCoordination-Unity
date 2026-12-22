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
        [TestCase("Codex", "Codex")]
        [TestCase("GPT-5", "Codex")]
        [TestCase("gemini", "Gemini")]
        [TestCase("Gemini CLI", "Gemini")]
        [TestCase("VSCode GitHub Copilot", "GitHub Copilot")]
        [TestCase("Copilot (GPT-5)", "GitHub Copilot")]
        [TestCase("Unity AI Assistant", "Unity AI")]
        [TestCase("xAI Grok", "Grok")]
        [TestCase("xAI", "Grok")]
        [TestCase("DeepSeek", "DeepSeek")]
        [TestCase("OpenAI", "Codex")]
        [TestCase("ChatGPT", "Codex")]
        [TestCase("Windsurf", "Windsurf")]
        [TestCase("Mistral", "Mistral")]
        [TestCase("Mistral Vibe", "Mistral")]
        [TestCase("Devstral", "Mistral")]
        [TestCase("Junie", "Junie")]
        [TestCase("JetBrains Junie", "Junie")]
        [TestCase("Amazon Q", "Amazon Q")]
        [TestCase("Amazon Q Developer", "Amazon Q")]
        [TestCase("Roo Code", "Roo Code")]
        [TestCase("Roo", "Roo Code")]
        [TestCase("Kilo Code", "Kilo Code")]
        [TestCase("Trae", "Trae")]
        [TestCase("Amp", "Amp")]
        [TestCase("Sourcegraph Amp", "Amp")]
        [TestCase("Goose", "Goose")]
        [TestCase("OpenCode", "OpenCode")]
        [TestCase("Devin", "Devin")]
        [TestCase("Kimi K2", "Kimi")]
        [TestCase("Moonshot", "Kimi")]
        [TestCase("GLM-4.6", "GLM")]
        [TestCase("Z.ai", "GLM")]
        [TestCase("Llama 4", "Llama")]
        [TestCase("Meta AI", "Llama")]
        [TestCase("Perplexity", "Perplexity")]
        [TestCase("Roo Code (Claude)", "Roo Code")]
        public void AgentNamesMatchTheirAI(string name, string expected)
        {
            Assert.That(PlayModeLock.IdentifyAgent(name)?.Name, Is.EqualTo(expected));
        }

        [TestCase("Shadow pass fix")]
        [TestCase("Unity")]
        [TestCase("recursor test")]
        [TestCase("Root motion fix")]
        [TestCase("Ramp up amplitude")]
        [TestCase("Metadata cleanup")]
        [TestCase("Kilogram units")]
        [TestCase("Mistrial")]
        [TestCase("Q4 numbers")]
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
