using System;
using System.Collections.Generic;
using UnityEditor;

namespace AgentCoordination
{
    public static partial class EventLog
    {
        // The claims as last seen, one "owner\tstale\tentries" line each; in SessionState so a script reload doesn't
        // record every claim again.
        const string k_ClaimsKey = "AgentCoordination.EventLog.Claims";
        const double k_ClaimCheckSeconds = 2.0;
        static double s_NextClaimCheck;

        /// <summary>
        /// Records edit claims written, changed, gone stale and removed since the last look. Claims are files written from
        /// shells, so they're looked at every couple of seconds (the heartbeat calls this).
        /// </summary>
        public static void NoteClaims()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < s_NextClaimCheck)
                return;
            s_NextClaimCheck = now + k_ClaimCheckSeconds;

            var before = Parse(SessionState.GetString(k_ClaimsKey, null));
            var after = new Dictionary<string, (bool IsStale, string Entries)>(StringComparer.OrdinalIgnoreCase);
            foreach (var claim in EditClaims.Read())
                after[claim.Owner] = (claim.IsStale, string.Join(", ", claim.Entries));
            bool isFirstLook = before == null;
            before ??= new Dictionary<string, (bool, string)>(StringComparer.OrdinalIgnoreCase);

            if (!isFirstLook)
            {
                foreach (var pair in after)
                {
                    if (!before.TryGetValue(pair.Key, out var was))
                        Write("claim.written", pair.Key, pair.Value.Entries);
                    else if (was.Entries != pair.Value.Entries)
                        Write("claim.changed", pair.Key, pair.Value.Entries);
                    else if (!was.IsStale && pair.Value.IsStale)
                        Write("claim.stale", pair.Key, pair.Value.Entries);
                }
                foreach (var pair in before)
                {
                    if (after.ContainsKey(pair.Key))
                        continue;
                    Write("claim.removed", pair.Key, pair.Value.Entries);
                    PlayModeLock.AskForFinishedScripts(pair.Key, pair.Value.Entries.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries));
                }
            }

            var lines = new List<string>();
            foreach (var pair in after)
                lines.Add($"{pair.Key}\t{(pair.Value.IsStale ? 1 : 0)}\t{pair.Value.Entries}");
            SessionState.SetString(k_ClaimsKey, string.Join("\n", lines));
        }

        static Dictionary<string, (bool IsStale, string Entries)> Parse(string text)
        {
            if (text == null)
                return null;
            var claims = new Dictionary<string, (bool, string)>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 3)
                    claims[parts[0]] = (parts[1] == "1", parts[2]);
            }
            return claims;
        }
    }
}
