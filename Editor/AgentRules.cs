using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace AgentCoordination
{
    /// <summary>
    /// Keeps the package's instructions for agents in the project, in three layers, and in step with the package:
    /// <list type="number">
    /// <item>The rules (AgentRules.md) in a marked section of the project's AGENTS.md, which agents load at the start of
    /// every session, so they hold whether or not an agent goes looking for them.</item>
    /// <item>A line importing AGENTS.md into CLAUDE.md and GEMINI.md, where the project has those, for tools that read
    /// their own file instead.</item>
    /// <item>A skill with the longer how-to (Skills~/unity-agent-coordination), in .agents/skills and .claude/skills (and
    /// .gemini/skills when the project uses Gemini), for agents that load skills when a task calls for them.</item>
    /// </list>
    /// Each piece is put in once, the first time the package loads in a project. After that, each load brings the pieces
    /// still there up to date when the package's text has changed, unless someone has edited them by hand: each records
    /// a hash of the text the package wrote, and an edited piece is left as it is, with a warning (Preferences &gt;
    /// AI &gt; Coordination can replace it). A piece someone deleted stays deleted. Removing the package takes out the
    /// pieces nobody edited. The package never touches anything outside its own marked sections and skill files, so a
    /// project's own rules (outside the section) stay as they are, and win where they differ.
    /// </summary>
    public static partial class AgentRules
    {
        /// <summary>The file the rules go in, in the project folder.</summary>
        public const string AgentsFile = "AGENTS.md";
        /// <summary>Where the package's section starts (followed by the hash of what it wrote) and ends.</summary>
        public const string BeginMarker = "<!-- agent-coordination:begin";
        public const string EndMarker = "<!-- agent-coordination:end -->";
        /// <summary>The skill's folder name, in each skills folder.</summary>
        public const string SkillName = "unity-agent-coordination";

        // Files of other tools that import AGENTS.md when they're there; never made.
        static readonly string[] k_PointerFiles = { "CLAUDE.md", "GEMINI.md" };
        // Skill folders made when missing, and those used only when their tool's folder is already there.
        static readonly string[] k_SkillFolders = { ".agents/skills", ".claude/skills" };
        static readonly string[] k_OptionalSkillFolders = { ".gemini/skills" };

        const string k_Marker = "[AgentCoordination]";
        const string k_RecoveryScriptToken = "{{RecoveryScript}}";
        const string k_EditGuardScriptToken = "{{EditGuardScript}}";
        const string k_SkillHashPrefix = "<!-- agent-coordination:sha256=";
        const string k_WarnedKey = "AgentCoordination.AgentRules.Warned";

        static readonly Regex k_Block = new(@"<!-- agent-coordination:begin(?: sha256=(?<hash>[0-9a-f]+))? -->\r?\n(?<body>[\s\S]*?)\r?\n?<!-- agent-coordination:end -->(?:\r?\n)?");

        /// <summary>What happened to one of the pieces.</summary>
        public enum Outcome
        {
            /// <summary>Put in (the section added, the file made).</summary>
            Added,
            /// <summary>Brought up to date with the package.</summary>
            Updated,
            /// <summary>Already up to date.</summary>
            UpToDate,
            /// <summary>Edited by hand since the package wrote it, so left as it is.</summary>
            EditedByHand,
            /// <summary>AGENTS.md has rules of its own for these tools (and no section), so it was left as it is.</summary>
            HasOwnRules,
            /// <summary>Not there (deleted, or never put in), and left so.</summary>
            Absent,
            /// <summary>Taken out (the package is being removed).</summary>
            Removed,
            /// <summary>The package's own text couldn't be read; nothing was done.</summary>
            RulesMissing
        }

        /// <summary>Syncs on every load of the scripts, once the Editor ticks. Unity calls this.</summary>
        [OnCodeLoaded]
        public static void SyncOnLoad()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || Application.isBatchMode || CloneEditor.IsClone)
                return;
            Events.registeringPackages -= RemoveWithPackage;
            Events.registeringPackages += RemoveWithPackage;
            // On the first Editor tick, when the package's files can be read (not delayCall, which can stall).
            EditorApplication.CallbackFunction once = null;
            once = () =>
            {
                EditorApplication.update -= once;
                Sync();
            };
            EditorApplication.update += once;
        }

        /// <summary>
        /// Puts in the pieces that were never set up, and brings the ones still there up to date. With
        /// <paramref name="shouldReplaceEdited"/>, pieces edited by hand are replaced with the package's text too (the
        /// settings page's button). Returns what happened to each, by file.
        /// </summary>
        public static IReadOnlyDictionary<string, Outcome> Sync(bool shouldReplaceEdited = false)
        {
            var outcomes = new Dictionary<string, Outcome>();
            if (!TryReadPackageText("AgentRules.md", out string rules))
            {
                outcomes[AgentsFile] = Outcome.RulesMissing;
                return outcomes;
            }

            outcomes[AgentsFile] = SyncAgentsFile(rules, !CoordinationProjectSettings.HasSetUpAgentRules, shouldReplaceEdited);
            CoordinationProjectSettings.HasSetUpAgentRules = true;

            bool isFirstPointers = !CoordinationProjectSettings.HasSetUpPointers;
            foreach (string file in k_PointerFiles)
                outcomes[file] = SyncSection(file, PointerBody(), isFirstPointers && File.Exists(file), shouldReplaceEdited);
            CoordinationProjectSettings.HasSetUpPointers = true;

            if (TryReadPackageText($"Skills~/{SkillName}/SKILL.md", out string skill))
            {
                bool isFirstSkills = !CoordinationProjectSettings.HasSetUpSkills;
                foreach (string folder in SkillFolders())
                    outcomes[SkillPath(folder)] = SyncSkill(SkillPath(folder), skill, isFirstSkills, shouldReplaceEdited);
                CoordinationProjectSettings.HasSetUpSkills = true;
            }

            Report(outcomes);
            return outcomes;
        }

        /// <summary>One line per piece and what state it's in, for the settings page.</summary>
        public static string Describe()
        {
            if (!TryReadPackageText("AgentRules.md", out string rules))
                return "The package's rules couldn't be read.";
            var lines = new List<string> { $"{AgentsFile}: {Describe(StateOfSection(AgentsFile, rules))}" };
            foreach (string file in k_PointerFiles.Where(File.Exists))
                lines.Add($"{file}: {Describe(StateOfSection(file, PointerBody()))}");
            if (TryReadPackageText($"Skills~/{SkillName}/SKILL.md", out string skill))
            {
                foreach (string folder in SkillFolders())
                    lines.Add($"{SkillPath(folder)}: {Describe(StateOfSkill(SkillPath(folder), skill))}");
            }
            return string.Join("\n", lines);
        }

        static string Describe(Outcome state) => state switch
        {
            Outcome.UpToDate => "up to date",
            Outcome.Updated => "out of date (updates on the next load)",
            Outcome.EditedByHand => "edited by hand, so not updated",
            Outcome.HasOwnRules => "the project's own rules (no package section)",
            Outcome.Absent => "not there",
            _ => state.ToString()
        };

        static Outcome SyncAgentsFile(string rules, bool isFirstTime, bool shouldReplaceEdited)
        {
            if (!File.Exists(AgentsFile))
            {
                if (!isFirstTime)
                    return Outcome.Absent;
                return WriteText(AgentsFile, "# Agent Instructions\n\n" + Section(rules, "\n")) ? Outcome.Added : Outcome.RulesMissing;
            }
            if (!StateFile.TryRead(AgentsFile, out string text))
                return Outcome.RulesMissing;
            if (!k_Block.IsMatch(text) && HasOwnRules(text))
                return Outcome.HasOwnRules;
            return SyncSection(AgentsFile, rules, isFirstTime, shouldReplaceEdited);
        }

        // Updates the package's section in a file, or adds it at the end when shouldAdd.
        static Outcome SyncSection(string path, string body, bool shouldAdd, bool shouldReplaceEdited)
        {
            if (!StateFile.TryRead(path, out string text))
                return Outcome.Absent;
            var outcome = SyncText(text, body, shouldAdd, shouldReplaceEdited, out string updated);
            if (outcome is Outcome.Added or Outcome.Updated && !WriteText(path, updated))
                return StateOfText(text, body);
            return outcome;
        }

        /// <summary>
        /// What syncing the package's section into <paramref name="text"/> does, and the text after (the same text when
        /// nothing changes). Everything outside the section stays as it is, line endings included.
        /// </summary>
        internal static Outcome SyncText(string text, string body, bool shouldAdd, bool shouldReplaceEdited, out string updated)
        {
            updated = text;
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var match = k_Block.Match(text);
            if (!match.Success)
            {
                if (!shouldAdd)
                    return Outcome.Absent;
                updated = text.TrimEnd() + newline + newline + Section(body, newline);
                return Outcome.Added;
            }

            var state = StateOf(match, body);
            if (state == Outcome.UpToDate || (state == Outcome.EditedByHand && !shouldReplaceEdited))
                return state;
            updated = text.Substring(0, match.Index) + Section(body, newline) + text.Substring(match.Index + match.Length);
            return Outcome.Updated;
        }

        /// <summary>The state of the package's section in <paramref name="text"/>, against <paramref name="body"/>.</summary>
        internal static Outcome StateOfText(string text, string body)
        {
            var match = k_Block.Match(text);
            return match.Success ? StateOf(match, body) : Outcome.Absent;
        }

        static Outcome StateOfSection(string path, string body)
        {
            if (!StateFile.TryRead(path, out string text))
                return Outcome.Absent;
            var match = k_Block.Match(text);
            if (match.Success)
                return StateOf(match, body);
            return path == AgentsFile && HasOwnRules(text) ? Outcome.HasOwnRules : Outcome.Absent;
        }

        // Up to date, out of date (Updated: the package's text changed, the section didn't), or edited by hand (its text
        // no longer matches the hash it was written with; a section from before hashes counts as edited unless it's
        // exactly the package's text).
        static Outcome StateOf(Match match, string body)
        {
            string current = Normalize(match.Groups["body"].Value);
            string wanted = Normalize(body);
            string recorded = match.Groups["hash"].Success ? match.Groups["hash"].Value : null;
            if (current == wanted)
                return recorded == Hash(wanted) ? Outcome.UpToDate : Outcome.Updated;
            return recorded != null && recorded == Hash(current) ? Outcome.Updated : Outcome.EditedByHand;
        }

        static Outcome SyncSkill(string path, string skill, bool shouldAdd, bool shouldReplaceEdited)
        {
            var state = StateOfSkill(path, skill);
            switch (state)
            {
                case Outcome.UpToDate:
                    return state;
                case Outcome.Absent when !shouldAdd:
                    return state;
                case Outcome.EditedByHand when !shouldReplaceEdited:
                    return state;
            }
            return WriteText(path, SkillFile(skill)) ? state == Outcome.Absent ? Outcome.Added : Outcome.Updated : state;
        }

        static Outcome StateOfSkill(string path, string skill)
        {
            if (!StateFile.TryRead(path, out string text))
                return Outcome.Absent;
            string wanted = Normalize(skill);
            int at = text.LastIndexOf(k_SkillHashPrefix, StringComparison.Ordinal);
            string current = Normalize(at < 0 ? text : text.Substring(0, at));
            string recorded = at < 0 ? null : text.Substring(at + k_SkillHashPrefix.Length).Split(' ', '-', '\r', '\n')[0];
            if (current == wanted)
                return recorded == Hash(wanted) ? Outcome.UpToDate : Outcome.Updated;
            return recorded != null && recorded == Hash(current) ? Outcome.Updated : Outcome.EditedByHand;
        }

        static string SkillFile(string skill)
        {
            string body = Normalize(skill);
            return body + "\n\n" + k_SkillHashPrefix + Hash(body) + " (written by the Agent Coordination package, which updates this file while this line matches it; edit it and it's left as it is) -->\n";
        }

        // Takes out the pieces nobody edited when the package is removed, so a later install starts afresh.
        static void RemoveWithPackage(PackageRegistrationEventArgs args)
        {
            if (!args.removed.Any(p => p.name == PlayModeLock.PackageName))
                return;
            TryReadPackageText("AgentRules.md", out string rules);
            TryReadPackageText($"Skills~/{SkillName}/SKILL.md", out string skill);

            RemoveSection(AgentsFile, rules);
            foreach (string file in k_PointerFiles)
                RemoveSection(file, PointerBody());
            if (skill != null)
            {
                foreach (string folder in SkillFolders())
                {
                    string path = SkillPath(folder);
                    if (StateOfSkill(path, skill) is Outcome.UpToDate or Outcome.Updated && StateFile.TryDelete(path))
                        DeleteIfEmpty(Path.GetDirectoryName(path));
                    else if (File.Exists(path))
                        Debug.LogWarning($"{k_Marker} Left {path}: it was edited by hand. Delete it yourself if you don't want it.");
                }
            }
            CoordinationProjectSettings.HasSetUpAgentRules = false;
            CoordinationProjectSettings.HasSetUpPointers = false;
            CoordinationProjectSettings.HasSetUpSkills = false;
        }

        static void RemoveSection(string path, string body)
        {
            if (!StateFile.TryRead(path, out string text))
                return;
            var match = k_Block.Match(text);
            if (!match.Success)
                return;
            if (body != null && StateOf(match, body) == Outcome.EditedByHand)
            {
                Debug.LogWarning($"{k_Marker} Left the Agent Coordination section in {path}: it was edited by hand. Delete it yourself if you don't want it.");
                return;
            }
            string rest = (text.Substring(0, match.Index).TrimEnd() + "\n\n" + text.Substring(match.Index + match.Length).TrimStart()).Trim();
            WriteText(path, rest.Length == 0 ? string.Empty : rest + (text.Contains("\r\n") ? "\r\n" : "\n"));
        }

        static void DeleteIfEmpty(string folder)
        {
            try
            {
                while (!string.IsNullOrEmpty(folder) && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                    folder = Path.GetDirectoryName(folder);
                }
            }
            catch (IOException)
            {
            }
        }

        static void Report(Dictionary<string, Outcome> outcomes)
        {
            foreach (var entry in outcomes)
            {
                string path = entry.Key;
                switch (entry.Value)
                {
                    case Outcome.Added:
                        Debug.Log($"{k_Marker} Added the Agent Coordination instructions for agents to {path}.");
                        break;
                    case Outcome.Updated:
                        Debug.Log($"{k_Marker} Updated the Agent Coordination instructions in {path} to the package's current version.");
                        break;
                    case Outcome.EditedByHand:
                        // Once per Editor session for each file, not on every load.
                        string key = $"{k_WarnedKey}:{path}";
                        if (SessionState.GetBool(key, false))
                            break;
                        SessionState.SetBool(key, true);
                        Debug.LogWarning($"{k_Marker} The Agent Coordination instructions in {path} were edited by hand, so they weren't updated to the package's current version. " +
                                         "Put your own rules outside the package's section instead, or replace it with the package's text in Preferences > AI > Coordination > Agent Instructions.");
                        break;
                    case Outcome.HasOwnRules when !CoordinationProjectSettings.HasReportedOwnRules:
                        CoordinationProjectSettings.HasReportedOwnRules = true;
                        Debug.Log($"{k_Marker} {AgentsFile} has its own rules for the play-mode lock, so the package's weren't added. They're in the package's AgentRules.md to compare.");
                        break;
                }
            }
        }

        // Names only rules for these tools use, so a mention means the project already tells its agents about them, in
        // its own words; headings vary too much to go by.
        static bool HasOwnRules(string text) =>
            text.Contains("PlayModeLock") || text.Contains("SharedRefresh") || text.Contains("Temp/EditClaims")
            || text.Contains("unity-recovery.ps1");

        static string PointerBody() =>
            "The rules for agents sharing this project's Unity Editor are in AGENTS.md, imported here:\n\n@AGENTS.md";

        static string Section(string body, string newline)
        {
            string normalized = Normalize(body);
            return $"{BeginMarker} sha256={Hash(normalized)} -->\n{normalized}\n{EndMarker}\n".Replace("\n", newline);
        }

        static string Normalize(string text) => text.Replace("\r\n", "\n").Trim();

        static string Hash(string text)
        {
            using var sha = SHA256.Create();
            byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(Normalize(text)));
            return string.Concat(bytes.Take(8).Select(b => b.ToString("x2")));
        }

        static IEnumerable<string> SkillFolders() =>
            k_SkillFolders.Concat(k_OptionalSkillFolders.Where(f => Directory.Exists(Path.GetDirectoryName(f))));

        static string SkillPath(string folder) => $"{folder}/{SkillName}/SKILL.md";

        static bool WriteText(string path, string text) => StateFile.TryWrite(path, text);

        // A file of the package's, read from wherever the package is (embedded, cached or local), with the recovery
        // script's path in it put the way it is from the project folder.
        static bool TryReadPackageText(string relativePath, out string text)
        {
            text = null;
            string root = PackageRoot();
            if (root == null || !StateFile.TryRead(Path.Combine(root, relativePath), out string read))
                return false;
            text = read.Replace(k_RecoveryScriptToken, ProjectRelative(Path.Combine(root, "Recovery~", "unity-recovery.ps1")))
                .Replace(k_EditGuardScriptToken, ProjectRelative(Path.Combine(root, "Recovery~", EditGuard.ScriptName)));
            return true;
        }

        static string PackageRoot()
        {
            var package = PackageInfo.FindForAssembly(typeof(AgentRules).Assembly);
            return package?.resolvedPath ?? Path.GetFullPath(PlayModeLock.PackageFolder);
        }

        /// <summary>The recovery script's path from the project folder (or whole, when the package is outside it).</summary>
        public static string RecoveryScriptPath => ProjectRelative(Path.Combine(PackageRoot(), "Recovery~", "unity-recovery.ps1"));

        static string ProjectRelative(string path)
        {
            string full = Path.GetFullPath(path).Replace('\\', '/');
            string project = Path.GetFullPath(Directory.GetCurrentDirectory()).Replace('\\', '/').TrimEnd('/') + "/";
            return full.StartsWith(project, StringComparison.OrdinalIgnoreCase) ? full.Substring(project.Length) : full;
        }
    }
}
