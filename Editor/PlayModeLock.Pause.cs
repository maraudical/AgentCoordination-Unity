using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // A person's pause: an entry in line (Pause After a block, Pause Next from the window's menu) that nothing behind it
    // passes. Once it's first in line and nobody is using play mode, the line is paused: nothing in it starts, runs, test
    // runs and recompiles alike, until the person unpauses. They can play and stop as they like meanwhile, and their own
    // Play still takes in the scripts it needs. Kept in the lock's file, so it lasts through script reloads; a new Editor
    // starts unpaused (EditorLaunch).
    public static partial class PlayModeLock
    {
        /// <summary>The owner named for a person's pause in line.</summary>
        public const string PauseOwner = "Person's pause";

        const string k_PausePurpose = "Pause";
        const string k_PausedReason = "a person paused the line; everything in it waits until they unpause (your place is kept; nothing to do meanwhile)";
        const string k_PauseAheadReason = "a pause a person put in line is ahead of it; it waits until they unpause";
        const string k_QueueSender = "Play Mode Queue";

        /// <summary>True while the line is paused: nothing in it starts until the person unpauses.</summary>
        public static bool IsPaused => Load().IsPaused;

        /// <summary>Since when the line has been paused, or null when it isn't.</summary>
        public static DateTime? PausedSinceUtc
        {
            get
            {
                var state = Load();
                return state.IsPaused ? new DateTime(state.PausedUtcTicks, DateTimeKind.Utc) : null;
            }
        }

        /// <summary>True when the first in line is a pause: whatever is going now is the last before it.</summary>
        internal static bool IsPauseNextQueued => Load().Queue is { Count: > 0 } queue && queue[0].Kind == TurnKind.Pause;

        /// <summary>True when the entry right behind <paramref name="waiter"/> is a pause.</summary>
        internal static bool IsPausedAfter(Waiter waiter)
        {
            var queue = Load().Queue;
            int index = queue.FindIndex(w => w.Is(waiter.Owner, waiter.Purpose));
            return index >= 0 && index + 1 < queue.Count && queue[index + 1].Kind == TurnKind.Pause;
        }

        /// <summary>
        /// Puts a pause right behind <paramref name="after"/>'s entry, with its priority; called again for the same one, takes
        /// that pause out. Left out, the pause goes first in line as P0 (Pause Next): the line pauses once whatever is going
        /// now ends, or at once when nothing is. While the line is paused only a pause after an entry can be added (the next
        /// pause, for once it's unpaused).
        /// </summary>
        internal static void TogglePauseAfterByPerson(Waiter after = null)
        {
            var state = Load();
            if (state.IsPaused && after == null)
                return;
            var entry = after == null ? null : WaitingLine.Find(state.Queue, after.Owner, after.Purpose);
            int index = entry == null ? -1 : state.Queue.IndexOf(entry);
            var behind = index + 1 < state.Queue.Count ? state.Queue[index + 1] : null;
            if (behind is { Kind: TurnKind.Pause })
            {
                state.Queue.Remove(behind);
                Save(state);
                Debug.Log($"{k_Marker} A person took a pause out of the line.");
                return;
            }
            var pause = NewPause(state);
            WaitingLine.AddPause(state.Queue, pause, entry);
            Save(state);
            EventLog.Write("queue.pause", PauseOwner, entry == null ? "pause next" : $"pause after {entry.Owner} ({entry.Purpose})");
            Debug.Log(entry == null
                ? $"{k_Marker} Pause next: the line pauses once what's going now ends. Unpause from the Play Mode Queue window."
                : $"{k_Marker} A pause is in line after '{entry.Owner}' ({entry.Purpose}): the line pauses once it has gone.");
            s_NextWatch = 0;
        }

        /// <summary>Takes a pause that's still waiting in line out of it.</summary>
        internal static void RemovePauseByPerson(Waiter pause)
        {
            var state = Load();
            if (state.Queue.RemoveAll(w => w.Kind == TurnKind.Pause && w.Is(pause.Owner, pause.Purpose)) == 0)
                return;
            Save(state);
            Debug.Log($"{k_Marker} A person took a pause out of the line.");
        }

        /// <summary>Lets the line go on: the first in line that can go is called within a second.</summary>
        internal static void UnpauseByPerson()
        {
            var state = Load();
            if (!state.IsPaused)
                return;
            var paused = DateTime.UtcNow - new DateTime(state.PausedUtcTicks, DateTimeKind.Utc);
            EndPause(state);
            Save(state);
            EventLog.Write("queue.unpause", PauseOwner, $"after {paused.TotalMinutes:F0} min");
            Debug.Log($"{k_Marker} Unpaused by a person after {paused.TotalMinutes:F0} min. {state.Queue.Count} waiting; the line goes on.");
        }

        /// <summary>Takes every pause away, the line's own and those waiting in it: a new Editor starts unpaused.</summary>
        internal static void ClearPauses(string why)
        {
            var state = Load();
            bool wasPaused = state.IsPaused;
            int queued = state.Queue.RemoveAll(w => w.Kind == TurnKind.Pause);
            if (!wasPaused && queued == 0)
                return;
            EndPause(state);
            Save(state);
            Debug.Log($"{k_Marker} Pauses cleared ({why}).");
        }

        static Waiter NewPause(State state)
        {
            var taken = new HashSet<string>(state.Queue.Where(w => w.Kind == TurnKind.Pause).Select(w => w.Purpose));
            int number = 1;
            while (taken.Contains($"{k_PausePurpose} {number}"))
                number++;
            long now = DateTime.UtcNow.Ticks;
            return new Waiter
            {
                Owner = PauseOwner,
                Purpose = $"{k_PausePurpose} {number}",
                Kind = TurnKind.Pause,
                PriorityReason = "Put in line by a person",
                // Only the person moves it, and it never rises by waiting or lapses.
                IsPriorityByPerson = true,
                PrioritySinceUtcTicks = now,
                QueuedUtcTicks = now,
                ExpiresUtcTicks = DateTime.MaxValue.Ticks
            };
        }

        // The pause first in line, now that nobody is using play mode and nobody called is still to go: the line pauses.
        static void StartPause(State state, Waiter pause)
        {
            state.Queue.Remove(pause);
            state.Pause = pause;
            state.PausedUtcTicks = DateTime.UtcNow.Ticks;
            Save(state);
            EventLog.Write("queue.paused", PauseOwner, $"{state.Queue.Count} waiting");
            Debug.Log($"{k_Marker} Paused: nothing in line starts until a person unpauses (Play Mode Queue window). {state.Queue.Count} waiting.");
            TellLineAboutPause(state);
        }

        static void EndPause(State state)
        {
            state.Pause = new Waiter();
            state.PausedUtcTicks = 0;
            s_NextWatch = 0;
        }

        // Every session waiting is told, so it waits on quietly rather than taking the stillness for a hang.
        static void TellLineAboutPause(State state)
        {
            string text = $"A person paused the play-mode line at {DateTime.Now:HH:mm}. Nothing in it starts (runs, test runs, recompiles) until they unpause, and your place is kept. Don't ask them to unpause and don't queue again: start your wait again and carry on with other work meanwhile.";
            foreach (string owner in WaitingOwners(state))
            {
                try
                {
                    AgentMessages.Send(k_QueueSender, owner, text);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"{k_Marker} Couldn't tell '{owner}' about the pause: {e.Message}");
                }
            }
        }

        // The sessions waiting in line, each once: not the person, nor their pauses.
        static IEnumerable<string> WaitingOwners(State state) =>
            state.Queue.Where(w => w.Kind != TurnKind.Pause && w.Owner != ByHandOwner).Select(w => w.Owner).Distinct();

        // While paused only the person's own refresh goes: the one their Play waits for.
        static bool TryStartPersonsRefresh(State state)
        {
            var refresh = state.Queue.Find(w => w.Kind == TurnKind.Refresh && w.Owner == ByHandOwner);
            if (refresh == null || !CanGo(state, refresh, out _))
                return false;
            StartRefresh(state);
            return true;
        }

        // The pill shows the pause when nothing more pressing is waited on (a person's held Play, say).
        static bool IsShowingPause(State state) => state.IsPaused && WaitIn(state) == null;

        // The pill clicked while paused: unpause, or leave it.
        static void OnPausedClicked()
        {
            if (EditorUtility.DisplayDialog("The line is paused", $"Nothing in the play-mode line starts until you unpause. {Load().Queue.Count(w => w.Kind != TurnKind.Pause)} waiting.", "Unpause", "Keep paused"))
                UnpauseByPerson();
            UpdateToolbar(Load());
        }
    }
}
