using System;
using System.Collections.Generic;

namespace AgentCoordination
{
    /// <summary>
    /// Who's around in this Editor: every session that holds or waits for play mode, has an edit claim, or did anything on
    /// record (<see cref="EventLog"/>) lately, with what it's doing now and when it was last seen. The Play Mode Queue
    /// window shows it under "Sessions".
    /// </summary>
    public static class AgentPresence
    {
        /// <summary>One session.</summary>
        public sealed class Session
        {
            public string Owner;
            /// <summary>What it's doing now, in a few words: "Playing", "In line, 2nd", "Editing 3 files", "Idle".</summary>
            public string State;
            /// <summary>When it last did anything on record (UTC).</summary>
            public DateTime LastActiveUtc;
            /// <summary>Its edit claim's entries (empty without a fresh claim).</summary>
            public List<string> Claims = new List<string>();
            /// <summary>True when its claim has gone stale.</summary>
            public bool IsClaimStale;
            /// <summary>Messages it hasn't read.</summary>
            public int UnreadMessages;
            /// <summary>True while it holds play mode, is called to, or is in line.</summary>
            public bool IsInPlayModeLine;
        }

        /// <summary>A session that did nothing on record for this long, and holds nothing, is left out.</summary>
        public static readonly TimeSpan IdleCutoff = TimeSpan.FromHours(2);

        /// <summary>The sessions around now: the one holding play mode first, then the line, then the rest by last activity.</summary>
        public static List<Session> Read()
        {
            var lastActivity = EventLog.LastActivity();
            return Build(PlayModeLock.Current, PlayModeLock.Queue, EditClaims.Read(), lastActivity, DateTime.UtcNow,
                AgentMessages.UnreadCount);
        }

        internal static List<Session> Build(PlayModeLock.Holder holder, IReadOnlyList<PlayModeLock.Waiter> queue,
            List<EditClaims.Claim> claims, Dictionary<string, DateTime> lastActivity, DateTime nowUtc, Func<string, int> unreadOf)
        {
            var sessions = new Dictionary<string, Session>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();

            Session Get(string owner)
            {
                if (!sessions.TryGetValue(owner, out var session))
                {
                    session = new Session { Owner = owner, State = "Idle", LastActiveUtc = DateTime.MinValue };
                    sessions[owner] = session;
                    order.Add(owner);
                }
                return session;
            }

            void Seen(Session session, DateTime timeUtc)
            {
                if (timeUtc > session.LastActiveUtc)
                    session.LastActiveUtc = timeUtc;
            }

            if (holder != null && !holder.IsByHand && !string.IsNullOrEmpty(holder.Owner))
            {
                var session = Get(holder.Owner);
                session.State = holder.IsReserved ? "Called to play" : holder.IsTestRun ? "Running tests" : "Holding play mode";
                session.IsInPlayModeLine = true;
                Seen(session, holder.Acquired);
            }
            if (queue != null)
            {
                for (int i = 0; i < queue.Count; i++)
                {
                    var session = Get(queue[i].Owner);
                    session.State = $"In line, {Ordinal(i + 1)}";
                    session.IsInPlayModeLine = true;
                    Seen(session, new DateTime(queue[i].QueuedUtcTicks, DateTimeKind.Utc));
                }
            }
            if (claims != null)
            {
                foreach (var claim in claims)
                {
                    bool isRecent = nowUtc - claim.WrittenUtc <= IdleCutoff;
                    if (claim.IsStale && !isRecent && !sessions.ContainsKey(claim.Owner))
                        continue;
                    var session = Get(claim.Owner);
                    session.Claims = claim.Entries;
                    session.IsClaimStale = claim.IsStale;
                    if (!session.IsInPlayModeLine)
                        session.State = claim.IsStale ? "Claim gone stale" : $"Editing {Count(claim.Entries.Count, "file")}";
                    Seen(session, claim.WrittenUtc);
                }
            }
            if (lastActivity != null)
            {
                foreach (var pair in lastActivity)
                {
                    if (!sessions.ContainsKey(pair.Key) && nowUtc - pair.Value > IdleCutoff)
                        continue;
                    Seen(Get(pair.Key), pair.Value);
                }
            }

            var result = new List<Session>();
            foreach (string owner in order)
            {
                var session = sessions[owner];
                session.UnreadMessages = unreadOf?.Invoke(owner) ?? 0;
                result.Add(session);
            }
            // The holder and line keep their order; everyone else after them, latest first.
            int lined = result.FindAll(s => s.IsInPlayModeLine).Count;
            var rest = result.GetRange(lined, result.Count - lined);
            rest.Sort((a, b) => b.LastActiveUtc.CompareTo(a.LastActiveUtc));
            result.RemoveRange(lined, result.Count - lined);
            result.AddRange(rest);
            return result;
        }

        /// <summary>"just now", "4m ago", "2h ago".</summary>
        public static string Ago(DateTime timeUtc, DateTime nowUtc)
        {
            if (timeUtc == DateTime.MinValue)
                return "not seen";
            var span = nowUtc - timeUtc;
            if (span.TotalSeconds < 60)
                return "just now";
            if (span.TotalMinutes < 60)
                return $"{(int)span.TotalMinutes}m ago";
            if (span.TotalHours < 48)
                return $"{(int)span.TotalHours}h ago";
            return $"{(int)span.TotalDays}d ago";
        }

        static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

        static string Ordinal(int n) => n % 100 is 11 or 12 or 13 ? n + "th" : (n % 10) switch
        {
            1 => n + "st",
            2 => n + "nd",
            3 => n + "rd",
            _ => n + "th"
        };
    }
}
