using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// The way sessions sharing this Editor refresh the asset database: <see cref="TryRefresh"/> in place of
    /// <c>AssetDatabase.Refresh()</c>. A refresh imports and compiles whatever is on disk, so one that lands while
    /// another session is halfway through a change compiles that half-done change (and can leave Unity's list of scripts
    /// out of step with the files) for everyone. This holds a refresh back until no other session is editing.
    /// </summary>
    /// <remarks>
    /// <para>A session is editing while its edit claim (<c>Temp/EditClaims/&lt;owner&gt;.claim</c>, see
    /// <see cref="CompileStatus"/>) is fresh: written within <see cref="CompileStatus.ClaimLifetimeMinutes"/>. Asking for a
    /// refresh says the asker's own edits are finished, so the claims of everyone waiting in line don't hold the refresh
    /// back; one refresh then serves the whole line. A refresh is also held back while play mode is on or the play-mode
    /// lock is held (a run or a test run is in progress), and while Unity is compiling or importing. A turn that's been
    /// called but not taken yet doesn't hold it back: the lock waits for the refresh instead.</para>
    /// <para>The line is kept in SessionState, so a script reload doesn't lose it. <see cref="StatePath"/> says where
    /// things stand, one line: <c>waiting: &lt;why&gt;</c>, <c>refreshing</c>, or <c>done HH:mm:ss</c> once the refresh
    /// and any compile it started are over. To wait from a shell:
    /// <c>until grep -q '^done' Temp/SharedRefresh.state; do sleep 3; done; cat Temp/CompileStatus.state</c>.</para>
    /// <para>A person's own refresh (Ctrl+R, the Assets menu) isn't held back: this only covers sessions that call it.</para>
    /// </remarks>
    [AutoStaticsCleanup]
    public static partial class SharedRefresh
    {
        public const string StatePath = "Temp/SharedRefresh.state";
        /// <summary>How long Unity must stay idle after a refresh before it's reported done (s): a compile a refresh asks
        /// for starts a moment after it.</summary>
        public const float SettleSeconds = 2f;

        const string k_Marker = "[SharedRefresh]";
        const string k_LineKey = "AgentCoordination.SharedRefresh.Line";
        const string k_ReasonKey = "AgentCoordination.SharedRefresh.Reason";
        const string k_IsSettlingKey = "AgentCoordination.SharedRefresh.IsSettling";
        const string k_LastBusyKey = "AgentCoordination.SharedRefresh.LastBusy";
        const double k_CheckInterval = 0.5;

        static double s_NextCheck;

        /// <summary>True from the moment a refresh starts until it, and any compile it started, is over.</summary>
        public static bool IsRefreshing => SessionState.GetBool(k_IsSettlingKey, false);

        /// <summary>Who is waiting for a refresh, first asked first.</summary>
        public static IReadOnlyList<string> Line => ReadLine();

        /// <summary>
        /// Refreshes the asset database now when nothing holds it back, and returns true. Otherwise puts
        /// <paramref name="owner"/> in line, writes why to <see cref="StatePath"/> and returns false; the refresh then runs
        /// by itself once nothing holds it back. Either way, wait for <see cref="StatePath"/> to read <c>done</c> before
        /// reading <c>Temp/CompileStatus.state</c>. Call it only once every file of the change is written.
        /// </summary>
        public static bool TryRefresh(string owner)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Name who is asking for the refresh (your session's owner name).", nameof(owner));
            var line = ReadLine();
            if (!line.Contains(owner))
            {
                line.Add(owner);
                WriteLine(line);
            }
            EventLog.Write("refresh.asked", owner);
            // Files were just written: the play-mode lock looks at the scripts on disk again before letting anyone start.
            PlayModeLock.CheckScriptsSoon();
            if (IsHeldBack(line, out string reason))
            {
                Wait(reason);
                Listen();
                return false;
            }
            Refresh(line);
            return true;
        }

        /// <summary>Takes <paramref name="owner"/> out of line, when it no longer needs the refresh.</summary>
        public static void LeaveLine(string owner)
        {
            var line = ReadLine();
            if (line.Remove(owner))
                WriteLine(line);
            if (line.Count == 0 && !SessionState.GetBool(k_IsSettlingKey, false))
                SessionState.EraseString(k_ReasonKey);
        }

        /// <summary>Picks the line and a settling refresh back up after a script reload. Unity calls this; don't call it.</summary>
        [OnCodeLoaded]
        public static void Listen()
        {
            EditorApplication.update -= Pump;
            EditorApplication.update += Pump;
        }

        static void Pump()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < s_NextCheck)
                return;
            s_NextCheck = now + k_CheckInterval;

            if (SessionState.GetBool(k_IsSettlingKey, false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                    SessionState.SetFloat(k_LastBusyKey, (float)now);
                else if (now - SessionState.GetFloat(k_LastBusyKey, 0f) >= SettleSeconds)
                {
                    SessionState.SetBool(k_IsSettlingKey, false);
                    ImportClock.NoteRefreshDone();
                    PlayModeLock.CheckScriptsSoon();
                    WriteState("done " + DateTime.Now.ToString("HH:mm:ss"));
                    EventLog.Write("refresh.done", string.Empty);
                }
                return;
            }

            var line = ReadLine();
            if (line.Count == 0)
            {
                EditorApplication.update -= Pump;
                return;
            }
            if (IsHeldBack(line, out string reason))
                Wait(reason);
            else
                Refresh(line);
        }

        static void Refresh(List<string> line)
        {
            WriteLine(new List<string>());
            SessionState.EraseString(k_ReasonKey);
            SessionState.SetBool(k_IsSettlingKey, true);
            SessionState.SetFloat(k_LastBusyKey, (float)EditorApplication.timeSinceStartup);
            WriteState("refreshing");
            Debug.Log($"{k_Marker} Refreshing for {string.Join(", ", line)}.");
            ImportClock.NoteRefreshStarting();
            EventLog.Write("refresh.started", string.Empty, "for " + string.Join(", ", line));
            AssetDatabase.Refresh();
            Listen();
        }

        // What keeps the refresh from running now, if anything.
        static bool IsHeldBack(List<string> line, out string reason)
        {
            if (PlayModeLock.Current is { IsByHand: true })
                reason = "a person is playing by hand (scripts can't reload in play mode); it refreshes by itself when they stop";
            else if (EditorApplication.isPlayingOrWillChangePlaymode)
                reason = "play mode is on; it refreshes by itself when it ends";
            // A turn that's only been called doesn't hold a refresh back: the play-mode lock waits for scripts on disk to
            // be taken in before anyone starts, so here the refresh goes first.
            else if (PlayModeLock.Current is { IsReserved: false } holder)
                reason = $"the play-mode lock is held by {holder.Owner} ({holder.Purpose})";
            else if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                reason = "Unity is compiling or importing";
            else
                reason = EditingHoldReason(EditingOwners(), line);
            return reason != null;
        }

        /// <summary>
        /// Why sessions still editing hold a refresh back, or null when none does: a fresh claim holds it back, unless its
        /// owner is in the refresh's line (asking for the refresh says its edits are done).
        /// </summary>
        internal static string EditingHoldReason(IEnumerable<string> editing, ICollection<string> line)
        {
            var others = editing.Where(o => !line.Contains(o)).ToList();
            return others.Count > 0 ? "still editing: " + string.Join(", ", others) : null;
        }

        // Owners whose edit claims are fresh (written within the claim lifetime).
        static IEnumerable<string> EditingOwners() => EditClaims.EditingOwners();

        static void Wait(string reason)
        {
            WriteState("waiting: " + reason);
            if (SessionState.GetString(k_ReasonKey, string.Empty) == reason)
                return;
            SessionState.SetString(k_ReasonKey, reason);
            Debug.Log($"{k_Marker} Refresh for {string.Join(", ", ReadLine())} waits: {reason}.");
        }

        static List<string> ReadLine() =>
            SessionState.GetString(k_LineKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();

        static void WriteLine(List<string> line) => SessionState.SetString(k_LineKey, string.Join("\n", line));

        static void WriteState(string state)
        {
            StateFile.TryWriteIfChanged(StatePath, state);
        }
    }
}
