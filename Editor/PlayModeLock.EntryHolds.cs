using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // What has to be settled before play mode (or a test run) can start without something stopping it.
    // - Unity refreshes the asset database every time play mode starts, Auto Refresh or not (DisallowAutoRefresh doesn't
    //   stop it either), and would compile scripts changed on disk right then: another session's half-written change breaks
    //   the compile for everyone, and the script reload after a good one cuts off the run that was starting. So a refresh
    //   goes first, asked for on the run's behalf when nobody has (TryAskForScripts), once nobody is still editing.
    // - Play mode can't start while scripts don't compile, so a turn waits for the fix rather than being lost.
    // - Unsaved scenes stop the whole Editor on Unity's save dialog.
    // A called turn is held open while any of these holds (see Watch), and the queued run or test run starts by itself
    // once they're settled. A person pressing Play isn't held back.
    public static partial class PlayModeLock
    {
        /// <summary>
        /// A notice's first line when a script reload dropped the session's queued <see cref="TryRun"/> before it started
        /// (its code is gone). Its place in line is kept: call <see cref="TryRun"/> again.
        /// </summary>
        public const string RequeueNotice = "requeue";

        const double k_PendingCheckSeconds = 2;
        const string k_QueuedRunOwnersKey = "AgentCoordination.PlayModeLock.QueuedRunOwners";
        const string k_PendingOwnersKey = "AgentCoordination.PlayModeLock.PendingOwners";
        const string k_HoldReasonKey = "AgentCoordination.PlayModeLock.HoldReason";
        const int k_PendingNamesShown = 3;

        static double s_NextPendingCheck;
        static bool s_HasPendingScripts;
        static string s_PendingScripts;
        static List<string> s_PendingScriptPaths = new List<string>();

        /// <summary>
        /// True when play mode, or a test run, can't start cleanly yet, saying why in <paramref name="why"/>: a scene has
        /// unsaved changes, scripts don't compile, Unity is compiling or importing, or scripts changed on disk and haven't
        /// been imported. The lock isn't given out until it's settled; a called turn waits, and a queued run starts by
        /// itself afterwards. Name <paramref name="owner"/> to count a refresh of its own still in line.
        /// </summary>
        public static bool IsEntryHeldBack(out string why, string owner = null) => IsEntryHeldBack(Load(), owner, out why, maySave: false);

        // Asked as somebody's turn comes (maySave), unsaved scenes are saved for it when the setting allows.
        static bool IsEntryHeldBack(State state, string owner, out string why, bool maySave = true)
        {
            if (HasUnsavedScenes(out string unsaved) && !(maySave && TrySaveScenesFor(owner, ref unsaved)))
                why = $"{unsaved} {k_UnsavedAdvice}";
            else if (EditorApplication.isCompiling || EditorApplication.isUpdating || SharedRefresh.IsRefreshing)
                why = "scripts are being imported or compiled; play mode starts once that's done";
            else if (NeedsImportFirst(state, owner, out string pending))
                why = pending == null
                    ? "its own refresh, still in line, goes first"
                    : $"scripts changed on disk haven't been imported ({pending}), so a refresh goes first, once nobody is still editing";
            else if (CompileStatus.HasFailed)
                why = $"scripts don't compile (see {CompileStatus.ReportPath}); play mode waits for the fix and then starts by itself";
            else
                why = null;
            return why != null;
        }

        // Saves the open scenes with unsaved changes so a turn can start (Save open scenes for a run, Preferences > AI >
        // Coordination), whoever made the changes. Only in edit mode with nothing importing; an untitled scene, which would
        // need a file name, is left and still holds the turn back. True when nothing is left unsaved.
        static bool TrySaveScenesFor(string owner, ref string unsaved)
        {
            if (!CoordinationSettings.SaveScenesForRuns || EditorApplication.isPlayingOrWillChangePlaymode
                || EditorApplication.isCompiling || EditorApplication.isUpdating)
                return false;
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !scene.isDirty || string.IsNullOrEmpty(scene.path))
                    continue;
                if (UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene))
                {
                    string who = string.IsNullOrEmpty(owner) ? "the next in line" : $"'{owner}'";
                    Debug.Log($"{k_Marker} Saved {scene.path} so {who} can start (Save open scenes for a run is on).");
                    EventLog.Write("scene.saved-for-run", owner ?? string.Empty, scene.path);
                }
            }
            return !HasUnsavedScenes(out unsaved);
        }

        // Whether an owner's run has to wait for a refresh: its own is in line, or any script changed on disk.
        static bool NeedsImportFirst(State state, string owner, out string scripts) =>
            HasPendingScriptChanges(out scripts) || (owner != null && HasRefreshWaiting(state, owner));

        /// <summary>
        /// True when a script (<c>.cs</c>, <c>.asmdef</c>, <c>.asmref</c>) in Assets or an embedded package changed on disk
        /// after the last import, listing a few in <paramref name="scripts"/> with who claimed them. Checked at most every
        /// couple of seconds.
        /// </summary>
        public static bool HasPendingScriptChanges(out string scripts)
        {
            double now = EditorApplication.timeSinceStartup;
            if (now >= s_NextPendingCheck)
            {
                s_NextPendingCheck = now + k_PendingCheckSeconds;
                var changed = ChangedScripts(ImportClock.LastImportUtc, ".");
                s_PendingScriptPaths = changed;
                s_HasPendingScripts = changed.Count > 0;
                s_PendingScripts = Describe(changed);
                if (changed.Count > 0)
                    SessionState.SetString(k_PendingOwnersKey, string.Join("\n", changed.Select(CompileStatus.ClaimantOf).Where(o => o != null).Distinct()));
            }
            scripts = s_HasPendingScripts ? s_PendingScripts : null;
            return s_HasPendingScripts;
        }

        /// <summary>
        /// The sessions still editing that a refresh waits for: those whose fresh claims cover a script changed on disk, not
        /// imported yet and written recently (see <see cref="EditClaims.EditingOwnersOf(IReadOnlyCollection{string})"/>). One
        /// that hasn't changed any of its scripts, or stopped writing them a claim lifetime ago, doesn't hold the line back.
        /// </summary>
        internal static List<string> EditorsOfPendingScripts()
        {
            HasPendingScriptChanges(out _);
            return EditClaims.EditingOwnersOf(s_PendingScriptPaths);
        }

        // Whose scripts were last found changed on disk: the ones a compile is for, once it starts. Kept across the script
        // reload it ends in, until it's over (ForgetPendingOwners). Empty when nobody claims them.
        static string[] PendingOwners =>
            SessionState.GetString(k_PendingOwnersKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The compile is over: the next one is for other scripts.</summary>
        internal static void ForgetPendingOwners() => SessionState.EraseString(k_PendingOwnersKey);

        /// <summary>Looks at the scripts on disk again at the next check, rather than trusting the last look.</summary>
        public static void CheckScriptsSoon() => s_NextPendingCheck = 0;

        /// <summary>True for a file Unity compiles or that decides how it compiles: <c>.cs</c>, <c>.asmdef</c>, <c>.asmref</c>.</summary>
        public static bool IsScriptPath(string path) =>
            path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase);

        // Scripts written after the given time, relative to the project, in Assets and the embedded packages. Folders
        // Unity ignores (ending in '~', starting with '.') are skipped.
        internal static List<string> ChangedScripts(DateTime sinceUtc, string project)
        {
            var changed = new List<string>();
            var folders = new Stack<DirectoryInfo>();
            string assets = Path.Combine(project, "Assets");
            if (Directory.Exists(assets))
                folders.Push(new DirectoryInfo(assets));
            string packages = Path.Combine(project, "Packages");
            if (Directory.Exists(packages))
            {
                foreach (var package in new DirectoryInfo(packages).EnumerateDirectories())
                    if (File.Exists(Path.Combine(package.FullName, "package.json")))
                        folders.Push(package);
            }
            string root = Path.GetFullPath(project).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            while (folders.Count > 0)
            {
                var folder = folders.Pop();
                IEnumerable<FileSystemInfo> entries;
                try
                {
                    entries = folder.EnumerateFileSystemInfos();
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (var entry in entries)
                {
                    if (entry is DirectoryInfo directory)
                    {
                        if (!directory.Name.EndsWith("~") && !directory.Name.StartsWith("."))
                            folders.Push(directory);
                    }
                    else if (IsScriptPath(entry.Name) && entry.LastWriteTimeUtc > sinceUtc)
                    {
                        string path = entry.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                            ? entry.FullName.Substring(root.Length)
                            : entry.FullName;
                        changed.Add(path.Replace('\\', '/'));
                    }
                }
            }
            return changed;
        }

        static string Describe(List<string> changed)
        {
            if (changed.Count == 0)
                return null;
            var names = new List<string>();
            for (int i = 0; i < changed.Count && i < k_PendingNamesShown; i++)
            {
                string owner = CompileStatus.ClaimantOf(changed[i]);
                names.Add(owner == null ? Path.GetFileName(changed[i]) : $"{Path.GetFileName(changed[i])}, {owner}'s");
            }
            string more = changed.Count > k_PendingNamesShown ? $" and {changed.Count - k_PendingNamesShown} more" : string.Empty;
            return string.Join("; ", names) + more;
        }

        // Called but held back: says why, once. Nothing when it can start.
        static void NoteHold(State state, string why)
        {
            why ??= string.Empty;
            if (SessionState.GetString(k_HoldReasonKey, string.Empty) == why)
                return;
            SessionState.SetString(k_HoldReasonKey, why);
            if (why.Length > 0)
                Debug.Log($"{k_Marker} '{state.Holder.Owner}' waits to start: {why}.");
        }

        [Serializable]
        sealed class QueuedRunList
        {
            public List<Waiter> Items = new();
        }

        // Queued runs are code (a delegate), which a script reload wipes. Which they were is kept in SessionState, so the
        // sessions whose runs a reload dropped can be told to call TryRun again; their places in line are kept.
        static void NoteQueuedRuns() => SessionState.SetString(k_QueuedRunOwnersKey,
            JsonUtility.ToJson(new QueuedRunList { Items = s_QueuedRuns.Values.Select(r => r.Turn).ToList() }));

        static void TellDroppedRuns()
        {
            string json = SessionState.GetString(k_QueuedRunOwnersKey, string.Empty);
            if (!json.StartsWith("{"))
                return;
            var state = Load();
            var dropped = JsonUtility.FromJson<QueuedRunList>(json).Items.FindAll(w =>
                !s_QueuedRuns.ContainsKey((w.Owner, w.Purpose))
                && (WaitingLine.Find(state.Queue, w.Owner, w.Purpose) != null || (state.IsHeld && state.Holder.Place.Is(w.Owner, w.Purpose))));
            foreach (var runs in dropped.GroupBy(w => w.Owner))
            {
                string which = string.Join(", ", runs.Select(w => $"'{w.Purpose}'"));
                WriteNotice(runs.Key, RequeueNotice,
                    $"A script reload dropped what you had queued before it started ({which}): the code is gone. Each keeps its place in line: call TryRun again now with the same purpose, and it starts by itself on its turn.");
            }
            NoteQueuedRuns();
        }
    }
}
