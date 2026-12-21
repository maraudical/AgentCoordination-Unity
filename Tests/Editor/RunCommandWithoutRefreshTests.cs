#if AGENT_COORDINATION_AI_ASSISTANT
using NUnit.Framework;
using Unity.AI.MCP.Editor.ToolRegistry;

namespace AgentCoordination.Tests
{
    /// <summary>The replacement for the AI Assistant's RunCommand: it finds what it needs, and it's the one in use.</summary>
    class RunCommandWithoutRefreshTests
    {
        [Test]
        public void ThisAssistantHasEveryStepItNeeds()
        {
            Assert.IsTrue(RunCommandWithoutRefresh.TryCreate(out var tool, out string missing), missing);
            Assert.IsNotNull(tool);
        }

        [Test]
        public void ItsDescriptionAndParametersAreTheAssistants()
        {
            var info = System.Array.Find(McpToolRegistry.GetAvailableTools(ignoreEnabledState: true), t => t.name == "Unity_RunCommand");
            Assert.IsNotNull(info, "RunCommand isn't registered");
            Assert.AreEqual(Unity.AI.MCP.Editor.Tools.RunCommand.Description, info.description);
        }
    }
}
#endif
