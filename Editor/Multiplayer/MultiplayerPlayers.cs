using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Unity.Multiplayer.PlayMode.Editor;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace AgentCoordination.Multiplayer
{
    /// <summary>
    /// Multiplayer Play Mode's players, for agents: list them, launch a clone, close it without leaving Unity's "Player
    /// unexpectedly stopped" dialog behind, and play or stop one clone on its own while the main Editor stays as it is.
    /// <para>
    /// Multiplayer testing works as Multiplayer Play Mode makes it: clones that are on enter and leave play mode with the
    /// main Editor, so a <c>PlayModeLock.TryRun</c> (or a person's Play) runs the main Editor and every active clone
    /// together, under the main Editor's lock as before. Launch the clones first, wait until they're
    /// <c>Launched</c>, then run.
    /// </para>
    /// <para>
    /// Closing: a clone that stops while it's still on (quit from inside, its process ended, a crash) makes the main
    /// Editor ask "unexpectedly stopped, restart?" in a dialog that stops every session until a person answers. So
    /// <see cref="TryClose"/> switches it off first, the way the Multiplayer Play Mode window does, and only ends its
    /// process if it hasn't gone after <see cref="CloseGraceSeconds"/>, by which time it's off and no dialog comes.
    /// Never quit a clone any other way.
    /// </para>
    /// <para>
    /// This assembly is named <c>Unity.Multiplayer.PlayMode.Editor</c>, an assembly Multiplayer Play Mode lets see its
    /// internals (its code lives in the Editor's <c>UnityEditor.MultiplayerModule</c> since 2.0, with no public API to
    /// drive players). It's compiled only with <c>com.unity.multiplayer.playmode</c> 2.x or 3.x installed, which is an
    /// optional dependency of this package: without it, or with another major version, the rest of the package works as
    /// before and this part is left out.
    /// </para>
    /// </summary>
    public static class MultiplayerPlayers
    {
        /// <summary>How long a clone gets to close by itself, once switched off, before its process is ended.</summary>
        public const float CloseGraceSeconds = 30f;

        const string k_Marker = "[AgentCoordination]";
        const string k_OwnersFile = "Temp/AgentCoordination.MultiplayerOwners.txt";
        const string k_ApprovalsFile = "Library/AI.MCP/connections-v2.asset";

        /// <summary>Every player, the main Editor first.</summary>
        public static IReadOnlyList<MultiplayerPlayer> List()
        {
            var owners = ReadOwners();
            var list = new List<MultiplayerPlayer>();
            var players = MultiplayerPlaymode.Players;
            if (players == null)
                return list;
            for (int i = 0; i < players.Length; i++)
            {
                var player = players[i];
                if (player == null)
                    continue;
                int number = i + 1;
                string folder = FolderOf(player);
                owners.TryGetValue(number, out string owner);
                list.Add(new MultiplayerPlayer(number, player.Name, player.Type == PlayerType.Clone, player.IsActive,
                    player.PlayerState.ToString(), folder, RunningProcessId(folder), owner));
            }
            return list;
        }

        /// <summary>
        /// Launches clone <paramref name="number"/> (2 to 4) as a Multiplayer Play Mode player, for
        /// <paramref name="owner"/> (your session's owner name). It starts in edit mode and follows the main Editor's play
        /// mode from then on. False with the reason in <paramref name="blocker"/> when it can't.
        /// </summary>
        public static bool TryLaunch(string owner, int number, out string blocker)
        {
            if (!TryGetClone(number, out var player, out blocker) || !CanChange(owner, number, out blocker))
                return false;
            if (player.IsActive)
            {
                blocker = $"player {number} is on already ({player.PlayerState})";
                return false;
            }
            if (!CanStartBesideOthers(owner, out blocker))
                return false;
            CopyApprovals(FolderOf(player));
            try
            {
                if (!player.Activate(out var error, new List<string>()))
                {
                    blocker = $"Multiplayer Play Mode didn't launch it: {error}";
                    return false;
                }
            }
            catch (IOException e)
            {
                // Seen when something briefly holds Library/VP/SystemData.json open: the player is launched all the same.
                if (!player.IsActive)
                {
                    blocker = $"Multiplayer Play Mode couldn't launch it: {e.Message}";
                    return false;
                }
            }
            SetOwner(number, owner);
            Debug.Log($"{k_Marker} '{owner}' launched Multiplayer Play Mode player {number} ('{player.Name}').");
            EventLog.Write("mppm.launched", owner, $"player {number}");
            blocker = null;
            return true;
        }

        /// <summary>
        /// Closes clone <paramref name="number"/>: switches it off (no "unexpectedly stopped" dialog comes), and ends its
        /// process if it's still there after <see cref="CloseGraceSeconds"/>. Refused for a clone another session launched.
        /// </summary>
        public static bool TryClose(string owner, int number, out string blocker)
        {
            if (!TryGetClone(number, out var player, out blocker) || !CanChange(owner, number, out blocker))
                return false;
            string folder = FolderOf(player);
            int processId = RunningProcessId(folder);
            if (player.IsActive && !player.Deactivate(out var error))
            {
                blocker = $"Multiplayer Play Mode didn't switch it off: {error}";
                return false;
            }
            SetOwner(number, null);
            Debug.Log($"{k_Marker} '{owner}' closed Multiplayer Play Mode player {number} ('{player.Name}').");
            EventLog.Write("mppm.closed", owner, $"player {number}");
            if (processId > 0)
                EndWhenLate(processId, player.Name);
            blocker = null;
            return true;
        }

        /// <summary>
        /// Puts clone <paramref name="number"/> in play mode on its own, while the main Editor stays as it is. It doesn't
        /// take the main Editor's play-mode lock, since the main Editor doesn't play; a Play in the main Editor still
        /// plays every clone that's on, this one included.
        /// </summary>
        public static bool TryPlayAlone(string owner, int number, out string blocker) => TrySend(owner, number, new PlayMessage(), "play", out blocker);

        /// <summary>Ends clone <paramref name="number"/>'s own play mode (see <see cref="TryPlayAlone"/>).</summary>
        public static bool TryStopAlone(string owner, int number, out string blocker) => TrySend(owner, number, new StopMessage(), "stop", out blocker);

        static bool TrySend(string owner, int number, object message, string what, out string blocker)
        {
            if (!TryGetClone(number, out var player, out blocker) || !CanChange(owner, number, out blocker))
                return false;
            if (player.PlayerState != PlayerState.Launched)
            {
                blocker = $"player {number} isn't launched ({player.PlayerState})";
                return false;
            }
            var id = player.TypeDependentPlayerInfo?.VirtualProjectIdentifier;
            var messaging = MessagingService.GetMain(MessagingService.k_DefaultChannelName);
            if (id == null || messaging == null)
            {
                blocker = "Multiplayer Play Mode's messaging to the clone isn't up";
                return false;
            }
            string name = player.Name;
            messaging.Send(message, id,
                () => Debug.Log($"{k_Marker} Multiplayer Play Mode player {number} ('{name}') took '{what}' from '{owner}'."),
                e => Debug.LogWarning($"{k_Marker} Multiplayer Play Mode player {number} ('{name}') didn't take '{what}' from '{owner}': {e}"));
            blocker = null;
            return true;
        }

        // A clone's start loads the whole project into a second Editor on the same graphics card and processor, which
        // has been seen beside a graphics card hang in the main Editor during another session's run (2026-12-31). So it
        // never starts beside anyone else's turn: not while someone holds or is called to the play-mode lock, nor during
        // a test run, compile or import. Holding the lock yourself (TryAcquire) is the way to launch inside your turn.
        static bool CanStartBesideOthers(string owner, out string blocker)
        {
            blocker = null;
            var holder = PlayModeLock.Current;
            if (holder != null && holder.Owner != owner)
            {
                blocker = $"'{holder.Owner}' has the play-mode lock ({holder.Purpose}): a clone never starts beside someone's run. " +
                    "Launch once the lock is free, or inside your own turn (PlayModeLock.TryAcquire, then TryLaunch, then Release)";
                return false;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                blocker = "the main Editor is in play mode: launch a clone in edit mode";
            else if (PlayModeLock.IsRunningTests)
                blocker = "a test run is going: launch once it's done";
            else if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                blocker = "scripts are compiling or assets importing: launch once they've settled";
            return blocker == null;
        }

        static bool TryGetClone(int number, out UnityPlayer player, out string blocker)
        {
            player = null;
            blocker = null;
            if (CloneEditor.IsClone)
            {
                blocker = "this is a clone: players are launched and closed from the main Editor";
                return false;
            }
            var players = MultiplayerPlaymode.Players;
            if (players == null || number < 2 || number > players.Length || players[number - 1] == null)
            {
                blocker = $"there's no player {number}: clones are numbered 2 to {(players == null ? 4 : players.Length)}";
                return false;
            }
            player = players[number - 1];
            if (player.Type != PlayerType.Clone)
            {
                blocker = $"player {number} isn't a clone";
                player = null;
                return false;
            }
            return true;
        }

        static bool CanChange(string owner, int number, out string blocker)
        {
            blocker = null;
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Name who is asking (your session's owner name).", nameof(owner));
            if (ReadOwners().TryGetValue(number, out string other) && other != owner)
            {
                blocker = $"player {number} was launched by '{other}': ask that session, or the user";
                return false;
            }
            return true;
        }

        // A clone's folder under Library/VP, once Multiplayer Play Mode has made one.
        static string FolderOf(UnityPlayer player)
        {
            string id = player.TypeDependentPlayerInfo?.VirtualProjectIdentifier?.ToString();
            return string.IsNullOrEmpty(id) ? null : Path.Combine(ProjectGuard.ProjectPath, "Library", "VP", id).Replace('\\', '/');
        }

        // The clone Editor's process, from the EditorInstance.json every Editor writes in its Library, while it runs.
        static int RunningProcessId(string folder)
        {
            if (folder == null || !StateFile.TryRead(Path.Combine(folder, "Library", "EditorInstance.json"), out string text))
                return 0;
            var match = Regex.Match(text, "\"process_id\"\\s*:\\s*(\\d+)");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out int id))
                return 0;
            try
            {
                using var process = Process.GetProcessById(id);
                return !process.HasExited && process.ProcessName.IndexOf("Unity", StringComparison.OrdinalIgnoreCase) >= 0 ? id : 0;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                return 0;
            }
        }

        // Ends a switched-off clone that hasn't closed by itself in time (pending dialogs in it can keep it up).
        static void EndWhenLate(int processId, string name)
        {
            double deadline = EditorApplication.timeSinceStartup + CloseGraceSeconds;
            EditorApplication.CallbackFunction check = null;
            check = () =>
            {
                if (EditorApplication.timeSinceStartup < deadline)
                    return;
                EditorApplication.update -= check;
                try
                {
                    using var process = Process.GetProcessById(processId);
                    if (process.HasExited || process.ProcessName.IndexOf("Unity", StringComparison.OrdinalIgnoreCase) < 0)
                        return;
                    process.Kill();
                    Debug.Log($"{k_Marker} Multiplayer Play Mode clone '{name}' hadn't closed {CloseGraceSeconds:0} s after it was switched off: its process ({processId}) was ended.");
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Gone already.
                }
            };
            EditorApplication.update += check;
        }

        // The Unity AI bridge's connection approvals are kept per project folder, so a clone starts with none and asks the
        // person again for every agent that reaches it. The main Editor's are copied in before it starts.
        static void CopyApprovals(string folder)
        {
            if (folder == null)
                return;
            string source = Path.Combine(ProjectGuard.ProjectPath, k_ApprovalsFile);
            string target = Path.Combine(folder, k_ApprovalsFile);
            try
            {
                if (!File.Exists(source) || (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(source)))
                    return;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(source, target, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"{k_Marker} Couldn't copy the Unity AI bridge's approvals to the clone ({e.Message}): it may ask again for agents that reach it.");
            }
        }

        static Dictionary<int, string> ReadOwners()
        {
            var owners = new Dictionary<int, string>();
            if (!StateFile.TryRead(Path.Combine(ProjectGuard.ProjectPath, k_OwnersFile), out string text))
                return owners;
            foreach (string line in text.Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0 && int.TryParse(line.Substring(0, tab), out int number))
                    owners[number] = line.Substring(tab + 1).Trim();
            }
            return owners;
        }

        static void SetOwner(int number, string owner)
        {
            var owners = ReadOwners();
            if (owner == null)
                owners.Remove(number);
            else
                owners[number] = owner;
            var lines = new List<string>();
            foreach (var (n, o) in owners)
                lines.Add($"{n}\t{o}");
            StateFile.TryWrite(Path.Combine(ProjectGuard.ProjectPath, k_OwnersFile), string.Join("\n", lines));
        }
    }
}
