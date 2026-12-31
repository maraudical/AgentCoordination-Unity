using System;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class SceneEditsTests
    {
        [Test]
        public void AnEditThatWaitsInLineNeedsAPurpose()
        {
            Assert.Throws<ArgumentException>(() =>
                SceneEdits.TryRun("Tests", "Assets/None.unity", _ => { }, out _, " ", TurnPriority.P2, "A test"));
        }

        [Test]
        public void ARefusalForABusyEditorSaysHowToGetInLine()
        {
            Assert.That(SceneEdits.LineHint, Does.Contain("purpose, priority, priorityReason and agent"));
            Assert.That(SceneEdits.LineHint, Does.Contain("loop of your own"));
        }
    }
}
