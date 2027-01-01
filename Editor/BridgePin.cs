using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Pins each agent tool's Unity bridge to this project's main Editor. The Unity AI relay (<c>relay_win.exe --mcp</c>
    /// and its macOS and Linux builds) connects to whichever Editor it finds first: another project's, or a Multiplayer
    /// Play Mode clone of this one, which then answers every call (ProjectGuard refuses them, so nothing is done, but
    /// nothing gets through either). Started with <c>--project-path &lt;project&gt;</c> it connects only to the Editor that
    /// has this project open. A clone's project is its own folder under <c>Library/VP</c>, so it's passed over.
    /// <para>
    /// For each tool whose user settings start the relay, the package adds an entry of the same name for this project
    /// only, started the same way plus <c>--project-path</c>. That entry wins over the user-wide one in this project, and
    /// other projects keep theirs:
    /// </para>
    /// <list type="bullet">
    /// <item>Claude Code: this project's local servers in <c>~/.claude.json</c> (<c>projects.&lt;project&gt;.mcpServers</c>).</item>
    /// <item>Gemini CLI: <c>.gemini/settings.json</c> in the project, when it has a <c>.gemini</c> folder.</item>
    /// <item>Cursor: <c>.cursor/mcp.json</c> in the project, when it has a <c>.cursor</c> folder.</item>
    /// </list>
    /// Codex and Antigravity keep their Unity server in user settings only, so they're reported, to be pinned by hand.
    /// A running session picks a change up when its tool restarts the server. Turning it off (Preferences &gt; AI &gt;
    /// Coordination, a project setting) takes the package's entries out again. Never synced from a clone.
    /// </summary>
    public static partial class BridgePin
    {
        const string k_Marker = "[AgentCoordination]";
        const string k_ProjectPathArg = "--project-path";
        const string k_InstanceArg = "--instance-id";

        /// <summary>True while agents' bridges are pinned (a project setting, on by default). Setting it syncs at once.</summary>
        public static bool IsEnabled
        {
            get => CoordinationProjectSettings.EnableBridgePin;
            set
            {
                if (CoordinationProjectSettings.EnableBridgePin == value)
                    return;
                CoordinationProjectSettings.EnableBridgePin = value;
                Sync();
            }
        }

        /// <summary>Syncs on every load of the scripts, once the Editor ticks. Unity calls this.</summary>
        [OnCodeLoaded]
        public static void SyncOnLoad()
        {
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

        /// <summary>Pins (or, while off, unpins) each tool's bridge, and says what happened to each.</summary>
        public static IReadOnlyDictionary<string, string> Sync() =>
            CloneEditor.IsClone ? new Dictionary<string, string>() : Sync(ProjectGuard.ProjectPath, UserHome(), IsEnabled);

        /// <summary>One line per tool and its state, for the settings page.</summary>
        public static string Describe()
        {
            var lines = new List<string>();
            foreach (var pair in Sync(ProjectGuard.ProjectPath, UserHome(), IsEnabled, shouldWrite: false))
                lines.Add($"{pair.Key}: {pair.Value}");
            return lines.Count == 0 ? "No agent tool starts the Unity AI relay in its user settings." : string.Join("\n", lines);
        }

        internal static Dictionary<string, string> Sync(string project, string home, bool isOn, bool shouldWrite = true)
        {
            var outcomes = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(home))
                return outcomes;

            string claude = Path.Combine(home, ".claude.json");
            if (File.Exists(claude))
            {
                string outcome = SyncFile(claude, project, shouldWrite, root =>
                {
                    var servers = RelayServers(root["mcpServers"] as MiniJson.Object);
                    if (servers.Count == 0)
                        return null;
                    var projects = root["projects"] as MiniJson.Object;
                    string key = projects == null ? null : FindProjectKey(projects, project);
                    if (projects == null)
                    {
                        if (!isOn)
                            return false;
                        projects = new MiniJson.Object();
                        root["projects"] = projects;
                    }
                    if (key == null)
                    {
                        if (!isOn)
                            return false;
                        key = project;
                        projects[key] = new MiniJson.Object();
                    }
                    if (projects[key] is not MiniJson.Object entry)
                        return null;
                    return SetPins(entry, servers, project, isOn);
                }, backupOnce: true);
                if (outcome != null)
                    outcomes["Claude Code (~/.claude.json, this project's local servers)"] = outcome;
            }

            SyncProjectFile(outcomes, "Gemini CLI", Path.Combine(home, ".gemini", "settings.json"), project, ".gemini/settings.json", isOn, shouldWrite);
            SyncProjectFile(outcomes, "Cursor", Path.Combine(home, ".cursor", "mcp.json"), project, ".cursor/mcp.json", isOn, shouldWrite);

            ReportByHand(outcomes, "Codex", Path.Combine(home, ".codex", "config.toml"));
            ReportByHand(outcomes, "Antigravity", Path.Combine(home, ".gemini", "antigravity", "mcp_config.json"));
            return outcomes;
        }

        // A tool with a project settings file of its own: the user file says which servers start the relay, the
        // project file gets the pinned ones.
        static void SyncProjectFile(Dictionary<string, string> outcomes, string tool, string userFile, string project, string projectFile, bool isOn, bool shouldWrite)
        {
            if (!File.Exists(userFile) || !TryReadJson(userFile, out var user))
                return;
            var servers = RelayServers(user["mcpServers"] as MiniJson.Object);
            if (servers.Count == 0)
                return;
            string path = Path.Combine(project, projectFile);
            // Like the edit guard, only where the project has the tool's folder: no new folders in someone's repository.
            if (!Directory.Exists(Path.GetDirectoryName(path)))
            {
                outcomes[$"{tool} ({projectFile})"] = $"not pinned: the project has no {Path.GetDirectoryName(projectFile)} folder (make one to have it pinned there)";
                return;
            }
            if (!isOn && !File.Exists(path))
            {
                outcomes[$"{tool} ({projectFile})"] = "not pinned";
                return;
            }
            string outcome = SyncFile(path, project, shouldWrite, root => SetPins(root, servers, project, isOn), canCreate: isOn);
            if (outcome != null)
                outcomes[$"{tool} ({projectFile})"] = outcome;
        }

        static void ReportByHand(Dictionary<string, string> outcomes, string tool, string userFile)
        {
            if (!StateFile.TryRead(userFile, out string text) || !IsRelayText(text))
                return;
            outcomes[$"{tool} ({UserRelative(userFile)})"] = text.Contains(k_ProjectPathArg)
                ? "has --project-path in its user settings (pinned to whichever project it names)"
                : $"pin by hand: add \"{k_ProjectPathArg}\" and this project's folder to its Unity server's args";
        }

        /// <summary>
        /// Puts a pinned copy of each of <paramref name="servers"/> in <paramref name="owner"/>'s <c>mcpServers</c> (or,
        /// when off, takes out the pinned entries the package made). True when that changed anything.
        /// </summary>
        internal static bool SetPins(MiniJson.Object owner, List<KeyValuePair<string, MiniJson.Object>> servers, string project, bool isOn)
        {
            string before = MiniJson.Write(owner);
            var list = owner["mcpServers"] as MiniJson.Object;
            if (list == null)
            {
                if (!isOn)
                    return false;
                list = new MiniJson.Object();
                owner["mcpServers"] = list;
            }
            foreach (var (name, server) in servers)
            {
                if (isOn)
                {
                    // An entry of the same name that isn't the relay is someone's own: left as it is.
                    if (list[name] is MiniJson.Object existing && !IsRelay(existing))
                        continue;
                    list[name] = Pinned(server, project);
                }
                else if (list[name] is MiniJson.Object pinned && IsRelay(pinned) && PinnedProject(pinned) is { } pinnedTo
                         && string.Equals(Normalize(pinnedTo), Normalize(project), StringComparison.OrdinalIgnoreCase))
                    list.Remove(name);
            }
            if (!isOn && list.Count == 0)
                owner.Remove("mcpServers");
            return MiniJson.Write(owner) != before;
        }

        // The user's relay server, started the same way but for this project only.
        internal static MiniJson.Object Pinned(MiniJson.Object server, string project)
        {
            var copy = new MiniJson.Object();
            foreach (var (key, value) in server)
            {
                if (key != "args")
                    copy[key] = value;
            }
            var args = new List<object>();
            if (server["args"] is List<object> given)
            {
                for (int i = 0; i < given.Count; i++)
                {
                    if (given[i] is string a && (a == k_ProjectPathArg || a == k_InstanceArg))
                    {
                        i++;
                        continue;
                    }
                    args.Add(given[i]);
                }
            }
            if (!args.Contains("--mcp"))
                args.Insert(0, "--mcp");
            args.Add(k_ProjectPathArg);
            args.Add(project);
            copy["args"] = args;
            return copy;
        }

        /// <summary>The servers in <paramref name="list"/> that start the Unity AI relay as an MCP server, by name.</summary>
        internal static List<KeyValuePair<string, MiniJson.Object>> RelayServers(MiniJson.Object list)
        {
            var servers = new List<KeyValuePair<string, MiniJson.Object>>();
            if (list == null)
                return servers;
            foreach (var (name, value) in list)
            {
                if (value is MiniJson.Object server && IsRelay(server))
                    servers.Add(new KeyValuePair<string, MiniJson.Object>(name, server));
            }
            return servers;
        }

        // The relay binary the Unity AI package installs in ~/.unity/relay: relay_win, relay_linux, relay_mac_arm64...
        internal static bool IsRelay(MiniJson.Object server)
        {
            if (server["command"] is not string command)
                return false;
            string file = Path.GetFileNameWithoutExtension(command.Replace('\\', '/').Split('/')[^1]);
            return file.StartsWith("relay_", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsRelayText(string text) =>
            text.Contains("relay_win") || text.Contains("relay_mac") || text.Contains("relay_linux");

        internal static string PinnedProject(MiniJson.Object server)
        {
            if (server["args"] is not List<object> args)
                return null;
            for (int i = 0; i + 1 < args.Count; i++)
            {
                if (args[i] is string a && a == k_ProjectPathArg)
                    return args[i + 1] as string;
            }
            return null;
        }

        // Claude Code keys projects by their folder, with forward slashes on Windows.
        static string FindProjectKey(MiniJson.Object projects, string project)
        {
            foreach (var (key, _) in projects)
            {
                if (string.Equals(Normalize(key), Normalize(project), StringComparison.OrdinalIgnoreCase))
                    return key;
            }
            return null;
        }

        // Reads a JSON settings file, lets edit change it (null: nothing to do here; leave it out of the report), and
        // writes it back when it did.
        static string SyncFile(string path, string project, bool shouldWrite, Func<MiniJson.Object, bool?> edit, bool canCreate = false, bool backupOnce = false)
        {
            MiniJson.Object root;
            if (File.Exists(path))
            {
                if (!TryReadJson(path, out root))
                    return "isn't plain JSON, or couldn't be read; left as it is (pin it by hand: see the package's Manual)";
            }
            else
            {
                if (!canCreate)
                    return null;
                root = new MiniJson.Object();
            }
            bool? hasChanged = edit(root);
            if (hasChanged == null)
                return null;
            bool isPinned = IsPinnedIn(root, path, project);
            if (hasChanged == false)
                return isPinned ? "pinned" : "not pinned";
            if (!shouldWrite)
                return isPinned ? "pinned (taken out on the next load)" : "not pinned (pinned on the next load)";
            if (backupOnce)
            {
                string backup = path + ".agent-coordination.bak";
                if (!File.Exists(backup))
                    File.Copy(path, backup);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!StateFile.TryWrite(path, MiniJson.Write(root)))
                return "couldn't be written";
            Debug.Log($"{k_Marker} Unity bridge {(isPinned ? "pinned to this project in" : "unpinned in")} {UserRelative(path)}. Sessions pick it up when their tool restarts its Unity server.");
            return isPinned ? "pinned (sessions pick it up when they restart their Unity server)" : "unpinned";
        }

        // Whether this project's entry in the file now holds a pinned relay.
        static bool IsPinnedIn(MiniJson.Object root, string path, string project)
        {
            var owner = root;
            if (Path.GetFileName(path) == ".claude.json")
            {
                owner = null;
                if (root["projects"] is MiniJson.Object projects && FindProjectKey(projects, project) is { } key)
                    owner = projects[key] as MiniJson.Object;
            }
            if (owner?["mcpServers"] is not MiniJson.Object list)
                return false;
            foreach (var (_, value) in list)
            {
                if (value is MiniJson.Object server && IsRelay(server) && PinnedProject(server) is { } pinned && string.Equals(Normalize(pinned), Normalize(project), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        static bool TryReadJson(string path, out MiniJson.Object root)
        {
            root = null;
            if (!StateFile.TryRead(path, out string text))
                return false;
            try
            {
                root = string.IsNullOrWhiteSpace(text) ? new MiniJson.Object() : MiniJson.Parse(text) as MiniJson.Object;
            }
            catch (FormatException)
            {
                root = null;
            }
            return root != null;
        }

        static string UserHome() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        static string UserRelative(string path)
        {
            string home = UserHome()?.Replace('\\', '/');
            string p = path.Replace('\\', '/');
            return !string.IsNullOrEmpty(home) && p.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase) ? "~" + p.Substring(home.Length) : p;
        }

        static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
    }
}
