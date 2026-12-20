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

            bool isSameHolder = string.Equals(was.Owner, now.Owner, StringComparison.Ordinal);
            if (!string.IsNullOrEmpty(was.Owner) && (!isSameHolder || (!was.IsReserved && now.IsReserved)))
            {
                if (was.IsByHand)
                    EventLog.Write("play.person.ended", string.Empty);
                else if (was.IsReserved)
                {
                    if (!InLine(next, was.Owner))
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

            var beforeLine = Owners(before.Queue);
            var afterLine = Owners(next.Queue);
            for (int i = 0; i < afterLine.Count; i++)
                if (!beforeLine.Contains(afterLine[i]))
                    EventLog.Write("queue.joined", afterLine[i], $"place {i + 1}: {next.Queue[i].Purpose}");
            foreach (string owner in beforeLine)
                if (!afterLine.Contains(owner) && owner != now.Owner)
                    EventLog.Write("queue.left", owner);
            var kept = beforeLine.FindAll(afterLine.Contains);
            var keptAfter = afterLine.FindAll(beforeLine.Contains);
            if (kept.Count > 1 && !kept.SequenceEqualTo(keptAfter))
                EventLog.Write("queue.reordered", string.Empty, string.Join(", ", keptAfter));
        }

        static bool InLine(State state, string owner) => state.Queue != null && state.Queue.Exists(w => w.Owner == owner);

        static List<string> Owners(List<Waiter> queue)
        {
            var owners = new List<string>();
            if (queue != null)
                foreach (var waiter in queue)
                    owners.Add(waiter.Owner);
            return owners;
        }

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
