using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace AgentCoordination.Tests
{
    public class EditClaimsTests
    {
        string m_Folder;

        [SetUp]
        public void MakeFolder() => m_Folder = Path.Combine("Temp", "EditClaimsTests", Path.GetRandomFileName());

        [TearDown]
        public void DeleteFolder()
        {
            if (Directory.Exists(m_Folder))
                Directory.Delete(m_Folder, true);
        }

        [TestCase("Assets/Scripts/Player.cs", "Assets/Scripts/Player.cs", true)]
        [TestCase("Assets/Scripts/Player.cs", "Assets/Scripts/Player.cs.meta", false)]
        [TestCase("Assets/Scripts/Player.cs", "Assets/Scripts/PlayerInput.cs", false)]
        [TestCase("assets\\scripts\\player.CS", "Assets/Scripts/Player.cs", true)]
        [TestCase("./Assets/Scripts/Player.cs", "Assets/Scripts/Player.cs", true)]
        public void FileEntryCoversThatFileOnly(string entry, string path, bool isCovered) =>
            Assert.That(EditClaims.Matches(entry, path), Is.EqualTo(isCovered));

        [TestCase("Assets/Art/", "Assets/Art/Characters/Hero.prefab", true)]
        [TestCase("Assets/Art/", "Assets/Art", true)]
        [TestCase("Assets/Art/", "Assets/Artwork/Hero.prefab", false)]
        [TestCase("ProjectSettings/", "ProjectSettings/TagManager.asset", true)]
        public void FolderEntryCoversEverythingUnderIt(string entry, string path, bool isCovered) =>
            Assert.That(EditClaims.Matches(entry, path), Is.EqualTo(isCovered));

        [TestCase("Assets/Prefabs/Enemy*.prefab", "Assets/Prefabs/EnemyBoss.prefab", true)]
        [TestCase("Assets/Prefabs/Enemy*.prefab", "Assets/Prefabs/Bosses/EnemyBoss.prefab", false)]
        [TestCase("Assets/**/*.shader", "Assets/Shaders/Water/Water.shader", true)]
        [TestCase("Assets/**/*.shader", "Assets/Water.shader", true)]
        [TestCase("Assets/**/*.shader", "Packages/Water.shader", false)]
        [TestCase("Assets/Level?.unity", "Assets/Level2.unity", true)]
        [TestCase("Assets/Level?.unity", "Assets/Level12.unity", false)]
        public void PatternsMatchLikeGlobs(string entry, string path, bool isCovered) =>
            Assert.That(EditClaims.Matches(entry, path), Is.EqualTo(isCovered));

        [Test]
        public void CommentsAndBlankLinesAreNotEntries()
        {
            Directory.CreateDirectory(m_Folder);
            File.WriteAllText(Path.Combine(m_Folder, "Session A.claim"), "# the save system\n\nAssets/Save.cs\n  Assets/Prefabs/  \n");
            var claims = EditClaims.Read(m_Folder, 20);
            Assert.That(claims, Has.Count.EqualTo(1));
            Assert.That(claims[0].Owner, Is.EqualTo("Session A"));
            Assert.That(claims[0].Entries, Is.EqualTo(new[] { "Assets/Save.cs", "Assets/Prefabs/" }));
            Assert.That(claims[0].IsStale, Is.False);
        }

        [Test]
        public void ClaimNotWrittenForItsLifetimeIsStale()
        {
            Directory.CreateDirectory(m_Folder);
            string path = Path.Combine(m_Folder, "Old.claim");
            File.WriteAllText(path, "Assets/Old.cs");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-30));
            Assert.That(EditClaims.Read(m_Folder, 20)[0].IsStale, Is.True);
        }

        [Test]
        public void OnlyOthersFreshClaimsBlockAPath()
        {
            var claims = new List<EditClaims.Claim>
            {
                new() { Owner = "Me", Entries = { "Assets/Player.cs" } },
                new() { Owner = "Gone", IsStale = true, Entries = { "Assets/Player.cs" } },
                new() { Owner = "Other", Entries = { "Assets/Enemy.cs" } }
            };
            Assert.That(EditClaims.OthersCovering(claims, "Assets/Player.cs", "Me"), Is.Empty);
            var forSomeoneElse = EditClaims.OthersCovering(claims, "Assets/Player.cs", "Someone");
            Assert.That(forSomeoneElse, Has.Count.EqualTo(1));
            Assert.That(forSomeoneElse[0].Owner, Is.EqualTo("Me"));
            Assert.That(EditClaims.OthersCovering(claims, "Assets/Enemy.cs", "Me")[0].Owner, Is.EqualTo("Other"));
        }

        static EditClaims.Claim WrittenAt(DateTime writtenUtc, bool isStale = false) =>
            new EditClaims.Claim { Owner = "Me", WrittenUtc = writtenUtc, IsStale = isStale, Entries = new List<string> { "Assets/" } };

        [Test]
        public void AClaimWithNoRefreshYetIsEditing() =>
            Assert.That(EditClaims.IsEditing(WrittenAt(DateTime.UtcNow), null), Is.True);

        [Test]
        public void AClaimLeftInPlaceAfterItsRefreshRanIsNotEditing()
        {
            var written = DateTime.UtcNow.AddMinutes(-5);
            Assert.That(EditClaims.IsEditing(WrittenAt(written), written.AddMinutes(1)), Is.False);
        }

        [Test]
        public void AClaimWrittenAgainAfterItsRefreshIsEditingAgain()
        {
            var refreshed = DateTime.UtcNow.AddMinutes(-5);
            Assert.That(EditClaims.IsEditing(WrittenAt(refreshed.AddSeconds(30)), refreshed), Is.True);
        }

        static EditClaims.Claim Claiming(string owner, params string[] entries) =>
            new EditClaims.Claim { Owner = owner, WrittenUtc = DateTime.UtcNow, Entries = new List<string>(entries) };

        static readonly DateTime k_Now = new DateTime(2026, 12, 22, 23, 0, 0, DateTimeKind.Utc);

        static Dictionary<string, DateTime> Written(string path, double minutesAgo) =>
            new Dictionary<string, DateTime> { [path] = k_Now.AddMinutes(-minutesAgo) };

        [Test]
        public void AnEditorWithNoChangedScriptsDoesntHoldTheRefresh()
        {
            var claims = new[] { Claiming("Physics", "Assets/Scripts/Physics/"), Claiming("Jitter", "Assets/Scripts/Push.cs") };
            var holding = EditClaims.EditingOwnersOf(claims, Written("Assets/Scripts/Push.cs", 1), k_Now, 20);
            Assert.That(holding, Is.EqualTo(new[] { "Jitter" }));
        }

        [Test]
        public void AnEditorWhoseChangedScriptIsPendingHoldsTheRefresh()
        {
            var claims = new[] { Claiming("Physics", "Assets/Scripts/Physics/") };
            var holding = EditClaims.EditingOwnersOf(claims, Written("Assets/Scripts/Physics/Island.cs", 1), k_Now, 20);
            Assert.That(holding, Is.EqualTo(new[] { "Physics" }));
        }

        [Test]
        public void NothingPendingHoldsNobody()
        {
            var claims = new[] { Claiming("Physics", "Assets/") };
            Assert.That(EditClaims.EditingOwnersOf(claims, new Dictionary<string, DateTime>(), k_Now, 20), Is.Empty);
        }

        [Test]
        public void AClaimKeptFreshWithoutWritingItsScriptsDoesntHold()
        {
            var claims = new[] { Claiming("Physics", "Assets/") };
            Assert.That(EditClaims.EditingOwnersOf(claims, Written("Assets/A.cs", 30), k_Now, 20), Is.Empty);
        }

        [Test]
        public void AStaleClaimDoesntHoldEvenWithARecentWrite()
        {
            var claim = Claiming("Physics", "Assets/");
            claim.IsStale = true;
            Assert.That(EditClaims.EditingOwnersOf(new[] { claim }, Written("Assets/A.cs", 1), k_Now, 20), Is.Empty);
        }

        [Test]
        public void AStaleClaimIsNeverEditing() =>
            Assert.That(EditClaims.IsEditing(WrittenAt(DateTime.UtcNow.AddHours(-1), isStale: true), null), Is.False);
    }
}
