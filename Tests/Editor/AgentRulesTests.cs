using NUnit.Framework;
using Outcome = AgentCoordination.AgentRules.Outcome;

namespace AgentCoordination.Tests
{
    public class AgentRulesTests
    {
        const string k_OldRules = "## Sharing the Unity Editor\n- Old rule.";
        const string k_NewRules = "## Sharing the Unity Editor\n- New rule.";
        const string k_ProjectText = "# Project\n\n- A rule of the project's own.\n";

        static string Added(string rules) => Sync(k_ProjectText, rules, shouldAdd: true, out _);

        static string Sync(string text, string rules, bool shouldAdd, out Outcome outcome, bool shouldReplaceEdited = false)
        {
            outcome = AgentRules.SyncText(text, rules, shouldAdd, shouldReplaceEdited, out string updated);
            return updated;
        }

        [Test]
        public void SectionIsAddedAfterTheProjectsOwnText()
        {
            string text = Sync(k_ProjectText, k_OldRules, shouldAdd: true, out var outcome);
            Assert.That(outcome, Is.EqualTo(Outcome.Added));
            Assert.That(text, Does.StartWith(k_ProjectText.TrimEnd()));
            Assert.That(text, Does.Contain("- Old rule."));
            Assert.That(AgentRules.StateOfText(text, k_OldRules), Is.EqualTo(Outcome.UpToDate));
        }

        [Test]
        public void MissingSectionIsNotAddedAgain()
        {
            Sync(k_ProjectText, k_OldRules, shouldAdd: false, out var outcome);
            Assert.That(outcome, Is.EqualTo(Outcome.Absent));
        }

        [Test]
        public void UneditedSectionFollowsThePackagesRules()
        {
            string text = Sync(Added(k_OldRules), k_NewRules, shouldAdd: false, out var outcome);
            Assert.That(outcome, Is.EqualTo(Outcome.Updated));
            Assert.That(text, Does.Contain("- New rule.").And.Not.Contain("- Old rule."));
            Assert.That(text, Does.StartWith(k_ProjectText.TrimEnd()));
            Assert.That(AgentRules.StateOfText(text, k_NewRules), Is.EqualTo(Outcome.UpToDate));
        }

        [Test]
        public void SectionEditedByHandIsLeftAlone()
        {
            string edited = Added(k_OldRules).Replace("- Old rule.", "- Old rule, as this project wants it.");
            string text = Sync(edited, k_NewRules, shouldAdd: false, out var outcome);
            Assert.That(outcome, Is.EqualTo(Outcome.EditedByHand));
            Assert.That(text, Is.EqualTo(edited));
        }

        [Test]
        public void ReplacingOverwritesAnEditedSectionOnly()
        {
            string edited = Added(k_OldRules).Replace("- Old rule.", "- Edited.") + "\n- A rule added after the section.\n";
            string text = Sync(edited, k_NewRules, shouldAdd: false, out var outcome, shouldReplaceEdited: true);
            Assert.That(outcome, Is.EqualTo(Outcome.Updated));
            Assert.That(text, Does.Contain("- New rule.").And.Not.Contain("- Edited."));
            Assert.That(text, Does.Contain("- A rule added after the section."));
            Assert.That(text, Does.StartWith(k_ProjectText.TrimEnd()));
        }

        [Test]
        public void UpToDateSectionIsNotRewritten()
        {
            string text = Added(k_OldRules);
            string again = Sync(text, k_OldRules, shouldAdd: true, out var outcome);
            Assert.That(outcome, Is.EqualTo(Outcome.UpToDate));
            Assert.That(again, Is.EqualTo(text));
        }

        [Test]
        public void WindowsLineEndingsAreKept()
        {
            string text = Sync(k_ProjectText.Replace("\n", "\r\n"), k_OldRules, shouldAdd: true, out _);
            Assert.That(text.Replace("\r\n", string.Empty), Does.Not.Contain("\n"));
            string updated = Sync(text, k_NewRules, shouldAdd: false, out var outcome);
            Assert.That(outcome, Is.EqualTo(Outcome.Updated));
            Assert.That(updated.Replace("\r\n", string.Empty), Does.Not.Contain("\n"));
        }

        [Test]
        public void SectionWithoutAHashCountsAsEditedUnlessItMatches()
        {
            const string unhashed = "# Project\n\n<!-- agent-coordination:begin -->\n## Sharing the Unity Editor\n- Old rule.\n<!-- agent-coordination:end -->\n";
            Assert.That(AgentRules.StateOfText(unhashed, k_OldRules), Is.EqualTo(Outcome.Updated));
            Assert.That(AgentRules.StateOfText(unhashed, k_NewRules), Is.EqualTo(Outcome.EditedByHand));
        }
    }
}
