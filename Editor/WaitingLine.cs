using System;
using System.Collections.Generic;
using System.Linq;

namespace AgentCoordination
{
    /// <summary>
    /// The order of the line: by priority, and first come, first served within one. The list is always kept in that order,
    /// so its first entry is the next to go. A session can have several entries, each with its own purpose.
    /// </summary>
    static class WaitingLine
    {
        /// <summary>The entry with this owner and purpose, or null.</summary>
        public static PlayModeLock.Waiter Find(List<PlayModeLock.Waiter> line, string owner, string purpose) =>
            line.Find(w => w.Is(owner, purpose));

        /// <summary>Puts an entry in line behind everyone of its priority.</summary>
        public static void Add(List<PlayModeLock.Waiter> line, PlayModeLock.Waiter waiter)
        {
            int index = line.FindIndex(w => w.Priority > waiter.Priority);
            line.Insert(index < 0 ? line.Count : index, waiter);
        }

        /// <summary>Puts an entry in line ahead of everyone of its priority: one that was called, but couldn't go.</summary>
        public static void AddFirst(List<PlayModeLock.Waiter> line, PlayModeLock.Waiter waiter)
        {
            int index = line.FindIndex(w => w.Priority >= waiter.Priority);
            line.Insert(index < 0 ? line.Count : index, waiter);
        }

        /// <summary>Gives an entry another priority, behind everyone who has it already.</summary>
        public static void Reprioritize(List<PlayModeLock.Waiter> line, PlayModeLock.Waiter waiter, TurnPriority priority)
        {
            if (waiter.Priority == priority)
                return;
            line.Remove(waiter);
            waiter.Priority = priority;
            Add(line, waiter);
        }

        /// <summary>
        /// Puts an entry where a person dropped it: with <paramref name="priority"/>, right before <paramref name="next"/>
        /// (last when null), or as near to that as the priority allows.
        /// </summary>
        public static void Place(List<PlayModeLock.Waiter> line, PlayModeLock.Waiter waiter, TurnPriority priority, PlayModeLock.Waiter next)
        {
            line.Remove(waiter);
            waiter.Priority = priority;
            int index = next == null ? line.Count : line.IndexOf(next);
            int first = line.FindIndex(w => w.Priority >= priority);
            int last = line.FindIndex(w => w.Priority > priority);
            first = first < 0 ? line.Count : first;
            last = last < 0 ? line.Count : last;
            line.Insert(Math.Clamp(index < 0 ? line.Count : index, first, last), waiter);
        }

        /// <summary>
        /// The priority of an entry dropped between these two: P0 at the top (nothing above), P4 at the bottom (nothing
        /// below), otherwise the one halfway between, or the lower one's when there's none in between.
        /// </summary>
        public static TurnPriority Between(TurnPriority? above, TurnPriority? below)
        {
            if (above == null)
                return TurnPriority.P0;
            if (below == null)
                return TurnPriority.P4;
            return below - above > 1 ? (TurnPriority)(((int)above + (int)below) / 2) : below.Value;
        }

        /// <summary>
        /// Raises entries by one level for every <paramref name="minutes"/> they've waited at one, so nothing waits for
        /// ever behind more urgent work. Never to P0, and never one a person (or the user) placed. True when any moved.
        /// </summary>
        public static bool TryRaiseWaiting(List<PlayModeLock.Waiter> line, DateTime nowUtc, double minutes)
        {
            if (minutes <= 0)
                return false;
            bool hasChanged = false;
            foreach (var waiter in line.ToArray())
            {
                if (waiter.IsPriorityByPerson || waiter.Priority <= TurnPriority.P1
                    || nowUtc.Ticks - Math.Max(waiter.PrioritySinceUtcTicks, waiter.QueuedUtcTicks) < TimeSpan.FromMinutes(minutes).Ticks)
                    continue;
                Reprioritize(line, waiter, waiter.Priority - 1);
                waiter.PrioritySinceUtcTicks = nowUtc.Ticks;
                hasChanged = true;
            }
            return hasChanged;
        }

        /// <summary>
        /// The first entry more urgent than <paramref name="called"/> that could take its call: a run, test run or lock
        /// taken by hand (a refresh is never called, it starts by itself). Null when none outranks it.
        /// </summary>
        public static PlayModeLock.Waiter MoreUrgentThan(List<PlayModeLock.Waiter> line, PlayModeLock.Waiter called) =>
            AheadOfPause(line).FirstOrDefault(w => w.Kind != TurnKind.Refresh && w.Priority < called.Priority);

        /// <summary>The entries ahead of the first pause in line (all of them when there's none): only those can go.</summary>
        public static IEnumerable<PlayModeLock.Waiter> AheadOfPause(List<PlayModeLock.Waiter> line) =>
            line.TakeWhile(w => w.Kind != TurnKind.Pause);

        /// <summary>
        /// Puts a pause right behind <paramref name="after"/>, with its priority, ahead of whatever came behind it. Left out,
        /// it goes first in line as P0: next, once whatever is going now ends.
        /// </summary>
        public static void AddPause(List<PlayModeLock.Waiter> line, PlayModeLock.Waiter pause, PlayModeLock.Waiter after = null)
        {
            line.Remove(pause);
            if (after == null || !line.Contains(after))
            {
                pause.Priority = TurnPriority.P0;
                line.Insert(0, pause);
                return;
            }
            pause.Priority = after.Priority;
            line.Insert(line.IndexOf(after) + 1, pause);
        }

        /// <summary>True when the first entry in line is a pause, and nobody called is still to go ahead of it.</summary>
        public static bool IsPauseDue(List<PlayModeLock.Waiter> line, bool isAnyoneCalled) =>
            !isAnyoneCalled && line.Count > 0 && line[0].Kind == TurnKind.Pause;

        /// <summary>Who has said their edits are done by asking for a refresh; one asked for on a run's behalf doesn't say so.</summary>
        public static List<string> OwnersDoneEditing(List<PlayModeLock.Waiter> line) =>
            line.Where(w => w.Kind == TurnKind.Refresh && !w.IsAutomatic).Select(w => w.Owner).Distinct().ToList();

        /// <summary>Those of the changed scripts that an edit claim's entries cover.</summary>
        public static List<string> CoveredBy(IReadOnlyList<string> entries, List<string> scripts) =>
            scripts.FindAll(path => entries.Any(entry => EditClaims.Matches(entry, path)));
    }
}
