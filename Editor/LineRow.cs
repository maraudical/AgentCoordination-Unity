using System;
using System.Collections.Generic;

namespace AgentCoordination
{
    /// <summary>
    /// One entry in line, as the Play Mode Queue window shows it. While something has to be settled first, a session
    /// already called to take its turn still waits, so it's shown ahead of the queue.
    /// </summary>
    internal sealed class LineRow
    {
        public readonly PlayModeLock.Waiter Waiter;
        /// <summary>True once it's been called: it can't be moved then.</summary>
        public readonly bool IsCalled;
        /// <summary>Since when it's been waiting, or when it was called.</summary>
        public readonly DateTime SinceUtc;

        LineRow(PlayModeLock.Waiter waiter, bool isCalled, DateTime sinceUtc)
        {
            Waiter = waiter;
            IsCalled = isCalled;
            SinceUtc = sinceUtc;
        }

        public string Owner => Waiter.Owner;
        public string Purpose => Waiter.Purpose;

        /// <summary>
        /// The line in order, without the entry of the session <paramref name="wait"/> is on: that one is shown on top, and
        /// comes back in <paramref name="acting"/> (null when it isn't in line). Its other entries stay. A refresh that has
        /// started is out of the line already, so while scripts load every entry stays.
        /// </summary>
        public static List<LineRow> Build(PlayModeLock.Holder holder, IReadOnlyList<PlayModeLock.Waiter> queue, PlayModeLock.Wait wait, out LineRow acting)
        {
            var rows = new List<LineRow>();
            if (wait != null && holder is { IsReserved: true })
                rows.Add(new LineRow(holder.Place, true, holder.Acquired));
            foreach (var waiter in queue)
            {
                // A person's held Play asks for the refresh it needs: that's the Play they already see, not somebody waiting.
                if (waiter.Owner != PlayModeLock.ByHandOwner)
                    rows.Add(new LineRow(waiter, false, new DateTime(waiter.QueuedUtcTicks, DateTimeKind.Utc)));
            }
            acting = wait?.Owner == null || wait.IsLoadingScripts ? null
                : rows.Find(r => r.Owner == wait.Owner && r.Waiter.Kind == TurnKind.Refresh) ?? rows.Find(r => r.Owner == wait.Owner);
            if (acting != null)
                rows.Remove(acting);
            return rows;
        }

        /// <summary>
        /// The priority for an entry dropped between these two rows (null: nothing there). Nothing goes ahead of an entry
        /// that's been called, so right below one is the top of the line.
        /// </summary>
        public static TurnPriority PriorityBetween(LineRow above, LineRow below) =>
            WaitingLine.Between(above is { IsCalled: false } ? above.Waiter.Priority : null, below?.Waiter.Priority);
    }
}
