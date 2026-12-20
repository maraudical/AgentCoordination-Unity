using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class ProjectGuardTests
    {
        static string Project => ProjectGuard.ProjectPath;

        [Test]
        public void ThisProjectPassesHoweverItIsWritten()
        {
            Assert.That(ProjectGuard.IsThisProject(Project), Is.True);
            Assert.That(ProjectGuard.IsThisProject(Project + "/"), Is.True);
            Assert.That(ProjectGuard.IsThisProject(Project.Replace('/', '\\')), Is.True);
            Assert.That(ProjectGuard.IsThisProject(Project + "/Assets"), Is.True);
            Assert.That(ProjectGuard.IsThisProject(Project + "/Assets/../"), Is.True);
        }

        [Test]
        public void AnotherProjectIsRefused()
        {
            string sibling = Project + "-Other";
            Assert.That(ProjectGuard.IsThisProject(sibling), Is.False);
            Assert.That(ProjectGuard.IsThisProject(Path.GetDirectoryName(Project)), Is.False);
            Assert.That(ProjectGuard.IsThisProject(""), Is.False);
            Assert.That(ProjectGuard.IsThisProject(null), Is.False);
            Assert.Throws<WrongProjectException>(() => ProjectGuard.Require(sibling));
            Assert.DoesNotThrow(() => ProjectGuard.Require(Project));
        }
    }
}
