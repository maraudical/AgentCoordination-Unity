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
    /// <see cref="CompileStatus"/>) is fresh, written within <see cref="CompileStatus.ClaimLifetimeMinutes"/>, and covers a
    /// script changed on disk, not imported yet and itself written within that time. Asking for a
    /// refresh says the asker's own edits are finished, so the claims of everyone waiting for one don't hold it back; one
    /// refresh then serves them all.</para>
    /// <para>It waits in the play-mode lock's line, by priority like any run (see <see cref="TurnPriority"/>), and so never
    /// starts while a run or a test run is going. Unity takes in every changed script as play mode starts, so runs wait
    /// for the refresh in turn while scripts have changed on disk. A session that lets go of its edit claim with scripts
    /// of its own still to load gets a refresh in line by itself. <see cref="StatePath"/> says where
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
        const string k_ReasonKey = "AgentCoordination.SharedRefresh.Reason";
        const string k_RefreshingForKey = "AgentCoordination.SharedRefresh.RefreshingFor";
        const string k_RefreshingPurposeKey = "AgentCoordination.SharedRefresh.RefreshingPurpose";
        const string k_IsSettlingKey = "AgentCoordination.SharedRefresh.IsSettling";
        const string k_LastBusyKey = "AgentCoordination.SharedRefresh.LastBusy";
        const string k_StartedKey = "AgentCoordination.SharedRefresh.Started";
        const string k_HasCompiledKey = "AgentCoordination.SharedRefresh.HasCompiled";
        const string k_LastTookKey = "AgentCoordination.SharedRefresh.LastTook";
        const double k_CheckInterval = 0.5;
        const string k_DefaultPurpose = "Import and compile what changed";

        static double s_NextCheck;

        /// <summary>True from the moment a refresh starts until it, and any compile it started, is over.</summary>
        public static bool IsRefreshing => SessionState.GetBool(k_IsSettlingKey, false);

        /// <summary>Who asked for the refresh that's going, empty when none is.</summary>
        public static IReadOnlyList<string> RefreshingFor =>
            IsRefreshing ? SessionState.GetString(k_RefreshingForKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

        /// <summary>
        /// How long the last refresh that compiled scripts took, from its start until the scripts had loaded; null when
        /// there hasn't been one since the Editor started.
        /// </summary>
        public static TimeSpan? LastCompileTook
        {
            get
            {
                float seconds = SessionState.GetFloat(k_LastTookKey, 0f);
                return seconds > 0f ? TimeSpan.FromSeconds(seconds) : null;
            }
        }

        /// <summary>What the refresh that's going is for, empty when none is.</summary>
        internal static string RefreshingPurpose => IsRefreshing ? SessionState.GetString(k_RefreshingPurposeKey, string.Empty) : string.Empty;

        /// <summary>Who is waiting for a refresh, the next to go first.</summary>
        public static IReadOnlyList<string> Line =>
            PlayModeLock.Queue.Where(w => w.Kind == TurnKind.Refresh).Select(w => w.Owner).Distinct().ToList();

        /// <summary>
        /// Refreshes the asset database now when nothing holds it back, and returns true. Otherwise puts the refresh in
        /// the play-mode lock's line, by <paramref name="priority"/> like any run, writes what it waits for to
        /// <see cref="StatePath"/> and returns false; it then runs by itself on its turn. Either way, wait for
        /// <see cref="StatePath"/> to read <c>done</c> before reading <c>Temp/CompileStatus.state</c>. Call it only once
        /// every file of the change is written.
        /// </summary>
        /// <param name="owner">Your session's own name (as its title shows it).</param>
        /// <param name="purpose">What it takes in ("Recompile the sleeve fix"): the queue shows it.</param>
        /// <param name="priority">How urgent it is (see <see cref="TurnPriority"/>). Always say; left out, it's P2.</param>
        /// <param name="priorityReason">Why, in a few words. P0 needs it.</param>
        /// <param name="agent">Your AI's name ("Claude", "Gemini", "Codex", "Cursor"...): the queue shows it with its
        /// icon. Always say: left out, it is worked out from the call where it can be (see
        /// <see cref="PlayModeLock.DetectCallingAgent"/>), and a call over MCP that can't be told is refused.</param>
        public static bool TryRefresh(string owner, string purpose = null, TurnPriority? priority = null, string priorityReason = null,
            string agent = null)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Name who is asking for the refresh (your session's owner name).", nameof(owner));
            PlayModeLock.NoteCaller(owner, agent, purpose, priority, nameof(TryRefresh));
            var turn = PlayModeLock.NewTurn(owner, PlayModeLock.CleanPurpose(purpose, k_DefaultPurpose), TurnKind.Refresh, priority, priorityReason);
            EventLog.Write("refresh.asked", owner, turn.Purpose);
            // Files were just written: the play-mode lock looks at the scripts on disk again before letting anyone start.
            PlayModeLock.CheckScriptsSoon();
            PlayModeLock.JoinForRefresh(turn);
            return IsRefreshing;
        }

        /// <summary>Takes <paramref name="owner"/>'s refreshes out of line, when it no longer needs them.</summary>
        public static void LeaveLine(string owner)
        {
            foreach (var waiter in PlayModeLock.Queue)
                if (waiter.Owner == owner && waiter.Kind == TurnKind.Refresh)
                    PlayModeLock.LeaveQueue(owner, waiter.Purpose);
        }

        /// <summary>Picks the line and a settling refresh back up after a script reload. Unity calls this; don't call it.</summary>
        [OnCodeLoaded]
        public static void Listen()
        {
            if (CloneEditor.IsClone)
                return;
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
                {
                    SessionState.SetFloat(k_LastBusyKey, (float)now);
                    if (EditorApplication.isCompiling)
                        SessionState.SetBool(k_HasCompiledKey, true);
                }
                else if (now - SessionState.GetFloat(k_LastBusyKey, 0f) >= SettleSeconds)
                {
                    SessionState.SetBool(k_IsSettlingKey, false);
                    if (SessionState.GetBool(k_HasCompiledKey, false))
                        SessionState.SetFloat(k_LastTookKey, (float)(now - SettleSeconds) - SessionState.GetFloat(k_StartedKey, 0f));
                    ImportClock.NoteRefreshDone();
                    PlayModeLock.CheckScriptsSoon();
                    PlayModeLock.ForgetPendingOwners();
                    WriteState("done " + DateTime.Now.ToString("HH:mm:ss"));
                    EventLog.Write("refresh.done", string.Empty);
                }
                return;
            }

            EditorApplication.update -= Pump;
        }

        /// <summary>Refreshes now, for everyone in <paramref name="served"/>. Called by the play-mode lock on its turn.</summary>
        internal static void Start(List<PlayModeLock.Waiter> served)
        {
            var owners = served.Select(w => w.Owner).Distinct().ToList();
            string who = string.Join(", ", owners);
            SessionState.SetString(k_RefreshingForKey, string.Join("\n", owners));
            SessionState.SetString(k_RefreshingPurposeKey, string.Join("; ", served.Select(w => w.Purpose).Distinct()));
            // Whose scripts it takes in, looked up while they still count as changed.
            PlayModeLock.CheckScriptsSoon();
            PlayModeLock.HasPendingScriptChanges(out _);
            SessionState.EraseString(k_ReasonKey);
            SessionState.SetBool(k_IsSettlingKey, true);
            SessionState.SetFloat(k_LastBusyKey, (float)EditorApplication.timeSinceStartup);
            SessionState.SetFloat(k_StartedKey, (float)EditorApplication.timeSinceStartup);
            SessionState.SetBool(k_HasCompiledKey, false);
            WriteState("refreshing");
            Debug.Log($"{k_Marker} Refreshing for {who}.");
            ImportClock.NoteRefreshStarting();
            EventLog.Write("refresh.started", string.Empty, "for " + who);
            AssetDatabase.Refresh();
            Listen();
        }

        /// <summary>
        /// Why sessions still editing hold a refresh back, or null when none does: a fresh claim holds it back, unless its
        /// owner is in the refresh's line (asking for the refresh says its edits are done). Only a claim over a recently
        /// written script that isn't imported yet counts (see <see cref="EditClaims.EditingOwnersOf(IReadOnlyCollection{string})"/>).
        /// </summary>
        internal static string EditingHoldReason(IEnumerable<string> editing, ICollection<string> line)
        {
            var others = editing.Where(o => !line.Contains(o)).ToList();
            return others.Count > 0 ? "still editing: " + string.Join(", ", others) : null;
        }

        /// <summary>Says what the first refresh in line waits for, in <see cref="StatePath"/>.</summary>
        internal static void NoteWaiting(string reason)
        {
            WriteState("waiting: " + reason);
            if (SessionState.GetString(k_ReasonKey, string.Empty) == reason)
                return;
            SessionState.SetString(k_ReasonKey, reason);
            Debug.Log($"{k_Marker} Refresh for {string.Join(", ", Line)} waits: {reason}.");
        }

        static void WriteState(string state)
        {
            StateFile.TryWriteIfChanged(StatePath, state);
        }
    }
}
