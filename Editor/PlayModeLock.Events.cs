using System;
using System.Collections.Generic;
using UnityEngine;

namespace AgentCoordination
{
    public static partial class PlayModeLock
    {
        // Records in the EventLog what a save changes: who took or let go of the lock, whose turn was called, who joined,
        // left or moved in line. Compared with the state on disk just before it's overwritten, so every path that saves
        // is covered without each one saying what it did.
        static void NoteChanges(State next)
        {
            State before = null;
            if (StateFile.TryRead(FilePath, out string json) && !string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    before = JsonUtility.FromJson<State>(json);
                }
                catch (ArgumentException)
                {
                }
            }
            before ??= new State();
            var was = before.Holder ?? new Holder();
            var now = next.Holder ?? new Holder();

            bool isSameHolder = string.Equals(was.Owner, now.Owner, StringComparison.Ordinal)
                && string.Equals(was.Purpose, now.Purpose, StringComparison.Ordinal);
            if (!string.IsNullOrEmpty(was.Owner) && (!isSameHolder || (!was.IsReserved && now.IsReserved)))
            {
                if (was.IsByHand)
                    EventLog.Write("play.person.ended", string.Empty);
                else if (was.IsReserved)
                {
                    if (WaitingLine.Find(next.Queue, was.Owner, was.Purpose) == null)
                        EventLog.Write("lock.turn.missed", was.Owner, "didn't take its turn in time");
                }
                else
                    EventLog.Write("lock.released", was.Owner, was.Purpose);
            }
            if (!string.IsNullOrEmpty(now.Owner) && (!isSameHolder || was.IsReserved != now.IsReserved))
            {
                if (now.IsByHand)
                    EventLog.Write("play.person.started", string.Empty, "pressed Play");
                else if (now.IsReserved)
                    EventLog.Write("lock.turn.called", now.Owner, now.Purpose);
                else
                    EventLog.Write(now.IsTestRun ? "lock.taken.tests" : "lock.taken", now.Owner, now.Purpose);
            }

            // A session can have several things in line: told apart by owner and purpose.
            var beforeLine = before.Queue ?? new List<Waiter>();
            var afterLine = next.Queue ?? new List<Waiter>();
            for (int i = 0; i < afterLine.Count; i++)
            {
                var joined = afterLine[i];
                if (WaitingLine.Find(beforeLine, joined.Owner, joined.Purpose) != null)
                    continue;
                string reason = string.IsNullOrEmpty(joined.PriorityReason) ? string.Empty : $" ({joined.PriorityReason})";
                EventLog.Write("queue.joined", joined.Owner, $"{joined.Priority}, place {i + 1}: {joined.Purpose}{reason}");
            }
            // A refresh leaves the line to start: SharedRefresh says so.
            foreach (var left in beforeLine)
                if (left.Kind != TurnKind.Refresh && !left.Is(now.Owner, now.Purpose) && WaitingLine.Find(afterLine, left.Owner, left.Purpose) == null)
                    EventLog.Write("queue.left", left.Owner, left.Purpose);
            var kept = Names(beforeLine.FindAll(w => WaitingLine.Find(afterLine, w.Owner, w.Purpose) != null));
            var keptAfter = Names(afterLine.FindAll(w => WaitingLine.Find(beforeLine, w.Owner, w.Purpose) != null));
            if (kept.Count > 1 && !kept.SequenceEqualTo(keptAfter))
                EventLog.Write("queue.reordered", string.Empty, string.Join(", ", keptAfter));
        }

        static List<string> Names(List<Waiter> line) => line.ConvertAll(w => $"{w.Owner} ({w.Purpose})");

        static bool SequenceEqualTo(this List<string> a, List<string> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }
    }
}
