using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentCoordination
{
    /// <summary>
    /// What each session is editing: its edit claim, <c>Temp/EditClaims/&lt;owner&gt;.claim</c>, plain text so it can be
    /// written from a shell. One entry per line, project-relative:
    /// <list type="bullet">
    /// <item>a file, script or asset alike: <c>Assets/Scripts/Player.cs</c>, <c>Assets/Prefabs/Enemy.prefab</c>,
    /// <c>ProjectSettings/TagManager.asset</c>;</item>
    /// <item>a folder, ending in <c>/</c>: everything under it (<c>Assets/Art/Characters/</c>);</item>
    /// <item>a pattern: <c>*</c> within a folder name, <c>**</c> across folders, <c>?</c> one character
    /// (<c>Assets/Prefabs/Enemy*.prefab</c>, <c>Assets/**/*.shader</c>).</item>
    /// </list>
    /// Blank lines and lines starting with <c>#</c> are ignored. A claim not written for <see cref="LifetimeMinutes"/> is
    /// stale: it still names its owner, but no longer holds anyone back. Others' fresh claims are what the edit guard
    /// (the recovery script's <c>check</c> and <c>hook</c>, the git pre-commit check) and <see cref="SceneEdits"/> refuse.
    /// </summary>
    public static class EditClaims
    {
        /// <summary>One session's claim.</summary>
        public sealed class Claim
        {
            /// <summary>The session that wrote it (the file's name).</summary>
            public string Owner;
            /// <summary>When it was last written.</summary>
            public DateTime WrittenUtc;
            /// <summary>True when it hasn't been written for <see cref="LifetimeMinutes"/>.</summary>
            public bool IsStale;
            /// <summary>Its entries: files, folders (ending in <c>/</c>) and patterns, project-relative.</summary>
            public List<string> Entries = new List<string>();

            /// <summary>True when one of its entries covers <paramref name="path"/> (project-relative or absolute).</summary>
            public bool Covers(string path)
            {
                path = Normalize(path);
                foreach (string entry in Entries)
                    if (Matches(entry, path))
                        return true;
                return false;
            }
        }

        /// <summary>The folder the claims are kept in, relative to the project folder.</summary>
        public const string Folder = "Temp/EditClaims";
        /// <summary>A claim file's extension.</summary>
        public const string Extension = ".claim";
        /// <summary>How long a claim holds after it was last written (a setting: Preferences &gt; AI &gt; Coordination).</summary>
        public static float LifetimeMinutes => CoordinationSettings.EditClaimLifetimeMinutes;

        /// <summary>The claim file of <paramref name="owner"/>.</summary>
        public static string PathOf(string owner) => $"{Folder}/{owner}{Extension}";

        /// <summary>Every claim, stale ones included.</summary>
        public static List<Claim> Read() => Read(Folder, LifetimeMinutes);

        internal static List<Claim> Read(string folder, double lifetimeMinutes)
        {
            var claims = new List<Claim>();
            if (!Directory.Exists(folder))
                return claims;
            foreach (string path in Directory.GetFiles(folder, "*" + Extension))
            {
                try
                {
                    var written = File.GetLastWriteTimeUtc(path);
                    var claim = new Claim
                    {
                        Owner = Path.GetFileNameWithoutExtension(path),
                        WrittenUtc = written,
                        IsStale = (DateTime.UtcNow - written).TotalMinutes > lifetimeMinutes
                    };
                    foreach (string line in File.ReadAllLines(path))
                    {
                        string entry = line.Trim();
                        if (entry.Length > 0 && !entry.StartsWith("#", StringComparison.Ordinal))
                            claim.Entries.Add(NormalizeEntry(entry));
                    }
                    claims.Add(claim);
                }
                catch (IOException)
                {
                    // Being rewritten right now: read again next time.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return claims;
        }

        /// <summary>
        /// The fresh claims of sessions other than <paramref name="owner"/> that cover <paramref name="path"/>: what to
        /// leave alone. Empty when the path is free (or only <paramref name="owner"/> claims it).
        /// </summary>
        public static List<Claim> OthersCovering(string path, string owner) => OthersCovering(Read(), path, owner);

        internal static List<Claim> OthersCovering(List<Claim> claims, string path, string owner)
        {
            var found = new List<Claim>();
            foreach (var claim in claims)
                if (!claim.IsStale && !string.Equals(claim.Owner, owner, StringComparison.OrdinalIgnoreCase) && claim.Covers(path))
                    found.Add(claim);
            return found;
        }

        /// <summary>
        /// False, with <paramref name="blocker"/> naming who has them, when another session's fresh claim covers any of
        /// <paramref name="paths"/>. Check before editing files or assets from C# (SceneEdits does).
        /// </summary>
        public static bool IsFreeFor(string owner, IEnumerable<string> paths, out string blocker)
        {
            var claims = Read();
            var taken = new List<string>();
            foreach (string path in paths)
                foreach (var claim in OthersCovering(claims, path, owner))
                    taken.Add($"{Normalize(path)} ({claim.Owner}, claim written {claim.WrittenUtc.ToLocalTime():HH:mm})");
            blocker = taken.Count == 0
                ? null
                : "claimed by another session, which is editing it: " + string.Join("; ", taken) +
                  ". Wait for its claim to go, message it (AgentMessages.Send), or ask the user";
            return blocker == null;
        }

        /// <summary>Who claims <paramref name="path"/>, preferring a fresh claim; null when nobody does.</summary>
        public static string ClaimantOf(string path)
        {
            Claim found = null;
            foreach (var claim in Read())
                if (claim.Covers(path) && (found == null || (found.IsStale && !claim.IsStale)))
                    found = claim;
            return found?.Owner;
        }

        /// <summary>When the last of <paramref name="owners"/>' fresh claims goes stale, or null when they have none.</summary>
        internal static DateTime? ExpiryOf(IReadOnlyCollection<string> owners) => ExpiryOf(Read(), owners, LifetimeMinutes);

        internal static DateTime? ExpiryOf(List<Claim> claims, IReadOnlyCollection<string> owners, double lifetimeMinutes)
        {
            DateTime? last = null;
            foreach (var claim in claims)
            {
                var expires = claim.WrittenUtc.AddMinutes(lifetimeMinutes);
                if (!claim.IsStale && owners.Contains(claim.Owner) && (last == null || expires > last))
                    last = expires;
            }
            return last;
        }

        /// <summary>
        /// The owners still editing: their claims are fresh and have been written since their last refresh started. A
        /// refresh says a session's edits are done, so a claim left in place after it doesn't hold the line back until it's
        /// written or touched again.
        /// </summary>
        public static List<string> EditingOwners()
        {
            var lastRefreshes = PlayModeLock.LastRefreshes();
            var owners = new List<string>();
            foreach (var claim in Read())
                if (IsEditing(claim, lastRefreshes.TryGetValue(claim.Owner, out var refreshed) ? refreshed : null))
                    owners.Add(claim.Owner);
            return owners;
        }

        /// <summary>
        /// The sessions a refresh taking in <paramref name="paths"/> (scripts changed on disk, not imported yet) waits for:
        /// owners of fresh claims covering one of them that was written within <see cref="LifetimeMinutes"/>. Activity is
        /// read from the files, not the claim: touching a claim keeps others off its files, but only writing them holds the
        /// line, so a claim kept fresh after its edits are done (a forgotten keep-alive) holds nobody back.
        /// </summary>
        public static List<string> EditingOwnersOf(IReadOnlyCollection<string> paths)
        {
            var writes = new Dictionary<string, DateTime>();
            foreach (string path in paths)
            {
                try
                {
                    writes[path] = File.GetLastWriteTimeUtc(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return EditingOwnersOf(Read(), writes, DateTime.UtcNow, LifetimeMinutes);
        }

        internal static List<string> EditingOwnersOf(IEnumerable<Claim> claims, IReadOnlyDictionary<string, DateTime> pendingWrites,
            DateTime nowUtc, float activeMinutes)
        {
            var owners = new List<string>();
            foreach (var claim in claims)
            {
                if (claim.IsStale || owners.Contains(claim.Owner))
                    continue;
                foreach (var write in pendingWrites)
                {
                    if ((nowUtc - write.Value).TotalMinutes > activeMinutes || !claim.Covers(write.Key))
                        continue;
                    owners.Add(claim.Owner);
                    break;
                }
            }
            return owners;
        }

        /// <summary>
        /// True when <paramref name="claim"/> says its owner is still editing: it's fresh, and it was written after the
        /// owner's last refresh started (<paramref name="lastRefreshUtc"/>; null when it hasn't had one).
        /// </summary>
        internal static bool IsEditing(Claim claim, DateTime? lastRefreshUtc) =>
            !claim.IsStale && (lastRefreshUtc == null || claim.WrittenUtc > lastRefreshUtc.Value);

        /// <summary>
        /// True when the claim entry <paramref name="entry"/> covers <paramref name="path"/> (both project-relative, case
        /// ignored): the same file, anything under a folder entry ending in <c>/</c>, or a match for a pattern
        /// (<c>*</c>, <c>**</c>, <c>?</c>).
        /// </summary>
        public static bool Matches(string entry, string path)
        {
            entry = NormalizeEntry(entry);
            path = Normalize(path);
            if (entry.Length == 0 || path.Length == 0)
                return false;
            if (entry.EndsWith("/", StringComparison.Ordinal))
                return path.StartsWith(entry, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(path, entry.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            if (entry.IndexOfAny(new[] { '*', '?' }) < 0)
                return string.Equals(entry, path, StringComparison.OrdinalIgnoreCase);
            return Regex.IsMatch(path, PatternToRegex(entry), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static string PatternToRegex(string pattern)
        {
            var sb = new StringBuilder("^");
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    bool isFolders = i + 2 < pattern.Length && pattern[i + 2] == '/';
                    sb.Append(isFolders ? "(?:.*/)?" : ".*");
                    i += isFolders ? 2 : 1;
                }
                else if (c == '*')
                    sb.Append("[^/]*");
                else if (c == '?')
                    sb.Append("[^/]");
                else
                    sb.Append(Regex.Escape(c.ToString()));
            }
            return sb.Append('$').ToString();
        }

        // An entry as written, with its trailing slash kept (it marks a folder).
        static string NormalizeEntry(string entry)
        {
            bool isFolder = entry.TrimEnd().EndsWith("/", StringComparison.Ordinal) || entry.TrimEnd().EndsWith("\\", StringComparison.Ordinal);
            string normalized = Normalize(entry);
            return isFolder && normalized.Length > 0 ? normalized.TrimEnd('/') + "/" : normalized;
        }

        /// <summary>A path made project-relative with forward slashes, whatever a compiler, tool or shell wrote.</summary>
        public static string Normalize(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;
            path = path.Trim().Trim('"').Replace('\\', '/');
            string root = Directory.GetCurrentDirectory().Replace('\\', '/').TrimEnd('/') + "/";
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                path = path.Substring(root.Length);
            while (path.StartsWith("./", StringComparison.Ordinal))
                path = path.Substring(2);
            return path.TrimStart('/').TrimEnd('/');
        }
    }
}
