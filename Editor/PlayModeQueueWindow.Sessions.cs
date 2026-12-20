using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    public sealed partial class PlayModeQueueWindow
    {
        // Who's around reads the event log and the claims, so it's looked at less often than the line.
        const long k_SessionsRefreshMilliseconds = 2000;
        const int k_ClaimsShown = 3;

        VisualElement m_Sessions;
        Label m_SessionsHeader;
        Label m_SessionsEmpty;
        readonly List<SessionRow> m_SessionRows = new();

        void CreateSessionsGUI()
        {
            m_Sessions = rootVisualElement.Q("sessionsContainer");
            m_SessionsHeader = rootVisualElement.Q<Label>("sessionsHeader");
            m_SessionsEmpty = rootVisualElement.Q<Label>("sessionsEmptyLabel");
            m_SessionRows.Clear();
            // Missing while the window's .uxml is older than this script.
            if (m_Sessions == null)
                return;
            RefreshSessions();
            rootVisualElement.schedule.Execute(RefreshSessions).Every(k_SessionsRefreshMilliseconds);
        }

        // Runs on a timer, so it never throws: an error here would repeat every couple of seconds, and test runs fail on
        // any error logged while they run. A failure is warned about once and the next refresh tries again.
        void RefreshSessions()
        {
            try
            {
                ShowSessions(AgentPresence.Read());
                m_HasWarnedSessions = false;
            }
            catch (Exception e)
            {
                if (m_HasWarnedSessions)
                    return;
                m_HasWarnedSessions = true;
                Debug.LogWarning($"[AgentCoordination] Couldn't show who's around in the Play Mode Queue: {e.GetType().Name}: {e.Message}");
            }
        }

        bool m_HasWarnedSessions;

        void ShowSessions(List<AgentPresence.Session> sessions)
        {
            while (m_SessionRows.Count < sessions.Count)
            {
                var row = new SessionRow();
                m_SessionRows.Add(row);
                m_Sessions.Add(row.Root);
            }
            while (m_SessionRows.Count > sessions.Count)
            {
                m_SessionRows[^1].Root.RemoveFromHierarchy();
                m_SessionRows.RemoveAt(m_SessionRows.Count - 1);
            }
            var now = DateTime.UtcNow;
            for (int i = 0; i < sessions.Count; i++)
                m_SessionRows[i].Show(sessions[i], now);

            if (m_SessionsHeader != null)
                SetText(m_SessionsHeader, sessions.Count == 0 ? "Sessions" : $"Sessions ({sessions.Count})");
            if (m_SessionsEmpty != null)
                SetShown(m_SessionsEmpty, sessions.Count == 0);
        }

        // One session: its agent's icon, its name, what it's doing and when it was last seen, then its claims and unread
        // messages.
        sealed class SessionRow
        {
            public readonly VisualElement Root = new();
            readonly Image m_Icon = new();
            readonly Label m_Title = new();
            readonly Label m_State = new();
            readonly Label m_Detail = new();

            public SessionRow()
            {
                Root.AddToClassList("play-mode-queue__session");
                m_Icon.AddToClassList("play-mode-queue__session-icon");
                Root.Add(m_Icon);
                var text = new VisualElement();
                text.AddToClassList("play-mode-queue__session-text");
                var top = new VisualElement();
                top.AddToClassList("play-mode-queue__session-top");
                m_Title.AddToClassList("play-mode-queue__session-title");
                top.Add(m_Title);
                m_State.AddToClassList("play-mode-queue__session-state");
                top.Add(m_State);
                text.Add(top);
                m_Detail.AddToClassList("play-mode-queue__session-detail");
                text.Add(m_Detail);
                Root.Add(text);
            }

            public void Show(AgentPresence.Session session, DateTime nowUtc)
            {
                // A session that hasn't named its AI, and whose name doesn't say, shows as some AI.
                var agent = PlayModeLock.AgentOf(session.Owner) ?? PlayModeLock.OtherAgent;
                var icon = PlayModeLock.IconOf(agent);
                if (m_Icon.image != icon)
                    m_Icon.image = icon;
                SetText(m_Title, Title(agent, session.Owner), hasTooltip: true);
                SetText(m_State, $"{session.State} · {AgentPresence.Ago(session.LastActiveUtc, nowUtc)}");

                var parts = new List<string>();
                if (session.Claims.Count > 0)
                {
                    string shown = string.Join(", ", session.Claims.GetRange(0, Math.Min(k_ClaimsShown, session.Claims.Count)));
                    if (session.Claims.Count > k_ClaimsShown)
                        shown += $" (+{session.Claims.Count - k_ClaimsShown})";
                    parts.Add((session.IsClaimStale ? "Stale claim: " : "Claims: ") + shown);
                }
                if (session.UnreadMessages > 0)
                    parts.Add(session.UnreadMessages == 1 ? "1 unread message" : $"{session.UnreadMessages} unread messages");
                string detail = string.Join("  ·  ", parts);
                SetText(m_Detail, detail);
                m_Detail.tooltip = session.Claims.Count > 0 ? string.Join("\n", session.Claims) : string.Empty;
                SetShown(m_Detail, detail.Length > 0);
            }
        }
    }
}
