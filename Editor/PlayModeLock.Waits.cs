using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // What the next one in line is waiting on while nobody is using play mode, and whose doing it is, or who holds the lock
    // for something other than playing or testing: shown on top in the Play Mode Queue window, and in the toolbar pill.
    // A person's Play waits for the same things. Pressed while scripts are half-written, compiling or broken, or while an
    // agent holds the lock in edit mode (edit-mode tests, say), the click is held: play mode starts by itself once it's
    // settled, ahead of the line. Pressing Play again cancels it, and the pill offers to play at once. Unsaved scenes
    // don't hold a press of Play by themselves, but a held one doesn't start over them: Unity's dialog would then stop the
    // Editor with nobody there to answer. Only the toolbar's button is held (Ctrl+P starts play mode as ever).
    public static partial class PlayModeLock
    {
        /// <summary>What play mode is waiting on.</summary>
        public enum WaitReason
        {
            UnsavedScene,
            Compiling,
            Editing,
            Importing,
            CompileErrors,
            RunningTests,
            Holding
        }

        /// <summary>Why play mode can't start yet, and whose doing it is.</summary>
        public sealed class Wait
        {
            public readonly WaitReason Reason;
            /// <summary>The sessions it's waiting on, when that's known: whose edits, compile, errors or tests.</summary>
            public readonly IReadOnlyList<string> Owners;
            /// <summary>The reason in full.</summary>
            public readonly string Detail;
            /// <summary>When it stops holding anyone up at the latest (UTC), or null when it has no time limit.</summary>
            public readonly DateTime? EndsUtc;

            public Wait(WaitReason reason, IEnumerable<string> owners, string detail, DateTime? endsUtc = null)
            {
                EndsUtc = endsUtc;
                Reason = reason;
                Owners = (owners ?? Array.Empty<string>()).Where(o => !string.IsNullOrWhiteSpace(o) && o != ByHandOwner).Distinct().ToList();
                Detail = detail ?? string.Empty;
            }

            /// <summary>The first session it's waiting on, or null when none is known.</summary>
            public string Owner => Owners.Count > 0 ? Owners[0] : null;

            /// <summary>True while scripts are taken in: one wait to whoever waits, from the import to the end of the compile.</summary>
            public bool IsLoadingScripts => Reason is WaitReason.Compiling or WaitReason.Importing;

            /// <summary>What it's waiting for, as a heading.</summary>
            public string Title => Reason switch
            {
                WaitReason.UnsavedScene => "Waiting for a scene to be saved",
                WaitReason.Compiling => "Waiting for scripts to compile",
                WaitReason.Editing => "Waiting for script edits to finish",
                WaitReason.Importing => "Waiting for scripts to import",
                WaitReason.CompileErrors => "Waiting for compile errors to be fixed",
                WaitReason.RunningTests => "Waiting for tests to finish",
                _ => "Waiting for the lock"
            };

            /// <summary>What's being done and the session doing it, for the toolbar pill.</summary>
            public string PillText => Owner == null ? Title : $"{Action} - {Owner}{More}";

            /// <summary>" +2" when it's waiting on two more sessions than the first, else empty.</summary>
            public string More => Owners.Count > 1 ? $" +{Owners.Count - 1}" : string.Empty;

            /// <summary>What's being done, in one word. Holding is anything the lock is held for that isn't one of the others.</summary>
            public string Action => Reason switch
            {
                WaitReason.UnsavedScene => "Saving",
                WaitReason.Compiling => "Compiling",
                WaitReason.Editing => "Editing",
                WaitReason.Importing => "Importing",
                WaitReason.CompileErrors => "Fixing",
                WaitReason.RunningTests => "Testing",
                _ => "Holding"
            };
        }

        const string k_IsPlayHeldKey = "AgentCoordination.PlayModeLock.IsPlayHeld";
        const string k_WaitReasonKey = "AgentCoordination.PlayModeLock.WaitReason";
        const string k_WaitSinceKey = "AgentCoordination.PlayModeLock.WaitSince";

        /// <summary>True while a person's press of Play waits to start (kept across script reloads).</summary>
        public static bool IsPlayHeld
        {
            get => SessionState.GetBool(k_IsPlayHeldKey, false);
            private set => SessionState.SetBool(k_IsPlayHeldKey, value);
        }

        /// <summary>
        /// What the next in line (or a person's held Play) is waiting on, or who holds the lock in edit mode for something
        /// other than tests. Null when nothing holds it back, nobody is waiting, or an agent or a person is playing.
        /// </summary>
        public static Wait CurrentWait => WaitIn(Load());

        /// <summary>When the current wait's reason began.</summary>
        public static DateTime WaitingSince =>
            long.TryParse(SessionState.GetString(k_WaitSinceKey, string.Empty), out long ticks) ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.UtcNow;

        // Unity's own spinner, beside a wait that's on no session in particular: 12 pictures, WaitSpin00 to WaitSpin11.
        const int k_SpinnerFrames = 12;
        /// <summary>How often the spinner moves on (ms): once round in a bit over a second.</summary>
        internal const long SpinnerMilliseconds = 100;

        /// <summary>The spinner's picture for now; whoever shows it asks again every <see cref="SpinnerMilliseconds"/>.</summary>
        internal static Texture2D SpinnerIcon
        {
            get
            {
                int frame = (int)(EditorApplication.timeSinceStartup * 1000 / SpinnerMilliseconds) % k_SpinnerFrames;
                return EditorGUIUtility.IconContent($"WaitSpin{frame:00}").image as Texture2D;
            }
        }

        static Wait WaitIn(State state)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return null;
            if (IsPlayHeld)
                return FindPlayWait(state);
            if (state.IsHeld && !state.Holder.IsReserved)
                return state.Holder.IsTestRun ? null : FindHolderWait(state);
            // Paused, nothing in line waits on anything but the person.
            if (state.IsPaused)
                return null;
            // Scripts loading keeps everyone out, whether anyone is in line yet or not.
            if (AreScriptsLoading)
                return FindScriptWait();
            var first = state.IsHeld ? state.Holder.Place : state.Queue.Count > 0 ? state.Queue[0] : null;
            return first == null || first.Kind == TurnKind.Pause ? null : FindTurnWait(state, first);
        }

        // What an entry in line waits on, now that nothing else is going. Null when it could go.
        static Wait FindTurnWait(State state, Waiter waiter)
        {
            if (waiter.Kind == TurnKind.Refresh)
            {
                // Asking for it says the asker's own edits are done.
                var asked = RefreshOwners(state);
                var editing = EditorsOfPendingScripts().Where(o => !asked.Contains(o)).ToList();
                HasPendingScriptChanges(out string pending);
                return editing.Count == 0 ? null : EditingWait(editing, pending);
            }
            if (FindUnsavedWait() is { } unsaved)
                return unsaved;
            if (NeedsImportFirst(state, waiter.Owner, out _))
            {
                var refresh = state.Queue.Find(w => w.Kind == TurnKind.Refresh);
                HasPendingScriptChanges(out string pending);
                return (refresh == null ? null : FindTurnWait(state, refresh))
                       ?? ImportWait(refresh == null ? null : new[] { refresh.Owner }, pending);
            }
            return CompileStatus.HasFailed ? FindErrorWait() : null;
        }

        static Wait FindErrorWait() =>
            new Wait(WaitReason.CompileErrors, CompileStatus.FailedOwners(), "Play mode can't start until the scripts compile.");

        // An agent holding the lock in edit mode, for tests or anything else.
        static Wait FindHolderWait(State state) =>
            state.IsHeld && !state.Holder.IsReserved && !state.Holder.IsByHand
                ? new Wait(state.Holder.IsTestRun ? WaitReason.RunningTests : WaitReason.Holding, new[] { state.Holder.Owner }, state.Holder.Purpose, state.Holder.Expires)
                : null;

        static Wait FindUnsavedWait() =>
            HasUnsavedScenes(out string unsaved)
                ? new Wait(WaitReason.UnsavedScene, DirtySceneClaimants(), $"{unsaved}. Unity would stop on its \"Scene(s) Have Been Modified\" dialog.")
                : null;

        // What a person's Play waits on: an agent holding the lock in edit mode, then the scripts, then (only once it's
        // held, so nobody may be there when it starts) unsaved scenes.
        static Wait FindPlayWait(State state) =>
            FindHolderWait(state) ?? FindScriptWait() ?? (IsPlayHeld ? FindUnsavedWait() : null);

        // True while a refresh or compile is under way, rather than still to come.
        static bool AreScriptsLoading => EditorApplication.isCompiling || EditorApplication.isUpdating || SharedRefresh.IsRefreshing;

        // What scripts hold a person's Play back, with whose doing it is. Unlike an agent's run, their play takes in every
        // script on disk as it starts, so it waits for all of them.
        static Wait FindScriptWait()
        {
            if (AreScriptsLoading)
            {
                // Whose scripts are compiling, rather than who asked for the refresh: anyone waiting to play asks too, and a
                // compile Unity starts by itself (a person's refresh, play mode) is asked for by nobody.
                IEnumerable<string> owners = PendingOwners;
                if (!owners.Any())
                    owners = SharedRefresh.RefreshingFor;
                return EditorApplication.isCompiling
                    ? new Wait(WaitReason.Compiling, owners, "Scripts are being compiled.")
                    : new Wait(WaitReason.Importing, owners, "Files changed on disk are being imported.");
            }
            if (HasPendingScriptChanges(out string pending))
            {
                var line = SharedRefresh.Line;
                var editing = EditorsOfPendingScripts().Where(o => !line.Contains(o)).ToList();
                return editing.Count > 0
                    ? EditingWait(editing, pending)
                    : ImportWait(line, pending);
            }
            return CompileStatus.HasFailed ? FindErrorWait() : null;
        }

        // Sessions still editing scripts that have changed on disk. Worded the same whether a refresh or a person's held
        // Play is what waits, so the Play Mode Queue's block doesn't change when Play is pressed or let go.
        static Wait EditingWait(List<string> editing, string pending) =>
            new Wait(WaitReason.Editing, editing,
                string.IsNullOrEmpty(pending)
                    ? "Scripts changed on disk are imported once nobody is still editing."
                    : $"Scripts changed on disk ({pending}) are imported once nobody is still editing.",
                EditClaims.ExpiryOf(editing));

        // Changed files still to be imported, worded the same way for the same reason.
        static Wait ImportWait(IEnumerable<string> owners, string pending) =>
            new Wait(WaitReason.Importing, owners,
                string.IsNullOrEmpty(pending)
                    ? "Files changed on disk have to be imported first."
                    : $"Scripts changed on disk ({pending}) have to be imported first.");

        static IEnumerable<string> DirtySceneClaimants()
        {
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (scene.isLoaded && scene.isDirty && !string.IsNullOrEmpty(scene.path))
                    yield return EditClaims.ClaimantOf(scene.path);
            }
        }

        // Keeps when the current reason began, across script reloads (a compile ends in one). Called from UpdateToolbar.
        static void NoteWait(Wait wait)
        {
            // An import that turns into a compile is still the same wait, so its time runs on.
            string reason = wait == null ? string.Empty : (wait.IsLoadingScripts ? WaitReason.Compiling : wait.Reason).ToString();
            if (SessionState.GetString(k_WaitReasonKey, string.Empty) == reason)
                return;
            SessionState.SetString(k_WaitReasonKey, reason);
            SessionState.SetString(k_WaitSinceKey, DateTime.UtcNow.Ticks.ToString());
        }

        // A press of Play in edit mode: held when something has to be settled first, cancelled when it's held already.
        static void ToggleHeldPlay()
        {
            if (IsPlayHeld)
            {
                CancelHeldPlay();
                Debug.Log($"{k_Marker} Play cancelled; it was waiting to start.");
            }
            else
            {
                var state = Load();
                var wait = FindPlayWait(state);
                // Settled between the press and its release: nothing to wait for any more.
                if (wait == null)
                {
                    EditorApplication.EnterPlaymode();
                    return;
                }
                IsPlayHeld = true;
                Debug.Log($"{k_Marker} Play waits to start: {wait.PillText}. {wait.Detail} It starts by itself; press Play again to cancel.");
            }
            UpdateToolbar(Load());
        }

        static void CancelHeldPlay()
        {
            IsPlayHeld = false;
            SharedRefresh.LeaveLine(ByHandOwner);
        }

        // Starts a held Play once nothing is in its way, ahead of anyone in line. Called from Watch, before it starts
        // anyone else. True when play mode is starting.
        static bool TryStartHeldPlay(State state)
        {
            if (!IsPlayHeld)
                return false;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                // A person started play mode some other way (Ctrl+P, say): that's the Play they asked for. Otherwise it
                // waits on: an agent's run in play mode (Play next), or one that has let go of the lock as it leaves.
                if (state.IsHeld && state.Holder.IsByHand)
                    CancelHeldPlay();
                return false;
            }
            var wait = FindPlayWait(state);
            if (wait != null)
            {
                if (wait.Reason is WaitReason.Editing or WaitReason.Importing && !AreScriptsLoading && !SharedRefresh.Line.Contains(ByHandOwner))
                    SharedRefresh.TryRefresh(ByHandOwner, "Import what changed before a person plays", TurnPriority.P0, "A person pressed Play");
                return false;
            }
            CancelHeldPlay();
            Debug.Log($"{k_Marker} Starting the held Play.");
            if (CoordinationSettings.NotifyWhenPlayStarts)
                AttentionRequest.Request("Play mode is starting", $"The Play you pressed in {Path.GetFileName(Directory.GetCurrentDirectory())} is starting now.");
            EditorApplication.EnterPlaymode();
            return true;
        }

        // The pill clicked while something is waited on: what to do about a held Play, or else who is in line.
        static void OnWaitClicked(Wait wait)
        {
            if (!IsPlayHeld)
            {
                PlayModeQueueWindow.Open();
                return;
            }
            string who = wait.Owner == null ? string.Empty : $" ({string.Join(", ", wait.Owners)})";
            string message = $"{wait.Title}{who}.\n\n{wait.Detail}\n\nPlay starts by itself once that's done.";
            // Unity can't play over a test run, broken scripts or an import, so those can only be waited for.
            bool canPlayNow = wait.Reason is WaitReason.UnsavedScene or WaitReason.Editing or WaitReason.Importing or WaitReason.Holding && !AreScriptsLoading;
            // 0 = Keep waiting, 1 = Cancel Play, 2 = Play now.
            int choice = canPlayNow
                ? EditorUtility.DisplayDialogComplex("Play is waiting", $"{message}\n\nPlay now: {WhatPlayingNowDoes(wait.Reason)}",
                    "Keep waiting", "Cancel Play", "Play now")
                : EditorUtility.DisplayDialog("Play is waiting", message, "Keep waiting", "Cancel Play") ? 0 : 1;
            // The dialog waits for the person: Play may have started meanwhile.
            if (choice == 0 || !IsPlayHeld)
                return;
            CancelHeldPlay();
            if (choice == 2)
            {
                if (wait.Reason == WaitReason.Holding && Current is { IsReserved: false, IsTestRun: false } holder && holder.Owner == wait.Owner)
                    ForceRelease();
                EditorApplication.EnterPlaymode();
            }
            UpdateToolbar(Load());
        }

        static string WhatPlayingNowDoes(WaitReason reason) => reason switch
        {
            WaitReason.Holding => "takes the lock away from the session using it.",
            WaitReason.UnsavedScene => "Unity asks about the unsaved scene first.",
            _ => "compiles the scripts as they are, which may be half-written."
        };
    }
}
