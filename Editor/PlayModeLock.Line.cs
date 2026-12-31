using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // The line: everything waiting for the Editor, runs, test runs and recompiles alike, by priority (see WaitingLine).
    // Watch picks who goes next: the first entry that can. One that can't yet (a recompile while somebody is still editing,
    // a run while a scene is unsaved) keeps its place and doesn't hold up those behind it that can.
    public static partial class PlayModeLock
    {
        /// <summary>One thing waiting in line. A session can have several, each with its own purpose.</summary>
        [Serializable]
        public sealed class Waiter
        {
            public string Owner;
            public string Purpose;
            public TurnKind Kind;
            public TurnPriority Priority = TurnPriority.P2;
            /// <summary>Why it has that priority, in the words of whoever gave it.</summary>
            public string PriorityReason = string.Empty;
            /// <summary>The priority its session asked for: asking the same again doesn't undo what it has risen to since.</summary>
            public TurnPriority AskedPriority = TurnPriority.P2;
            /// <summary>True once a person dragged it, or had their agent set it: only they change it after that.</summary>
            public bool IsPriorityByPerson;
            /// <summary>A refresh a run needs, asked for on its behalf: it doesn't say its session's own edits are done.</summary>
            public bool IsAutomatic;
            /// <summary>Since when it has had its priority, which rises after a while of waiting.</summary>
            public long PrioritySinceUtcTicks;
            public long QueuedUtcTicks;
            public long ExpiresUtcTicks;

            public bool Is(string owner, string purpose) => Owner == owner && Purpose == purpose;
        }

        const string k_DefaultPurpose = "Play mode";

        // On one line: the purpose is part of what tells a session's entries apart, and shells pass it along.
        internal static string CleanPurpose(string purpose, string otherwise = k_DefaultPurpose) =>
            string.IsNullOrWhiteSpace(purpose) ? otherwise : string.Join(" ", purpose.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

        internal static Waiter NewTurn(string owner, string purpose, TurnKind kind, TurnPriority? priority, string reason)
        {
            reason = string.IsNullOrWhiteSpace(reason) ? string.Empty : reason.Trim();
            if (priority == null)
                Debug.Log($"{k_Marker} '{owner}' didn't say how urgent '{purpose}' is, so it's P2. Pass priority: TurnPriority.P0 (everyone is blocked) to P4 (whenever), and why.");
            if (priority == TurnPriority.P0 && reason.Length == 0)
            {
                Debug.LogWarning($"{k_Marker} P0 needs a reason (what blocks everyone); '{owner}' gets P1 for '{purpose}'.");
                priority = TurnPriority.P1;
            }
            long now = DateTime.UtcNow.Ticks;
            return new Waiter
            {
                Owner = owner,
                Purpose = CleanPurpose(purpose),
                Kind = kind,
                Priority = priority ?? TurnPriority.P2,
                AskedPriority = priority ?? TurnPriority.P2,
                PriorityReason = reason,
                PrioritySinceUtcTicks = now,
                QueuedUtcTicks = now,
                ExpiresUtcTicks = now + TimeSpan.FromSeconds(QueueTimeoutSeconds).Ticks
            };
        }

        /// <summary>
        /// Changes the priority of <paramref name="owner"/>'s entry with that <paramref name="purpose"/> (null: all of
        /// theirs). Returns false when none is in line, or when a person placed it: then only they change it, so pass
        /// <paramref name="didUserAsk"/> when your user told you to. P0 needs a <paramref name="reason"/>.
        /// </summary>
        public static bool SetPriority(string owner, string purpose, TurnPriority priority, string reason, bool didUserAsk = false)
        {
            if (priority == TurnPriority.P0 && string.IsNullOrWhiteSpace(reason))
                throw new ArgumentException("P0 needs a reason: say what blocks everyone.", nameof(reason));
            var state = Load();
            string wanted = purpose == null ? null : CleanPurpose(purpose);
            bool hasChanged = false;
            foreach (var waiter in state.Queue.Where(w => w.Owner == owner && (wanted == null || w.Purpose == wanted)).ToList())
            {
                if (waiter.IsPriorityByPerson && !didUserAsk)
                {
                    Debug.LogWarning($"{k_Marker} A person gave '{waiter.Purpose}' its place in line, so it stays {waiter.Priority}.");
                    continue;
                }
                var before = waiter.Priority;
                WaitingLine.Reprioritize(state.Queue, waiter, priority);
                waiter.AskedPriority = priority;
                waiter.PriorityReason = reason?.Trim() ?? string.Empty;
                waiter.IsPriorityByPerson |= didUserAsk;
                waiter.PrioritySinceUtcTicks = DateTime.UtcNow.Ticks;
                EventLog.Write("queue.priority", owner, $"{before} to {priority}: {waiter.Purpose}{(didUserAsk ? " (the user asked)" : string.Empty)}");
                hasChanged = true;
            }
            if (hasChanged)
                Save(state);
            return hasChanged;
        }

        /// <summary>
        /// Puts an entry right before <paramref name="next"/> (null: last) with the given priority. For a person dragging it
        /// in the Play Mode Queue window: it keeps that priority until they change it.
        /// </summary>
        internal static void PlaceByPerson(Waiter dragged, TurnPriority priority, Waiter next)
        {
            var state = Load();
            // Found again: the line may have been read afresh since the window did.
            var waiter = WaitingLine.Find(state.Queue, dragged.Owner, dragged.Purpose);
            if (waiter == null)
                return;
            var before = waiter.Priority;
            WaitingLine.Place(state.Queue, waiter, priority, next == null ? null : WaitingLine.Find(state.Queue, next.Owner, next.Purpose));
            waiter.IsPriorityByPerson = true;
            waiter.PriorityReason = "Placed by hand";
            waiter.PrioritySinceUtcTicks = DateTime.UtcNow.Ticks;
            Save(state);
            EventLog.Write("queue.priority", waiter.Owner, $"{before} to {priority}: {waiter.Purpose} (dragged by a person)");
            Debug.Log($"{k_Marker} '{waiter.Owner}' ({waiter.Purpose}) is {priority} now, number {state.Queue.IndexOf(waiter) + 1} in line, by hand.");
        }

        // Puts a turn in line, or keeps the place it has. An entry of the same session and kind whose code is gone (a run a
        // compile wiped) or that never had any (a lock taken by hand) is the same turn asked for again, even when its
        // purpose is worded differently. Returns its number in line.
        static int Join(State state, Waiter turn)
        {
            var waiter = WaitingLine.Find(state.Queue, turn.Owner, turn.Purpose)
                         ?? state.Queue.Find(w => w.Owner == turn.Owner && w.Kind == turn.Kind && turn.Kind != TurnKind.Refresh && !HasCode(w));
            if (waiter == null)
            {
                waiter = turn;
                WaitingLine.Add(state.Queue, waiter);
            }
            else
            {
                waiter.Purpose = turn.Purpose;
                waiter.Kind = turn.Kind;
                waiter.IsAutomatic &= turn.IsAutomatic;
                waiter.ExpiresUtcTicks = turn.ExpiresUtcTicks;
                if (turn.AskedPriority != waiter.AskedPriority && !waiter.IsPriorityByPerson)
                {
                    waiter.AskedPriority = turn.AskedPriority;
                    waiter.PriorityReason = turn.PriorityReason;
                    waiter.PrioritySinceUtcTicks = turn.PrioritySinceUtcTicks;
                    WaitingLine.Reprioritize(state.Queue, waiter, turn.AskedPriority);
                }
            }
            // A run waits for its own session's recompile, so that one is at least as urgent.
            if (waiter.Kind != TurnKind.Refresh)
                foreach (var refresh in state.Queue.Where(w => w.Owner == waiter.Owner && w.Kind == TurnKind.Refresh && w.Priority > waiter.Priority).ToList())
                    WaitingLine.Reprioritize(state.Queue, refresh, waiter.Priority);
            return state.Queue.IndexOf(waiter) + 1;
        }

        // A run that would start by itself but whose code is gone (a script reload dropped it, and its session was told to
        // call TryRun again): calling it would only hold the line up until the call ran out.
        static bool IsAwaitingItsCode(Waiter waiter) => waiter.Kind == TurnKind.Run && !HasCode(waiter);

        // True when the Editor starts this entry by itself: its run or its tests are waiting here.
        static bool HasCode(Waiter waiter) => waiter.Kind switch
        {
            TurnKind.Run => s_QueuedRuns.ContainsKey((waiter.Owner, waiter.Purpose)),
            TurnKind.Tests => QueuedTests().Items.Exists(r => waiter.Is(r.Owner, r.Purpose)),
            TurnKind.Refresh => true,
            _ => false
        };

        // Asking to play says a session's edits are done: scripts it changed and hasn't had imported are taken in first,
        // rather than the run starting on the old ones. Only as it asks: what it edits while it waits in line is left be.
        static void AskForOwnScripts(Waiter turn)
        {
            CheckScriptsSoon();
            if (!HasPendingScriptChanges(out _) || !PendingOwners.Contains(turn.Owner))
                return;
            var state = Load();
            if (HasRefreshWaiting(state, turn.Owner))
                return;
            Join(state, NewTurn(turn.Owner, $"Import its scripts for: {turn.Purpose}", TurnKind.Refresh, turn.Priority, turn.PriorityReason));
            Save(state);
        }

        static bool HasRefreshWaiting(State state, string owner = null) =>
            state.Queue.Exists(w => w.Kind == TurnKind.Refresh && (owner == null || w.Owner == owner));

        // Whether an entry could go now, and what it's waiting on otherwise.
        static bool CanGo(State state, Waiter waiter, out string why)
        {
            if (waiter.Kind != TurnKind.Refresh)
                return !IsEntryHeldBack(state, waiter.Owner, out why);
            why = SharedRefresh.EditingHoldReason(EditorsOfPendingScripts(), RefreshOwners(state));
            return why == null;
        }

        // Who has said their edits are done by asking for a refresh: their claims don't hold it back.
        static List<string> RefreshOwners(State state) => WaitingLine.OwnersDoneEditing(state.Queue);

        // Who goes next, once the lock is free: the first in line that can. Someone called who hasn't started yet gives way
        // to something more urgent (even when that can't go yet either), or to whatever can go while they can't, and keeps
        // their place at the front of their own priority. True when a refresh was started (the state has been saved and changed since).
        static bool TryStartNext(State state)
        {
            if ((state.IsHeld && !state.Holder.IsReserved) || EditorApplication.isPlayingOrWillChangePlaymode || AreScriptsLoading)
                return false;
            if (state.IsPaused)
                return TryStartPersonsRefresh(state);
            var called = state.IsHeld ? state.Holder.Place : null;
            bool canCalledGo = called != null && !IsAwaitingItsCode(called) && CanGo(state, called, out _);
            foreach (var waiter in state.Queue)
            {
                if (canCalledGo && called.Priority <= waiter.Priority)
                    return false;
                // Nobody passes a pause: it's the person's once those ahead of it (whoever was called included) have gone.
                if (waiter.Kind == TurnKind.Pause)
                {
                    if (WaitingLine.IsPauseDue(state.Queue, called != null))
                        StartPause(state, waiter);
                    return false;
                }
                // A person's held Play goes ahead of every run, but it may be the scripts it waits for. A run whose code
                // a script reload dropped is passed over, keeping its place, until its session queues it again.
                if ((IsPlayHeld && waiter.Kind != TurnKind.Refresh) || IsAwaitingItsCode(waiter) || !CanGo(state, waiter, out _))
                    continue;
                if (waiter.Kind == TurnKind.Refresh)
                {
                    StartRefresh(state);
                    return true;
                }
                PassCallTo(state, waiter, called);
                return false;
            }
            // Nobody can go yet. Whoever is called keeps the call only while nothing waiting outranks them, so the line
            // stays in order of priority while it's held back (an entry that has risen while waiting, or one a person
            // dragged to the top, takes the call).
            if (called != null && !canCalledGo && WaitingLine.MoreUrgentThan(state.Queue, called) is { } moreUrgent)
                PassCallTo(state, moreUrgent, called);
            return false;
        }

        // Calls this entry, and puts back in line whoever was called before it.
        static void PassCallTo(State state, Waiter waiter, Waiter called)
        {
            state.Queue.Remove(waiter);
            if (called != null)
                ReturnToLine(state, called);
            Call(state, waiter);
            Save(state);
        }

        // One refresh takes in everything on disk, so it serves everyone in line for one.
        static void StartRefresh(State state)
        {
            var served = state.Queue.FindAll(w => w.Kind == TurnKind.Refresh);
            state.Queue.RemoveAll(w => w.Kind == TurnKind.Refresh);
            NoteRefreshed(state, served);
            Save(state);
            SharedRefresh.Start(served);
        }

        /// <summary>Puts a refresh in line for <see cref="SharedRefresh"/>, and starts it when it's its turn already.</summary>
        internal static void JoinForRefresh(Waiter turn)
        {
            var state = Load();
            Join(state, turn);
            Save(state);
            TryStartNext(state);
            NoteRefreshWaiting(Load());
        }

        // Says in SharedRefresh's file what the first refresh in line waits for.
        static void NoteRefreshWaiting(State state)
        {
            var refresh = state.Queue.Find(w => w.Kind == TurnKind.Refresh);
            if (refresh == null || SharedRefresh.IsRefreshing)
                return;
            string why;
            if (state.IsPaused && refresh.Owner != ByHandOwner)
                why = "a person paused the line; it refreshes by itself once they unpause";
            else if (WaitingLine.AheadOfPause(state.Queue).All(w => w != refresh))
                why = "it's behind a pause a person put in line; it refreshes by itself once they unpause";
            else if (state.IsHeld && state.Holder.IsByHand)
                why = "a person is playing by hand (scripts can't reload in play mode); it refreshes by itself when they stop";
            else if (state.IsHeld && !state.Holder.IsReserved)
                why = $"the play-mode lock is held by {state.Holder.Owner} ({state.Holder.Purpose})";
            else if (EditorApplication.isPlayingOrWillChangePlaymode)
                why = "play mode is on; it refreshes by itself when it ends";
            else if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                why = "Unity is compiling or importing";
            else if (CanGo(state, refresh, out why))
                why = $"its turn in line ({refresh.Priority}, number {state.Queue.IndexOf(refresh) + 1})";
            SharedRefresh.NoteWaiting(why);
        }

        // Something in line needs scripts taken in that nobody has asked to have imported yet: asked for on its behalf, as
        // urgent as it is. That says nothing about anybody's edits being done, so it waits for all of them.
        static bool TryAskForScripts(State state)
        {
            var first = state.IsHeld && state.Holder.IsReserved ? state.Holder.Place
                : WaitingLine.AheadOfPause(state.Queue).FirstOrDefault(w => w.Kind != TurnKind.Refresh);
            if (state.IsPaused || first == null || AreScriptsLoading || HasRefreshWaiting(state) || !HasPendingScriptChanges(out string scripts))
                return false;
            var turn = NewTurn(first.Owner, $"Import changed scripts ({scripts})", TurnKind.Refresh, first.Priority, first.PriorityReason);
            turn.IsAutomatic = true;
            Join(state, turn);
            return true;
        }

        /// <summary>
        /// A session has let go of its edit claim, so its edits are done. Scripts of its that aren't loaded yet get a refresh
        /// in line by themselves, as urgent as the most urgent thing it's waiting for, unless it has asked already.
        /// </summary>
        internal static void AskForFinishedScripts(string owner, IReadOnlyList<string> entries)
        {
            var scripts = WaitingLine.CoveredBy(entries, ChangedScripts(ImportClock.LastImportUtc, "."));
            if (scripts.Count == 0 || SharedRefresh.IsRefreshing)
                return;
            var state = Load();
            if (state.Queue.Exists(w => w.Owner == owner && w.Kind == TurnKind.Refresh && !w.IsAutomatic))
                return;
            var own = state.IsHeld && state.Holder.IsReserved && state.Holder.Owner == owner ? state.Holder.Place : state.Queue.Find(w => w.Owner == owner);
            CheckScriptsSoon();
            Join(state, NewTurn(owner, $"Recompile its changes ({Describe(scripts)})", TurnKind.Refresh, own?.Priority ?? TurnPriority.P2,
                own?.PriorityReason ?? "It finished editing"));
            Save(state);
        }

        // Calls an entry to take its turn: a queued run or test run takes it by itself within a second.
        static void Call(State state, Waiter waiter)
        {
            var now = DateTime.UtcNow;
            state.Holder = new Holder
            {
                Owner = waiter.Owner,
                Purpose = waiter.Purpose,
                Place = waiter,
                AcquiredUtcTicks = now.Ticks,
                ExpiresUtcTicks = now.AddSeconds(TurnGraceSeconds).Ticks,
                IsReserved = true
            };
            Debug.Log($"{k_Marker} Your turn, '{waiter.Owner}' ({waiter.Priority}, {waiter.Purpose}). Take the lock within {TurnGraceSeconds:F0} s. {state.Queue.Count} still waiting.");
        }

        // Lets go of the lock. Watch calls the next in line within a second, once it has looked at who can go.
        static void Free(State state, string why)
        {
            state.Holder = new Holder();
            s_NextWatch = 0;
            Debug.Log($"{k_Marker} Free ({why}). {state.Queue.Count} waiting.");
        }

        // Puts back in line, at the front of its priority, whoever was called or taken over from.
        static void ReturnToLine(State state, Waiter waiter)
        {
            var now = DateTime.UtcNow;
            state.Queue.RemoveAll(w => w.Is(waiter.Owner, waiter.Purpose));
            waiter.ExpiresUtcTicks = now.AddSeconds(QueueTimeoutSeconds).Ticks;
            WaitingLine.AddFirst(state.Queue, waiter);
        }
    }
}
