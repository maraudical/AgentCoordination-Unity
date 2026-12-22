using System;
using System.Collections.Generic;

namespace AgentCoordination
{
    // When each session's last refresh started. Asking for a refresh says a session's edits are done; once that refresh has
    // run, its claim keeps saying so until it's written again (more edits), so a claim left in place after its change has
    // loaded doesn't hold everyone's refreshes back (2026-12-22: one held two P0 fixes until it was deleted by hand).
    public static partial class PlayModeLock
    {
        // A session and when the last refresh that served it started, kept in the lock's state file.
        [Serializable]
        sealed class OwnerRefresh
        {
            public string Owner;
            public long StartedUtcTicks;
        }

        // How long a session's last refresh is remembered.
        const double k_RefreshMemoryHours = 24;

        // Notes that a refresh serving these entries starts now. The caller saves the state.
        static void NoteRefreshed(State state, IEnumerable<Waiter> served)
        {
            long now = DateTime.UtcNow.Ticks;
            long oldest = DateTime.UtcNow.AddHours(-k_RefreshMemoryHours).Ticks;
            state.Refreshed.RemoveAll(r => r.StartedUtcTicks < oldest);
            foreach (var waiter in served)
            {
                var known = state.Refreshed.Find(r => r.Owner == waiter.Owner);
                if (known == null)
                    state.Refreshed.Add(new OwnerRefresh { Owner = waiter.Owner, StartedUtcTicks = now });
                else
                    known.StartedUtcTicks = now;
            }
        }

        /// <summary>When the last refresh that served each session started (UTC), for those served in the last day.</summary>
        internal static Dictionary<string, DateTime> LastRefreshes()
        {
            var last = new Dictionary<string, DateTime>();
            foreach (var refreshed in Load().Refreshed)
                last[refreshed.Owner] = new DateTime(refreshed.StartedUtcTicks, DateTimeKind.Utc);
            return last;
        }
    }
}
