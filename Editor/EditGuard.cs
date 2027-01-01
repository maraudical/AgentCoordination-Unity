using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Makes edit claims binding for every agent, not just a request: registers Recovery~/edit-guard.ps1 as the pre-edit
    /// hook of each agent tool the project uses, and as the git pre-commit check. An agent that tries to change a file
    /// another session's fresh claim covers is refused and told whose it is.
    /// <list type="bullet">
    /// <item><c>.claude/settings.local.json</c> (this machine's own; also read by GitHub Copilot, Devin / Windsurf and
    /// Cursor): <c>PreToolUse</c> on Edit, Write, NotebookEdit and the shell tools.</item>
    /// <item><c>.gemini/settings.json</c> (Gemini CLI): <c>BeforeTool</c> on write_file, replace and the shell.</item>
    /// <item><c>.codex/hooks.json</c> (Codex): <c>PreToolUse</c> on apply_patch and the shell.</item>
    /// <item><c>.kiro/hooks/agent-coordination-guard.json</c> (Kiro).</item>
    /// <item><c>.agents/hooks.json</c> (Antigravity).</item>
    /// <item>The repository's <c>pre-commit</c> hook, when it has none of its own: refuses committing files someone else
    /// claims, for agents with no hooks (Cline's extensions, say) and people alike.</item>
    /// </list>
    /// Each tool's file is touched only when the project has that tool's folder, and only the package's own entry in it
    /// (the one that runs edit-guard.ps1), so the rest stays as it is. It's brought up to date on every load, and taken
    /// out when the guard is turned off (Preferences &gt; AI &gt; Coordination, a project setting).
    /// </summary>
    public static partial class EditGuard
    {
        /// <summary>What's in every command the package registers: how its entries are told from anyone else's.</summary>
        public const string ScriptName = "edit-guard.ps1";
        const string k_GitMarker = "# agent-coordination:edit-guard";
        const string k_HookName = "agent-coordination-guard";
        const string k_Marker = "[AgentCoordination]";

        /// <summary>
        /// True while the guard is registered (a project setting, on by default). Setting it registers or removes it
        /// everywhere at once.
        /// </summary>
        public static bool IsEnabled
        {
            get => CoordinationProjectSettings.EnableEditGuard;
            set
            {
                if (CoordinationProjectSettings.EnableEditGuard == value)
                    return;
                CoordinationProjectSettings.EnableEditGuard = value;
                Sync();
            }
        }

        /// <summary>Syncs on every load of the scripts, once the Editor ticks. Unity calls this.</summary>
        [OnCodeLoaded]
        public static void SyncOnLoad()
        {
            // A clone's folder sits inside the main project, so it would find the main repository's git hooks.
            if (AssetDatabase.IsAssetImportWorkerProcess() || Application.isBatchMode || CloneEditor.IsClone)
                return;
            EditorApplication.CallbackFunction once = null;
            once = () =>
            {
                EditorApplication.update -= once;
                Sync();
            };
            EditorApplication.update += once;
        }

        /// <summary>Registers (or, while off, removes) the guard in each place, and says what happened to each, by file.</summary>
        public static IReadOnlyDictionary<string, string> Sync() => Sync(Directory.GetCurrentDirectory(), IsEnabled, ScriptFullPath());

        /// <summary>One line per place and its state, for the settings page.</summary>
        public static string Describe()
        {
            var lines = new List<string>();
            foreach (var pair in Sync(Directory.GetCurrentDirectory(), IsEnabled, ScriptFullPath(), shouldWrite: false))
                lines.Add($"{pair.Key}: {pair.Value}");
            return lines.Count == 0 ? "No agent tool folders (.claude, .gemini, .codex, .kiro, .agents) and no git repository found." : string.Join("\n", lines);
        }

        internal static Dictionary<string, string> Sync(string project, bool isEnabled, string script, bool shouldWrite = true)
        {
            var outcomes = new Dictionary<string, string>();
            string relative = Relative(project, script);
            bool canRun = CanRunPowerShell();
            bool isOn = isEnabled && canRun && script != null;

            if (Directory.Exists(Path.Combine(project, ".claude")))
            {
                // This machine's own file, with the script's full path: a hook that can't find its script fails every
                // tool call in Copilot, and the path differs between machines (and package versions).
                outcomes[".claude/settings.local.json"] = SyncJson(project, ".claude/settings.local.json", isOn, shouldWrite, root =>
                    SetHookGroup(root, new[] { "hooks", "PreToolUse" }, isOn,
                        Group("Edit|Write|MultiEdit|NotebookEdit|Bash|PowerShell", Command(script), timeout: 10)));
            }
            if (Directory.Exists(Path.Combine(project, ".gemini")))
            {
                outcomes[".gemini/settings.json"] = SyncJson(project, ".gemini/settings.json", isOn, shouldWrite, root =>
                    SetHookGroup(root, new[] { "hooks", "BeforeTool" }, isOn,
                        Group("write_file|replace|run_shell_command", Command(relative, agent: "Gemini"), timeout: 10000)));
            }
            if (Directory.Exists(Path.Combine(project, ".codex")))
            {
                outcomes[".codex/hooks.json"] = SyncJson(project, ".codex/hooks.json", isOn, shouldWrite, root =>
                    SetHookGroup(root, new[] { "hooks", "PreToolUse" }, isOn,
                        Group("apply_patch|Edit|Write|Bash|shell|exec_command", Command(relative, agent: "Codex"), timeout: 10)));
            }
            if (Directory.Exists(Path.Combine(project, ".agents")))
            {
                outcomes[".agents/hooks.json"] = SyncJson(project, ".agents/hooks.json", isOn, shouldWrite, root =>
                {
                    string before = MiniJson.Write(root);
                    root.Remove(k_HookName);
                    if (isOn)
                    {
                        var events = new MiniJson.Object();
                        events["PreToolUse"] = new List<object> { Group("write_file|edit_file|replace_file_content|multi_replace_file_content|run_command", Command(relative, agent: "Antigravity"), timeout: 10) };
                        root[k_HookName] = events;
                    }
                    return MiniJson.Write(root) != before;
                });
            }
            if (Directory.Exists(Path.Combine(project, ".kiro")))
                outcomes[$".kiro/hooks/{k_HookName}.json"] = SyncKiro(project, isOn, shouldWrite, relative);

            string gitHooks = GitHooksFolder(project, out string gitTop);
            if (gitHooks != null)
                outcomes[Relative(project, Path.Combine(gitHooks, "pre-commit")) ?? "pre-commit"] = SyncPreCommit(project, gitHooks, gitTop, isOn, shouldWrite, script);

            if (isEnabled && !canRun)
            {
                foreach (string key in new List<string>(outcomes.Keys))
                    outcomes[key] = "not registered: needs PowerShell (pwsh) on this machine";
            }
            return outcomes;
        }

        // The command a hook runs: PowerShell with the guard script, in hook mode (precommit for git). A tool with a hook
        // file of its own names its AI (-Agent), so the guard can record it; .claude/settings.local.json is shared by
        // several AIs, so there the guard tells them apart by the call.
        internal static string Command(string scriptPath, string mode = "hook", string agent = null)
        {
            string path = scriptPath.Replace('\\', '/');
            string named = agent == null ? "" : $" -Agent {agent}";
            return Application.platform == RuntimePlatform.WindowsEditor
                ? $"powershell -NoProfile -ExecutionPolicy Bypass -File \"{path}\" {mode}{named}"
                : $"pwsh -NoProfile -File \"{path}\" {mode}{named}";
        }

        static MiniJson.Object Group(string matcher, string command, int timeout)
        {
            var hook = new MiniJson.Object();
            hook["type"] = "command";
            hook["command"] = command;
            hook["timeout"] = timeout;
            var group = new MiniJson.Object();
            group["matcher"] = matcher;
            group["hooks"] = new List<object> { hook };
            return group;
        }

        /// <summary>
        /// Takes the package's entries out of the hook list at <paramref name="path"/> (keeping everyone else's), then adds
        /// <paramref name="group"/> when <paramref name="isOn"/>. True when that changed anything.
        /// </summary>
        internal static bool SetHookGroup(MiniJson.Object root, string[] path, bool isOn, MiniJson.Object group)
        {
            string before = MiniJson.Write(root);
            var parents = new List<MiniJson.Object> { root };
            var node = root;
            for (int i = 0; i < path.Length - 1; i++)
            {
                if (node[path[i]] is not MiniJson.Object child)
                {
                    if (!isOn)
                        return false;
                    child = new MiniJson.Object();
                    node[path[i]] = child;
                }
                node = child;
                parents.Add(node);
            }
            string last = path[^1];
            if (node[last] is not List<object> groups)
            {
                if (!isOn)
                    return false;
                groups = new List<object>();
                node[last] = groups;
            }

            // Where the package's entry was, so it keeps its place among others' entries.
            int place = -1;
            for (int g = groups.Count - 1; g >= 0; g--)
            {
                if (groups[g] is not MiniJson.Object existing || existing["hooks"] is not List<object> hooks)
                    continue;
                if (hooks.RemoveAll(h => h is MiniJson.Object o && o["command"] is string c && c.Contains(ScriptName)) > 0)
                    place = g;
                if (hooks.Count == 0)
                    groups.RemoveAt(g);
            }
            if (isOn)
                groups.Insert(place < 0 ? groups.Count : Math.Min(place, groups.Count), group);
            else
            {
                // What the package made and left empty goes too.
                if (groups.Count == 0)
                    node.Remove(last);
                for (int i = parents.Count - 1; i > 0; i--)
                {
                    if (parents[i].Count == 0)
                        parents[i - 1].Remove(path[i - 1]);
                }
            }
            return MiniJson.Write(root) != before;
        }

        // Reads a tool's JSON settings, lets edit change them, and writes them back when it did.
        static string SyncJson(string project, string file, bool isOn, bool shouldWrite, Func<MiniJson.Object, bool> edit)
        {
            string path = Path.Combine(project, file);
            MiniJson.Object root;
            if (File.Exists(path))
            {
                if (!StateFile.TryRead(path, out string text))
                    return "couldn't be read; left as it is";
                try
                {
                    root = string.IsNullOrWhiteSpace(text) ? new MiniJson.Object() : MiniJson.Parse(text) as MiniJson.Object;
                }
                catch (FormatException)
                {
                    root = null;
                }
                if (root == null)
                    return "isn't plain JSON; left as it is (add the guard by hand: see the package's Manual)";
            }
            else
            {
                if (!isOn)
                    return "not registered";
                root = new MiniJson.Object();
            }

            bool hasChanged = edit(root);
            if (!hasChanged)
                return isOn ? "guarding" : "not registered";
            if (!shouldWrite)
                return isOn ? "out of date (updates on the next load)" : "registered (taken out on the next load)";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!StateFile.TryWrite(path, MiniJson.Write(root)))
                return "couldn't be written";
            Debug.Log($"{k_Marker} Edit guard {(isOn ? "registered in" : "taken out of")} {file}.");
            return isOn ? "registered" : "taken out";
        }

        static string SyncKiro(string project, bool isOn, bool shouldWrite, string relative)
        {
            string file = $".kiro/hooks/{k_HookName}.json";
            string path = Path.Combine(project, file);
            if (!isOn)
            {
                if (!File.Exists(path))
                    return "not registered";
                if (shouldWrite)
                    File.Delete(path);
                return shouldWrite ? "taken out" : "registered (taken out on the next load)";
            }
            var action = new MiniJson.Object();
            action["type"] = "command";
            action["command"] = Command(relative, agent: "Kiro");
            var hook = new MiniJson.Object();
            hook["name"] = k_HookName;
            hook["trigger"] = "PreToolUse";
            hook["matcher"] = "write";
            hook["action"] = action;
            var root = new MiniJson.Object();
            root["version"] = "v1";
            root["hooks"] = new List<object> { hook };
            string text = MiniJson.Write(root);
            if (StateFile.TryRead(path, out string existing) && existing == text)
                return "guarding";
            if (!shouldWrite)
                return "out of date (updates on the next load)";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return StateFile.TryWrite(path, text) ? "registered" : "couldn't be written";
        }

        static string SyncPreCommit(string project, string hooksFolder, string gitTop, bool isOn, bool shouldWrite, string script)
        {
            string path = Path.Combine(hooksFolder, "pre-commit");
            bool exists = File.Exists(path);
            string existing = exists && StateFile.TryRead(path, out string read) ? read : null;
            if (exists && (existing == null || !existing.Contains(k_GitMarker)))
                return isOn ? $"the repository has a pre-commit hook of its own; add `{Command(Relative(gitTop, script) ?? script, "precommit")}` to it to guard commits" : "not registered";
            if (!isOn)
            {
                if (!exists)
                    return "not registered";
                if (shouldWrite)
                    File.Delete(path);
                return shouldWrite ? "taken out" : "registered (taken out on the next load)";
            }

            string fromTop = (Relative(gitTop, script) ?? script).Replace('\\', '/');
            string shell = Application.platform == RuntimePlatform.WindowsEditor ? "powershell" : "pwsh";
            string text = "#!/bin/sh\n" +
                          k_GitMarker + "\n" +
                          "# Written by the Agent Coordination package: refuses a commit of files another agent session has\n" +
                          "# claimed (Temp/EditClaims). Turned off in Preferences > AI > Coordination, which deletes this file.\n" +
                          $"command -v {shell} >/dev/null 2>&1 || exit 0\n" +
                          $"[ -f \"{fromTop}\" ] || exit 0\n" +
                          $"exec {Command(fromTop, "precommit")}\n";
            if (existing == text)
                return "guarding";
            if (!shouldWrite)
                return "out of date (updates on the next load)";
            if (!StateFile.TryWrite(path, text))
                return "couldn't be written";
            MakeExecutable(path);
            Debug.Log($"{k_Marker} Edit guard registered as the git pre-commit hook.");
            return "registered";
        }

        // The repository's hooks folder (honouring a worktree's .git file), and its top folder; null outside git.
        static string GitHooksFolder(string project, out string top)
        {
            top = null;
            string folder = Path.GetFullPath(project);
            while (folder != null)
            {
                string git = Path.Combine(folder, ".git");
                if (Directory.Exists(git))
                {
                    top = folder;
                    return Path.Combine(git, "hooks");
                }
                if (File.Exists(git) && StateFile.TryRead(git, out string pointer) && pointer.StartsWith("gitdir:", StringComparison.Ordinal))
                {
                    top = folder;
                    string gitDir = pointer.Substring("gitdir:".Length).Trim();
                    if (!Path.IsPathRooted(gitDir))
                        gitDir = Path.GetFullPath(Path.Combine(folder, gitDir));
                    // A worktree shares the main repository's hooks.
                    string common = Path.Combine(gitDir, "commondir");
                    if (File.Exists(common) && StateFile.TryRead(common, out string commonDir))
                        gitDir = Path.GetFullPath(Path.Combine(gitDir, commonDir.Trim()));
                    return Path.Combine(gitDir, "hooks");
                }
                folder = Path.GetDirectoryName(folder);
            }
            return null;
        }

        static void MakeExecutable(string path)
        {
            if (Application.platform == RuntimePlatform.WindowsEditor)
                return;
            try
            {
                using var chmod = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("chmod", $"+x \"{path}\"") { UseShellExecute = false, CreateNoWindow = true });
                chmod?.WaitForExit(2000);
            }
            catch (Exception)
            {
            }
        }

        static bool CanRunPowerShell()
        {
            if (Application.platform == RuntimePlatform.WindowsEditor)
                return true;
            string pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string folder in pathVariable.Split(Path.PathSeparator))
            {
                if (!string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "pwsh")))
                    return true;
            }
            return File.Exists("/usr/local/bin/pwsh") || File.Exists("/opt/homebrew/bin/pwsh");
        }

        /// <summary>The guard script's full path, wherever the package is; null when it can't be found.</summary>
        public static string ScriptFullPath()
        {
            string recovery = AgentRules.RecoveryScriptPath;
            if (string.IsNullOrEmpty(recovery))
                return null;
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(recovery) ?? string.Empty, ScriptName));
            return File.Exists(path) ? path.Replace('\\', '/') : null;
        }

        // A path from folder, with forward slashes; the full path when it isn't under folder.
        static string Relative(string folder, string path)
        {
            if (path == null)
                return null;
            string full = Path.GetFullPath(path).Replace('\\', '/');
            string root = Path.GetFullPath(folder).Replace('\\', '/').TrimEnd('/') + "/";
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length) : full;
        }
    }
}
