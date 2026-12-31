using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // What a person can do to the line from the Play Mode Queue window (its menu, and each block's): stop an agent's run,
    // take play mode over from it, play next, take entries out of the line or clear it. A session whose run or entry a
    // person ends this way gets a stopped notice: it asks the person why before it queues anything again.
    public static partial class PlayModeLock
    {
        /// <summary>True while an agent's run, or play-mode test run, is in play mode: a person can stop it.</summary>
        internal static bool CanStopRun => IsLockRunPlaying() && Current != null;

        /// <summary>True while play mode is on: an agent's run, or the person's own play.</summary>
        internal static bool CanStop => CanStopRun || (EditorApplication.isPlaying && Current is { IsByHand: true });

        /// <summary>True while there's something for Stop and Clear Queue to end or take out of the line.</summary>
        internal static bool CanStopAndClear =>
            CanStop || (Current is { IsByHand: false }) || Load().Queue.Exists(w => w.Owner != ByHandOwner);


        /// <summary>True while an agent's run (not a test run) is in play mode: a person can take play mode over from it.</summary>
        internal static bool CanTakeOverRun => IsLockRunPlaying() && Current is { IsTestRun: false };

        /// <summary>True unless the person is playing already: Play next would have nothing to wait for.</summary>
        internal static bool CanPlayNext => IsPlayHeld || !EditorApplication.isPlaying || IsLockRunPlaying();

        /// <summary>True while the person's Play waits to start (Play next, or Play held while scripts settle).</summary>
        internal static bool IsPlayNextQueued => IsPlayHeld;

        /// <summary>
        /// Ends play mode: an agent's run (after asking the person, unless <paramref name="isConfirmed"/>), its session told
        /// to ask the person why; or the person's own play.
        /// </summary>
        internal static void StopByPerson(bool isConfirmed)
        {
            if (CanStopRun)
            {
                var holder = Current;
                if (isConfirmed || EditorUtility.DisplayDialog("Stop the agent's play mode?",
                        $"{WhoOf(holder.Owner)}'s run{WhatOf(holder)} ends now. The agent is told it was stopped: it stops working with play mode and waits for you to say why, or to give it the go-ahead.",
                        "Stop", "Cancel")
                    && CanStopRun && Current?.Owner == holder.Owner)
                    StopAgentRun(holder, WhatOf(holder));
                return;
            }
            if (CanStop)
                EditorApplication.ExitPlaymode();
        }

        /// <summary>Keeps play mode on as the person's own; the agent goes first in line and runs again when they stop.</summary>
        internal static void TakeOverRunByPerson()
        {
            if (CanTakeOverRun)
                TakeOverAgentRun(Current, WhatOf(Current));
        }

        /// <summary>
        /// Queues the person's Play to start as soon as whatever is going ends, ahead of the line (at once when nothing
        /// is); called again while it waits, takes it out.
        /// </summary>
        internal static void TogglePlayNextByPerson()
        {
            if (IsPlayHeld)
            {
                CancelHeldPlay();
                Debug.Log($"{k_Marker} Play next cancelled.");
            }
            else if (CanPlayNext)
            {
                IsPlayHeld = true;
                Debug.Log($"{k_Marker} Play next: your Play starts once what's going now ends, ahead of the line. Press Play again to cancel.");
            }
            UpdateToolbar(Load());
        }

        /// <summary>
        /// Ends whatever an agent is doing with play mode and empties the line. Every session taken out is told it was
        /// stopped, and to ask the person why rather than queue again.
        /// </summary>
        internal static void StopAndClearByPerson(bool isConfirmed)
        {
            if (!isConfirmed && !ConfirmStopAndClear())
                return;
            string notice = StoppedText($"A person stopped play mode and cleared the line at {DateTime.Now:HH:mm}.");
            var state = Load();
            // The person's own pauses in line go too, with nobody to tell; a pause the line is held at stays.
            if (state.Queue.RemoveAll(w => w.Kind == TurnKind.Pause) > 0)
                Save(state);
            var removed = state.Queue.FindAll(w => w.Owner != ByHandOwner && w.Kind != TurnKind.Pause);
            foreach (var waiter in removed)
                TakeOutOfLine(waiter.Owner, waiter.Purpose, notice);
            Debug.LogWarning($"{k_Marker} A person cleared the line ({removed.Count} taken out).");

            var holder = Current;
            if (holder == null)
                return;
            if (holder.IsByHand)
            {
                if (EditorApplication.isPlaying)
                    EditorApplication.ExitPlaymode();
                return;
            }
            if (IsLockRunPlaying())
            {
                StopAgentRun(holder, WhatOf(holder), notice);
                return;
            }
            // Called and not yet taken, or held in edit mode: let go of it for them.
            WriteNotice(holder.Owner, StoppedNotice, notice);
            state = Load();
            if (state.IsHeld && state.Holder.Owner == holder.Owner)
            {
                Free(state, "cleared by a person");
                Save(state);
            }
        }

        /// <summary>
        /// Takes one entry out of the line (or lets go of the turn it was called for), telling its session it was
        /// stopped.
        /// </summary>
        internal static void RemoveByPerson(Waiter waiter, bool isCalled)
        {
            string what = string.IsNullOrWhiteSpace(waiter.Purpose) ? string.Empty : $" ('{waiter.Purpose.Trim()}')";
            string notice = StoppedText($"A person took your entry{what} out of the play-mode line at {DateTime.Now:HH:mm}.");
            if (!isCalled)
            {
                TakeOutOfLine(waiter.Owner, waiter.Purpose, notice);
                return;
            }
            var state = Load();
            if (!state.IsHeld || !state.Holder.IsReserved || !state.Holder.Place.Is(waiter.Owner, waiter.Purpose))
                return;
            DropQueuedRun(waiter.Owner, waiter.Purpose);
            Free(state, "taken out by a person");
            Save(state);
            WriteNotice(waiter.Owner, StoppedNotice, notice);
        }

        // Asks before stopping and clearing, naming what it would end.
        static bool ConfirmStopAndClear()
        {
            var holder = Current;
            var queue = Load().Queue;
            int waiting = queue.Count(w => w.Owner != ByHandOwner && w.Kind != TurnKind.Pause);
            int pauses = queue.Count(w => w.Kind == TurnKind.Pause);
            var lines = new List<string>();
            if (holder is { IsByHand: false })
                lines.Add($"{WhoOf(holder.Owner)}{WhatOf(holder)} is stopped.");
            else if (holder is { IsByHand: true } && EditorApplication.isPlaying)
                lines.Add("Your play mode ends.");
            if (waiting > 0)
                lines.Add($"{waiting} {(waiting == 1 ? "entry is" : "entries are")} taken out of the line.");
            if (pauses > 0)
                lines.Add($"{pauses} {(pauses == 1 ? "pause is" : "pauses are")} taken out of the line{(IsPaused ? "; the line stays paused until you unpause" : string.Empty)}.");
            lines.Add("Every agent stopped or taken out stops working with play mode and waits for you to say why, or to give it the go-ahead.");
            return EditorUtility.DisplayDialog("Stop and clear the queue?", string.Join("\n\n", lines), "Stop and Clear", "Cancel");
        }

        // "<AI> - <session>", or the session alone when its AI isn't known.
        static string WhoOf(string owner)
        {
            var agent = AgentOf(Load(), owner, out string aiName, out _);
            return agent != null ? $"{aiName} - {owner}" : owner;
        }

        // What a stopped session is told: not to queue again, but to find out why, or say so where it can't ask.
        static string StoppedText(string what) =>
            $"{what} Stop what you're doing with play mode and don't queue anything again: ask the person in your session why it was stopped, or wait for their go-ahead. If you can't ask questions, tell them your play-mode work was stopped and leave it there.";

        static void TakeOutOfLine(string owner, string purpose, string notice)
        {
            LeaveQueue(owner, purpose);
            WriteNotice(owner, StoppedNotice, notice);
        }

        static void DropQueuedRun(string owner, string purpose)
        {
            if (s_QueuedRuns.Remove((owner, purpose)))
                NoteQueuedRuns();
            DropQueuedTests(owner, purpose);
        }

        // " (<purpose>)", or nothing when none was given.
        static string WhatOf(Holder holder) =>
            string.IsNullOrWhiteSpace(holder?.Purpose) ? string.Empty : $" ({holder.Purpose.Trim()})";
    }
}
