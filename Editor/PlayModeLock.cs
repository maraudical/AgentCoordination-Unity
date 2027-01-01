using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AgentCoordination
{
    /// <summary>
    /// One play session at a time for everyone driving this Editor, people and agent sessions, with a line by priority.
    /// A test takes the lock before entering play mode and it is let go when play mode ends, so nobody can enter play
    /// mode, step frames or leave play mode in the middle of someone else's run. A person pressing Play takes a turn the
    /// same way: everyone else waits in line, and the next is called when they stop.
    /// </summary>
    /// <remarks>
    /// <para>Line: when the lock is busy, <see cref="TryAcquire"/> puts the caller in line, by <see cref="TurnPriority"/> and
    /// first come, first served within one. Recompiles (<see cref="SharedRefresh"/>) wait in the same line, and a session
    /// can have several things in it, each with its own purpose. Once the lock is free it's reserved for the first in line
    /// that can go for <see cref="TurnGraceSeconds"/>; if they don't take it in time they lose their place and the next is
    /// called. Whose turn it is goes in <see cref="TurnFilePath"/>
    /// (just the name, empty when free): an agent waits for its turn with a background shell loop on that file, e.g.
    /// <c>until grep -qx "My Session" Temp/PlayModeLock.turn; do sleep 2; done</c>, and is woken when it exits.</para>
    /// <para><see cref="TryRun"/> wraps the usual test shape (take the lock, enter play mode, tick each frame, stepping the
    /// Editor if it stands still while its window is unfocused, leave play mode, let go). Started while the lock is busy, it waits in line
    /// and starts by itself when its turn comes; the caller only waits for its result.</para>
    /// <para><see cref="TryRunTests"/> does the same for the Test Runner (edit and play mode): it holds the lock from the
    /// first test to the last, play mode ending inside a play-mode run included, puts back the scenes that were open,
    /// and writes its results to a report file to wait on. Its queue is kept in SessionState, so a script reload doesn't
    /// lose it.</para>
    /// <para>The state lives in <c>Temp/</c>, so it survives script reloads and the statics reset on entering play mode,
    /// and Unity clears it on quit. A queued <see cref="TryRun"/> is held in memory and lost on a script reload; its place
    /// then lapses after the grace time. A lock nobody let go lapses at its time limit.</para>
    /// <para>While an AI holds the lock in play mode, the main toolbar shows "Playing - &lt;session&gt;" with the AI's
    /// icon (see <see cref="AgentOf"/>), and nothing otherwise. Clicking it, or the Stop button, lets a person stop the
    /// agent's run or take play mode over from it; the agent is told through its notice file (see
    /// <see cref="NoticeFolder"/>).</para>
    /// </remarks>
    [NoAutoStaticsCleanup]
    public static partial class PlayModeLock
    {
        /// <summary>Who holds the lock, what for, and until when.</summary>
        [Serializable]
        public sealed class Holder
        {
            public string Owner;
            public string Purpose;
            /// <summary>The place in line it came from, to go back to when it can't start or a person takes over.</summary>
            public Waiter Place = new Waiter();
            public long AcquiredUtcTicks;
            public long ExpiresUtcTicks;
            /// <summary>True while it's this owner's turn but they haven't taken the lock yet.</summary>
            public bool IsReserved;
            /// <summary>
            /// True for a <see cref="TryRunTests"/> run: held until its last test has run, not let go when play mode ends.
            /// </summary>
            public bool IsTestRun;
            /// <summary>
            /// True while a person plays: they pressed Play without the lock. It's their turn like any other, so everyone
            /// else waits in line, and it ends when play mode does.
            /// </summary>
            public bool IsByHand;

            public DateTime Acquired => new DateTime(AcquiredUtcTicks, DateTimeKind.Utc);
            public DateTime Expires => new DateTime(ExpiresUtcTicks, DateTimeKind.Utc);

            public override string ToString()
            {
                double left = Math.Max(0, (Expires - DateTime.UtcNow).TotalSeconds);
                if (IsByHand)
                    return $"a person playing by hand (for {(DateTime.UtcNow - Acquired).TotalSeconds:F0} s); the line moves on by itself when they stop";
                return IsReserved
                    ? $"'{Owner}' ({Purpose}), called to take its turn, {left:F0} s left to take it"
                    : $"'{Owner}' ({Purpose}){(IsTestRun ? ", running tests" : "")}, held {(DateTime.UtcNow - Acquired).TotalSeconds:F0} s, lapses in {left:F0} s";
            }
        }

        [Serializable]
        sealed class State
        {
            public Holder Holder = new Holder();
            public List<Waiter> Queue = new List<Waiter>();
            public List<OwnerRefresh> Refreshed = new List<OwnerRefresh>();
            /// <summary>The person's pause the line is held at (no owner while it isn't paused).</summary>
            public Waiter Pause = new Waiter();
            public long PausedUtcTicks;

            public bool IsHeld => !string.IsNullOrEmpty(Holder?.Owner);
            public bool IsPaused => !string.IsNullOrEmpty(Pause?.Owner);
        }

        /// <summary>Where the lock and queue are kept.</summary>
        public const string FilePath = "Temp/PlayModeLock.json";
        /// <summary>Whose turn it is: the holder's (or called owner's) name, empty when free. For agents to wait on.</summary>
        public const string TurnFilePath = "Temp/PlayModeLock.turn";
        /// <summary>
        /// A time limit that means "the setting": <see cref="CoordinationSettings.LockTimeoutSeconds"/> (Preferences &gt;
        /// AI &gt; Coordination). Any time limit of zero or less does the same.
        /// </summary>
        public const float DefaultTimeoutSeconds = 0f;
        /// <summary>How long the first in line has to take the lock once it's their turn (a setting).</summary>
        public static float TurnGraceSeconds => CoordinationSettings.TurnGraceSeconds;
        /// <summary>How long someone may wait in line before their place lapses, not counting while a person plays (a setting).</summary>
        public static float QueueTimeoutSeconds => CoordinationSettings.QueueTimeoutSeconds;
        /// <summary>The owner named for a person's own play session, while they play.</summary>
        public const string ByHandOwner = "Person playing by hand";
        // The longest a person's play session holds the line, in case its end is never seen.
        const double k_ByHandHours = 12;

        const string k_Marker = "[PlayModeLock]";

        static ActiveRun s_Run;
        static readonly Dictionary<(string Owner, string Purpose), ActiveRun> s_QueuedRuns = new();
        static double s_NextWatch;

        /// <summary>The current holder (or the owner called to take its turn), or null when the lock is free.</summary>
        public static Holder Current
        {
            get
            {
                var state = Load();
                return state.IsHeld ? state.Holder : null;
            }
        }

        /// <summary>Everything waiting in line, the next to go first. A session can be in it more than once.</summary>
        public static IReadOnlyList<Waiter> Queue => Load().Queue;

        /// <summary>True when <paramref name="owner"/> holds the lock (not just called to take it).</summary>
        public static bool IsHeldBy(string owner) => Current is { IsReserved: false } holder && holder.Owner == owner;

        /// <summary>
        /// Takes the lock for <paramref name="owner"/> (a session or tool name) for up to <paramref name="timeoutSeconds"/>
        /// (left out, or zero or less: <see cref="CoordinationSettings.LockTimeoutSeconds"/>).
        /// When someone else holds it, it's someone else's turn, others are ahead in line, or the Editor is in play mode
        /// without it, this fails with <paramref name="blocker"/> saying why and, if <paramref name="shouldJoinQueue"/>, puts
        /// the owner in line (or keeps their place). Taking it again as the same owner renews it.
        /// </summary>
        /// <param name="owner">Your session's own name (as its title shows it), not what the run is for: the toolbar shows it.</param>
        /// <param name="purpose">What you'll do with it.</param>
        /// <param name="agent">Your AI's name ("Claude", "Gemini", "Codex", "Cursor"...): the toolbar shows it with its
        /// icon. Always say: left out, it is worked out from the call where it can be (see <see cref="DetectCallingAgent"/>),
        /// and a call over MCP that can't be told is refused.</param>
        /// <param name="priority">How urgent it is (see <see cref="TurnPriority"/>). Always say; left out, it's P2.</param>
        /// <param name="priorityReason">Why, in a few words. P0 needs it.</param>
        public static bool TryAcquire(string owner, string purpose, out string blocker,
            float timeoutSeconds = DefaultTimeoutSeconds, bool shouldJoinQueue = true, string agent = null,
            TurnPriority? priority = null, string priorityReason = null)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Name who is taking the play-mode lock.", nameof(owner));
            NoteCaller(owner, agent, purpose, priority, nameof(TryAcquire));
            var turn = NewTurn(owner, purpose, TurnKind.ByHand, priority, priorityReason);
            if (shouldJoinQueue && !IsHeldBy(owner))
                AskForOwnScripts(turn);
            return TryAcquire(turn, out blocker, timeoutSeconds, shouldJoinQueue);
        }

        static bool TryAcquire(Waiter turn, out string blocker, float timeoutSeconds, bool shouldJoinQueue)
        {
            var state = Load();
            string owner = turn.Owner;
            string held;
            bool isHolder = state.IsHeld && state.Holder.Owner == owner;
            // A turn called with nothing here to start by itself may be taken with its purpose worded differently.
            bool isOwnTurn = isHolder && state.Holder.IsReserved
                && (state.Holder.Purpose == turn.Purpose || !HasCode(state.Holder.Place));
            bool isRenewing = isHolder && !state.Holder.IsReserved && !state.Holder.IsTestRun && s_Run == null
                && state.Holder.Place.Kind == TurnKind.ByHand;
            var own = WaitingLine.Find(state.Queue, owner, turn.Purpose);

            string reason = null;
            if (state.IsPaused && !isOwnTurn && !isRenewing)
                reason = k_PausedReason;
            else if (isOwnTurn)
            {
                // Called, but it can't start yet: the turn is kept until it can (see Watch).
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                    blocker = "it's this owner's turn, but a person is playing by hand; it stays first in line and is called again when they stop";
                else if (IsEntryHeldBack(state, owner, out held))
                    blocker = $"it's this owner's turn, but {held}; the turn is held open until then";
                else
                    blocker = IsPlayHeld ? k_HeldPlayFirst : null;
                if (blocker != null)
                    return false;
            }
            else if (state.IsHeld && !isRenewing)
                reason = state.Holder.ToString();
            else if (!state.IsHeld)
            {
                // The first in line that isn't less urgent: itself, when nobody is ahead.
                var ahead = state.Queue.Find(w => w == own || w.Priority <= (own ?? turn).Priority);
                if (ahead is { Kind: TurnKind.Pause })
                    reason = k_PauseAheadReason;
                else if (ahead != null && ahead != own)
                    reason = $"'{ahead.Owner}' is ahead in line ({ahead.Priority}, {ahead.Purpose})";
                else if (EditorApplication.isPlayingOrWillChangePlaymode)
                    reason = "a person is playing by hand; the line moves on by itself when they stop";
                else if (IsEntryHeldBack(state, owner, out held))
                    reason = held;
                else if (IsPlayHeld)
                    reason = k_HeldPlayFirst;
            }

            if (reason != null)
            {
                if (shouldJoinQueue)
                {
                    int number = Join(state, turn);
                    reason += $"; '{owner}' is number {number} in line (wait for its name in {TurnFilePath}; nothing else to do meanwhile)";
                    Save(state);
                }
                blocker = reason;
                return false;
            }

            var now = DateTime.UtcNow;
            var place = isOwnTurn ? state.Holder.Place : own ?? turn;
            place.Purpose = turn.Purpose;
            place.Kind = turn.Kind;
            state.Holder = new Holder
            {
                Owner = owner,
                Purpose = turn.Purpose,
                Place = place,
                AcquiredUtcTicks = isRenewing ? state.Holder.AcquiredUtcTicks : now.Ticks,
                ExpiresUtcTicks = now.AddSeconds(timeoutSeconds > 0f ? Mathf.Max(1f, timeoutSeconds) : CoordinationSettings.LockTimeoutSeconds).Ticks
            };
            state.Queue.RemoveAll(w => w.Is(owner, turn.Purpose));
            Save(state);
            // A stop or take-over notice is answered by taking the lock again.
            ClearNotice(owner);
            blocker = null;
            return true;
        }

        /// <summary>
        /// True when an open scene has unsaved changes, naming them in <paramref name="scenes"/>. Entering play mode or
        /// running tests then stops the whole Editor on Unity's "Scene(s) Have Been Modified" dialog (every session's
        /// calls hang until a person answers it), so the lock isn't given out until they're saved.
        /// </summary>
        public static bool HasUnsavedScenes(out string scenes)
        {
            var names = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && scene.isDirty)
                    names.Add(string.IsNullOrEmpty(scene.path) ? "an untitled scene" : scene.path);
            }
            scenes = names.Count == 0 ? null : string.Join(", ", names) + (names.Count == 1 ? " has" : " have") + " unsaved changes";
            return names.Count > 0;
        }

        const string k_HeldPlayFirst = "a person pressed Play and goes first; the line moves on by itself when they stop";
        const string k_UnsavedAdvice = "(whoever made them saves them; the lock waits)";

        /// <summary>Lets go of the lock if <paramref name="owner"/> holds it (or was called); the next in line is called within a second.</summary>
        public static void Release(string owner)
        {
            var state = Load();
            if (!state.IsHeld || state.Holder.Owner != owner)
                return;
            Free(state, $"'{owner}' let go");
            Save(state);
        }

        /// <summary>
        /// Takes <paramref name="owner"/>'s entry with that <paramref name="purpose"/> out of the line (null: all of theirs),
        /// with the queued run or tests it was for.
        /// </summary>
        public static void LeaveQueue(string owner, string purpose = null)
        {
            if (purpose != null)
                purpose = CleanPurpose(purpose);
            foreach (var key in new List<(string Owner, string Purpose)>(s_QueuedRuns.Keys))
                if (key.Owner == owner && (purpose == null || key.Purpose == purpose))
                    s_QueuedRuns.Remove(key);
            NoteQueuedRuns();
            DropQueuedTests(owner, purpose);
            var state = Load();
            if (state.Queue.RemoveAll(w => w.Owner == owner && (purpose == null || w.Purpose == purpose)) > 0)
                Save(state);
        }

        /// <summary>Clears the lock whoever holds it and calls the next in line. For a stuck lock.</summary>
        public static void ForceRelease()
        {
            var state = Load();
            if (!state.IsHeld)
                return;
            Debug.LogWarning($"{k_Marker} Cleared by hand; it was held by {state.Holder}.");
            Free(state, "cleared by hand");
            Save(state);
        }

        /// <summary>
        /// Runs a play-mode test under the lock: takes it, enters play mode, calls <paramref name="tick"/> with the frame
        /// number (1 = the first play frame) every frame until it returns true or <paramref name="maxFrames"/> pass, then
        /// leaves play mode, lets go and calls <paramref name="finished"/> (in edit mode; true when the tick finished, false
        /// on the frame limit or when play mode ended early). A session can queue
        /// several, each with its own <paramref name="purpose"/> (the same purpose again replaces the one queued); to run
        /// some in a set order (the arms of an A/B), start the next from the previous one's <paramref name="finished"/>. When a person stops the run or takes play mode over from
        /// it, <paramref name="finished"/> gets false (after a take-over at once, while they play) and
        /// <see cref="NoticeOf"/> says which and what to do. When the lock is busy the run waits in line and starts
        /// by itself on its turn (returns true, logging its place), or with <paramref name="shouldQueueIfBusy"/> false it
        /// returns false without doing anything. <paramref name="agent"/> names the AI calling, for the toolbar's icon.
        /// Call it from edit mode.
        /// </summary>
        /// <param name="owner">Your session's own name (as its title shows it), not what the run is for: the toolbar shows it.</param>
        /// <param name="purpose">What the run is for.</param>
        /// <param name="agent">Your AI's name ("Claude", "Gemini", "Codex", "Cursor"...): the toolbar shows it with its
        /// icon. Always say: left out, it is worked out from the call where it can be (see <see cref="DetectCallingAgent"/>),
        /// and a call over MCP that can't be told is refused.</param>
        /// <param name="priority">How urgent it is (see <see cref="TurnPriority"/>). Always say; left out, it's P2.</param>
        /// <param name="priorityReason">Why, in a few words. P0 needs it.</param>
        public static bool TryRun(string owner, string purpose, Func<int, bool> tick, int maxFrames = 600,
            Action<bool> finished = null, float timeoutSeconds = DefaultTimeoutSeconds, bool shouldQueueIfBusy = true,
            string agent = null, TurnPriority? priority = null, string priorityReason = null)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Name who is running it.", nameof(owner));
            NoteCaller(owner, agent, purpose, priority, nameof(TryRun));
            var turn = NewTurn(owner, purpose, TurnKind.Run, priority, priorityReason);
            purpose = turn.Purpose;
            if (s_Run != null && s_Run.Owner == owner && s_Run.Purpose == purpose)
            {
                Debug.LogError($"{k_Marker} '{owner}' has '{purpose}' going already; give another run its own purpose.");
                return false;
            }
            if (shouldQueueIfBusy)
                AskForOwnScripts(turn);
            var run = new ActiveRun(turn, tick, maxFrames, finished, timeoutSeconds);
            string blocker;
            if (s_Run == null)
            {
                if (TryAcquire(turn, out blocker, timeoutSeconds, shouldQueueIfBusy))
                {
                    Start(run);
                    return true;
                }
            }
            else
            {
                // Another run in this Editor is going: wait behind it.
                blocker = $"'{s_Run.Owner}' has a run going";
                if (shouldQueueIfBusy)
                {
                    var state = Load();
                    Join(state, turn);
                    Save(state);
                }
            }

            if (!shouldQueueIfBusy)
            {
                Debug.LogWarning($"{k_Marker} '{owner}' can't run '{purpose}' yet: {blocker}.");
                return false;
            }
            s_QueuedRuns.TryGetValue((owner, purpose), out var previous);
            s_QueuedRuns[(owner, purpose)] = run;
            NoteQueuedRuns();
            if (previous != null)
            {
                Debug.LogWarning($"{k_Marker} '{owner}' queued '{purpose}' again; the new run replaces the one waiting.");
                // Told it won't run on the next Editor tick, not from inside this call: a callback that queues again
                // would otherwise replace (and fail) the run being queued here before this call returns. Not told when
                // the new run reports to the same callback: the caller already knows it queued again.
                var dropped = previous.Finished;
                if (dropped != null && dropped != finished)
                {
                    OnNextTick(() =>
                    {
                        try
                        {
                            dropped(false);
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    });
                }
            }
            Debug.Log($"{k_Marker} '{owner}' queued '{purpose}': {blocker}. It starts by itself on its turn; nothing to do meanwhile.");
            return true;
        }

        static void Start(ActiveRun run)
        {
            // The run ends itself a little before its lock would lapse, so it never plays on without the lock.
            float limit = run.TimeoutSeconds > 0f ? Mathf.Max(1f, run.TimeoutSeconds) : CoordinationSettings.LockTimeoutSeconds;
            run.DeadlineUtc = DateTime.UtcNow.AddSeconds(Mathf.Max(1f, limit - k_RunEndMarginSeconds));
            s_Run = run;
            // Kept across script reloads, which wipe s_Run: a run cut off by one is ended (TryEndOrphanedPlay).
            SessionState.SetString(k_RunOwnerKey, run.Owner);
            EditorApplication.update -= Pump;
            EditorApplication.update += Pump;
            EditorApplication.EnterPlaymode();
        }

        /// <summary>Watches the lock, from each load of the scripts on. Unity calls this; don't call it.</summary>
        [OnCodeLoaded]
        public static void WatchFromLoad()
        {
            // A clone's play follows the main Editor's (or its own scenario); the lock is the main Editor's.
            if (CloneEditor.IsClone)
                return;
            TellDroppedRuns();
            // A compile no shared refresh started is over once its scripts load; a refresh's is once it has settled.
            if (!SharedRefresh.IsRefreshing)
                ForgetPendingOwners();
            EditorApplication.update -= Watch;
            EditorApplication.update += Watch;
        }

        // Edit mode is left both for play mode and for a script reload; only coming back from play mode ends a turn.
        const string k_IsInPlayModeKey = "AgentCoordination.PlayModeLock.IsInPlayMode";

        /// <summary>Notes whether edit mode is being left for play mode. Unity calls this; don't call it.</summary>
        [OnExitingEditMode]
        public static void NoteLeavingEditMode()
        {
            if (CloneEditor.IsClone)
                return;
            SessionState.SetBool(k_IsInPlayModeKey, EditorApplication.isPlayingOrWillChangePlaymode);
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                NotePlayOwner();
        }

        /// <summary>
        /// Play mode is over: whoever held the lock for it is done with it, and the next in line is called. Back from a
        /// script reload instead, nothing has ended (a held lock stays held). Unity calls this; don't call it.
        /// </summary>
        [OnEnteringEditMode]
        public static void EndTurnAfterPlayMode()
        {
            if (CloneEditor.IsClone)
                return;
            if (!SessionState.GetBool(k_IsInPlayModeKey, false))
                return;
            SessionState.SetBool(k_IsInPlayModeKey, false);
            ForgetPlayOwner();
            var lockState = Load();
            if (lockState.IsHeld && !lockState.Holder.IsReserved && lockState.Holder.IsTestRun)
            {
                // A play-mode test run leaves play mode before it's over (results, scene restore, the next mode): the
                // lock is let go when its last run finishes (TryRunTests), not here.
                Debug.Log($"{k_Marker} Play mode ended inside '{lockState.Holder.Owner}' test run; the lock stays with it until the run is over.");
            }
            else if (lockState.IsHeld && !lockState.Holder.IsReserved)
            {
                Free(lockState, $"play mode ended for '{lockState.Holder.Owner}'");
                Save(lockState);
            }
            // The run's finished callback only after the lock is let go: a run it starts (the next arm of an A/B, say)
            // then takes the lock afresh, or waits behind whoever was already in line. Called first, the run it started
            // took the lock still held for the old one, which the release here then cleared, ending it at frame 0.
            if (s_Run != null)
                FinishRun();
            s_IsStoppedByPerson = false;
        }

        /// <summary>
        /// Calls <paramref name="action"/> on the next Editor tick, outside the current call. Not through
        /// <c>EditorApplication.delayCall</c>, which this Editor sometimes stops calling altogether.
        /// </summary>
        internal static void OnNextTick(Action action)
        {
            EditorApplication.CallbackFunction once = null;
            once = () =>
            {
                EditorApplication.update -= once;
                action();
            };
            EditorApplication.update += once;
        }

        // Loads the state and drops whatever has lapsed: a stale holder or call (calling the next), and stale waiters.
        static State Load()
        {
            State state = null;
            bool hasChanged = false;
            if (StateFile.TryRead(FilePath, out string json))
            {
                string why = null;
                try
                {
                    state = string.IsNullOrWhiteSpace(json) ? null : JsonUtility.FromJson<State>(json);
                    if (state == null)
                        why = "it's empty";
                }
                catch (Exception e)
                {
                    why = e.Message;
                }
                if (why != null)
                {
                    // Kept for a look, then started over: everyone in line has to queue again, which beats a lock nobody
                    // can read (held by no one, or by someone forever).
                    StateFile.KeepUnreadable(FilePath, why);
                    state = null;
                    hasChanged = true;
                }
            }
            state ??= new State();
            state.Holder ??= new Holder();
            // Written before a holder had its place in line with it.
            if (string.IsNullOrEmpty(state.Holder.Place?.Owner))
                state.Holder.Place = new Waiter { Owner = state.Holder.Owner, Purpose = state.Holder.Purpose };
            state.Queue ??= new List<Waiter>();

            long now = DateTime.UtcNow.Ticks;
            if (state.Queue.RemoveAll(w => string.IsNullOrEmpty(w.Owner) || now >= w.ExpiresUtcTicks) > 0)
                hasChanged = true;
            if (state.IsHeld && now >= state.Holder.ExpiresUtcTicks)
            {
                Debug.LogWarning(state.Holder.IsReserved
                    ? $"{k_Marker} '{state.Holder.Owner}' didn't take its turn in time; calling the next."
                    : $"{k_Marker} '{state.Holder.Owner}' ({state.Holder.Purpose}) lapsed without letting go; clearing it.");
                Free(state, "lapsed");
                hasChanged = true;
            }
            if (hasChanged)
                Save(state);
            return state;
        }

        static void Save(State state)
        {
            NoteChanges(state);
            StateFile.TryWrite(FilePath, JsonUtility.ToJson(state, true));
            StateFile.TryWriteIfChanged(TurnFilePath, state.IsHeld ? state.Holder.Owner : string.Empty);
            RefreshToolbar();
        }

        // How long before its lock would lapse a run ends itself.
        const float k_RunEndMarginSeconds = 5f;

        // Leaves play mode without the run finishing; its finished callback gets false once back in edit mode.
        static void EndRunEarly(ActiveRun run)
        {
            run.IsDone = true;
            run.HasCompleted = false;
            EditorApplication.ExitPlaymode();
        }

        static void Pump()
        {
            var run = s_Run;
            if (run == null)
            {
                EditorApplication.update -= Pump;
                return;
            }
            if (!EditorApplication.isPlaying)
                return;
            StepIfStill(run);
            if (run.IsDone)
                return;
            if (DateTime.UtcNow >= run.DeadlineUtc)
            {
                Debug.LogWarning($"{k_Marker} '{run.Owner}' run reached its lock's time limit at frame {run.Frame}; ending it.");
                EndRunEarly(run);
                return;
            }

            run.Frame++;
            bool isDone;
            try
            {
                isDone = run.Tick(run.Frame);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                isDone = true;
            }
            if (isDone || run.Frame >= run.MaxFrames)
            {
                run.IsDone = true;
                run.HasCompleted = isDone;
                EditorApplication.ExitPlaymode();
            }
        }

        // One game frame per tick, whether or not the Editor's window has focus. Unfocused, play mode may not move by itself
        // (Run In Background off, or paused), so it's stepped then; stepping it while it does move would draw every frame
        // twice.
        static void StepIfStill(ActiveRun run)
        {
            bool isStill = run.LastFrameCount == Time.frameCount;
            if (isStill && !InternalEditorUtility.isApplicationActive)
            {
                bool wasPaused = EditorApplication.isPaused;
                EditorApplication.Step();
                // A step leaves play mode paused; only a pause that was there before stays.
                if (!wasPaused)
                    EditorApplication.isPaused = false;
            }
            run.LastFrameCount = Time.frameCount;
        }

        static void FinishRun()
        {
            var run = s_Run;
            s_Run = null;
            SessionState.EraseString(k_RunOwnerKey);
            EditorApplication.update -= Pump;
            if (s_IsStoppedByPerson)
                Debug.LogWarning($"{k_Marker} '{run.Owner}' run was stopped by a person at frame {run.Frame} of {run.MaxFrames}; wait for their go-ahead before running again (see {NoticePathOf(run.Owner)}).");
            else if (!run.HasCompleted)
                Debug.LogWarning($"{k_Marker} '{run.Owner}' run stopped at frame {run.Frame} of {run.MaxFrames} without finishing.");
            s_IsStoppedByPerson = false;
            try
            {
                run.Finished?.Invoke(run.HasCompleted);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        // Starts a queued run when its owner is called, and keeps the toolbar current (twice a second at most).
        static void Watch()
        {
            if (EditorApplication.timeSinceStartup < s_NextWatch)
                return;
            s_NextWatch = EditorApplication.timeSinceStartup + 0.5;

            HandleStopRequests();
            HandleRestartRequests();
            var state = Load();
            bool isPlaying = EditorApplication.isPlayingOrWillChangePlaymode;
            // Paused, nobody rises by waiting or loses their place: the line goes on as it was once the person unpauses.
            if (TryKeepWaitingInLine(state) | (state.IsPaused ? TryKeepPlacesWhilePlaying(state)
                    : WaitingLine.TryRaiseWaiting(state.Queue, DateTime.UtcNow, CoordinationSettings.PriorityRaiseMinutes)))
                Save(state);
            // A person's Play held until now goes ahead of the line; their turn is taken once play mode is on.
            if (TryStartHeldPlay(state))
                return;
            // A person pressed Play: their play is a turn like any other, so the line waits behind it. Play mode ending
            // calls the next in line (EndTurnAfterPlayMode); if that end was missed, the line moves on here.
            // A run of the lock's own still playing after its lock lapsed or was cleared ends now: play mode that outlives
            // it is still the run's, not a person's.
            if (EditorApplication.isPlaying && s_Run is { IsDone: false } orphan && !(state.IsHeld && !state.Holder.IsReserved && state.Holder.Place.Is(orphan.Owner, orphan.Purpose)))
            {
                Debug.LogWarning($"{k_Marker} '{orphan.Owner}' run lost the lock while still in play mode (it lapsed or was cleared); ending it.");
                EndRunEarly(orphan);
            }
            // An agent's play session that nothing can end any more (its run cut off by a script reload, or its lock gone)
            // ends here; only play mode that no agent started is a person's.
            bool isEndingOrphan = TryEndOrphanedPlay(state);
            if (EditorApplication.isPlaying && s_Run == null && !isEndingOrphan && PlayOwner.Length == 0 && TryTakeTurnByHand(state))
                Save(state);
            else if (!isPlaying && state.IsHeld && state.Holder.IsByHand)
            {
                Free(state, "the person stopped playing");
                Save(state);
            }
            if (state.IsHeld && state.Holder.IsByHand && TryKeepPlacesWhilePlaying(state))
                Save(state);
            if (!isPlaying && TryAskForScripts(state))
                Save(state);
            if (TryStartNext(state))
                return;
            NoteRefreshWaiting(state);
            // Called while something holds play mode back (unsaved scenes, scripts that don't compile or have to be
            // imported first): the turn is held open until it's settled, not lost.
            bool isCalled = !isPlaying && state.IsHeld && state.Holder.IsReserved;
            string holdWhy = null;
            bool canStart = isCalled && CanGo(state, state.Holder.Place, out holdWhy);
            NoteHold(state, holdWhy);
            if (isCalled && !canStart && (state.Holder.Expires - DateTime.UtcNow).TotalSeconds < TurnGraceSeconds * 0.5)
            {
                state.Holder.ExpiresUtcTicks = DateTime.UtcNow.AddSeconds(TurnGraceSeconds).Ticks;
                Save(state);
            }
            if (s_Run == null && canStart && s_QueuedRuns.TryGetValue((state.Holder.Owner, state.Holder.Purpose), out var queued))
            {
                // Out of the queue only once it has the lock: a failed start stays queued for the next try.
                if (TryAcquire(queued.Turn, out _, queued.TimeoutSeconds, false))
                {
                    s_QueuedRuns.Remove((queued.Owner, queued.Purpose));
                    NoteQueuedRuns();
                    Debug.Log($"{k_Marker} Starting '{queued.Owner}' queued run '{queued.Purpose}'.");
                    Start(queued);
                }
            }

            // Test runs: a queued one starts on its owner's turn; a running one whose lock lapsed or was cleared is over.
            if (canStart)
                StartQueuedTests(state);
            AdvanceTests();
            // Read afresh: what started or finished just above changed who has the lock.
            state = Load();
            DropLapsedTests(state);

            UpdateToolbar(state);
        }

        // A person in play mode without the lock takes the turn. A turn called but not yet taken goes back to the front
        // of the line, so it's called again first when they stop. A run of the lock's own is left alone.
        static bool TryTakeTurnByHand(State state)
        {
            if (state.IsHeld && !state.Holder.IsReserved)
                return false;
            if (state.IsHeld)
                ReturnToLine(state, state.Holder.Place);
            state.Holder = NewByHandHolder();
            Debug.Log($"{k_Marker} A person pressed Play: it's their turn. {state.Queue.Count} waiting; the line moves on by itself when they stop.");
            return true;
        }

        static Holder NewByHandHolder()
        {
            var now = DateTime.UtcNow;
            return new Holder
            {
                Owner = ByHandOwner,
                Purpose = "Play pressed by hand",
                AcquiredUtcTicks = now.Ticks,
                ExpiresUtcTicks = now.AddHours(k_ByHandHours).Ticks,
                IsByHand = true
            };
        }

        // Nobody loses their place while a person plays, however long they play.
        static bool TryKeepPlacesWhilePlaying(State state)
        {
            bool hasChanged = false;
            foreach (var waiter in state.Queue)
                hasChanged |= TryKeepPlace(waiter);
            return hasChanged;
        }

        // A queued run (TryRun or TryRunTests) or refresh starts by itself on its turn, however long that takes, so its place
        // doesn't lapse. A run can also lose its place without starting (its lock cleared just as it was called): it's put
        // back in line.
        static bool TryKeepWaitingInLine(State state)
        {
            bool hasChanged = false;
            foreach (var queued in s_QueuedRuns.Values)
                hasChanged |= TryKeepInLine(state, queued.Turn);
            foreach (var request in QueuedTests().Items)
                hasChanged |= TryKeepInLine(state, request.Turn);
            foreach (var waiter in state.Queue)
                hasChanged |= waiter.Kind == TurnKind.Refresh && TryKeepPlace(waiter);
            return hasChanged;
        }

        static bool TryKeepInLine(State state, Waiter turn)
        {
            if (state.IsHeld && state.Holder.Place.Is(turn.Owner, turn.Purpose))
                return false;
            var waiter = WaitingLine.Find(state.Queue, turn.Owner, turn.Purpose);
            if (waiter != null)
                return TryKeepPlace(waiter);
            TryKeepPlace(turn);
            WaitingLine.Add(state.Queue, turn);
            Debug.Log($"{k_Marker} '{turn.Owner}' had a queued run ('{turn.Purpose}') but no place in line; put back in line.");
            return true;
        }

        static bool TryKeepPlace(Waiter waiter)
        {
            var now = DateTime.UtcNow;
            if (waiter.ExpiresUtcTicks >= now.AddSeconds(QueueTimeoutSeconds * 0.5).Ticks)
                return false;
            waiter.ExpiresUtcTicks = now.AddSeconds(QueueTimeoutSeconds).Ticks;
            return true;
        }

        sealed class ActiveRun
        {
            public readonly Waiter Turn;
            public readonly Func<int, bool> Tick;
            public readonly int MaxFrames;
            public readonly Action<bool> Finished;
            public readonly float TimeoutSeconds;
            public int Frame;
            /// <summary>Unity's frame count at the last tick, or -1 before the first.</summary>
            public int LastFrameCount = -1;
            public bool IsDone;
            public bool HasCompleted;
            public DateTime DeadlineUtc;

            public string Owner => Turn.Owner;
            public string Purpose => Turn.Purpose;

            public ActiveRun(Waiter turn, Func<int, bool> tick, int maxFrames, Action<bool> finished, float timeoutSeconds)
            {
                Turn = turn;
                Tick = tick;
                MaxFrames = Mathf.Max(1, maxFrames);
                Finished = finished;
                TimeoutSeconds = timeoutSeconds;
            }
        }
    }
}
