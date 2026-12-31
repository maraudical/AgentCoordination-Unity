using System.Linq;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    // The lock's button on the main toolbar, a pill styled by PlayModeLock.Toolbar.uss beside this script. It reads
    // "Playing - <session>" (or "Testing") with the AI's icon while an AI holds the lock in play mode, and "<action> - <session>" while the
    // next in line, or a person's held Play, waits on something, or an agent holds the lock in edit mode for something
    // other than tests (PlayModeLock.Waits.cs). It's gone (display: none, taking no room) the rest of the time: lock free,
    // someone playing by hand, a turn not yet taken, or edit-mode tests.
    // Switched off in the toolbar's element picker, it stays off.
    public static partial class PlayModeLock
    {
        /// <summary>The toolbar element's path, for the toolbar's element picker.</summary>
        /// <remarks>
        /// A toolbar remembers where each path sits, so a new path is the way to move the button for everyone: Unity
        /// places a path it hasn't seen by the attribute's dock position and index (and the first lookup switches it on).
        /// </remarks>
        public const string ToolbarPath = "Agent Coordination/Agent in Play Mode";

        // PascalCase like the toolbar's other elements beside it (PlayMode, SceneSwitcherProPlus), not the camelCase this
        // project gives element names elsewhere.
        const string k_ToolbarElementName = "PlayModeLock";
        const string k_ToolbarClass = "play-mode-lock";
        // Unity's class on the picture inside the button.
        const string k_ToolbarIconClass = "unity-editor-toolbar-element__icon";
        // Unity's class on the toolbar button itself: the pill, which carries the tooltip.
        const string k_ToolbarButtonClass = "unity-toolbar-button";
        // Set once the button has been switched on for this project, so someone switching it off again is respected.
        const string k_ToolbarShownKey = "AgentCoordination.PlayModeLock.ToolbarShown";
        // The main toolbar's window type; Unity's own and not public, so it is found by name.
        const string k_MainToolbarWindowType = "MainToolbarWindow";
        const double k_ToolbarSearchSeconds = 2;

        static string s_ToolbarText;
        static VisualElement s_StyledToolbarElement;
        // True while the pill shows the spinner rather than an AI's icon.
        static bool s_IsSpinnerShown;
        static Overlay s_ToolbarOverlay;
        static double s_NextToolbarSearch;

        // The last of the left group: the index sorts it after Unity's own there (Services/AI is 12, Localization 40), so
        // it sits at the group's right end, and showing or hiding it leaves the play buttons where Unity puts them.
        [MainToolbarElement(ToolbarPath, defaultDockPosition = MainToolbarDockPosition.Left, defaultDockIndex = 100,
            ussName = k_ToolbarElementName)]
        static MainToolbarElement CreateToolbarElement()
        {
            bool isActive = TryGetToolbarText(Load(), out string text, out string tooltip, out var agent);
            s_ToolbarText = ToolbarKey(isActive, text, agent);
            var icon = agent != null ? IconOf(agent) : !isActive ? null : IsShowingPause(Load()) ? ActionIcons.Find(ActionIcons.Paused) as Texture2D : SpinnerIcon;
            var content = icon == null ? new MainToolbarContent(text, tooltip) : new MainToolbarContent(text, icon, tooltip);
            // Built hidden when it has nothing to show: the toolbar can rebuild it while the Editor is busy entering play
            // mode, long before UpdateToolbar runs again, and it would stand there as an empty pill until then.
            return new MainToolbarButton(content, OnToolbarClicked) { displayed = isActive };
        }

        // Rebuilds the button when what it shows changes, and shows or hides it. Called from Watch.
        static void UpdateToolbar(State state)
        {
            var wait = WaitIn(state);
            NoteWait(wait);
            s_IsSpinnerShown = wait is { Owner: null };
            bool isActive = TryGetToolbarText(state, out string text, out string tooltip, out var agent);
            if (ToolbarKey(isActive, text, agent) != s_ToolbarText)
                RefreshToolbar();
            FindToolbarElement();
            GuardStopButton();
            UpdatePlaySpinner(wait);
            if (s_StyledToolbarElement == null)
                return;
            // The toolbar fills an empty tooltip with its own ("AI in Play Mode", how to drag it), and may set it again
            // when it rebuilds the button, so the pill's tooltip is set here each time: the purpose, or none at all.
            var button = s_StyledToolbarElement.Q(className: k_ToolbarButtonClass);
            if (button != null && button.tooltip != tooltip)
                button.tooltip = tooltip;
            // Hidden by its inline display, which the toolbar itself sets when the button is switched on or off (a USS
            // class can't outweigh that), so only while it's switched on: switched off, it's left to the toolbar.
            if (s_ToolbarOverlay is { displayed: true })
                s_StyledToolbarElement.style.display = isActive ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // The main toolbar takes no styling of its own, so the stylesheet goes on the button's toolbar element, found by
        // its name once Unity has built it (and again whenever the toolbar is rebuilt, which makes a new one). The first
        // time, the button is also switched on: a new toolbar element starts switched off.
        static void FindToolbarElement()
        {
            if (s_StyledToolbarElement?.panel != null || EditorApplication.timeSinceStartup < s_NextToolbarSearch)
                return;
            s_NextToolbarSearch = EditorApplication.timeSinceStartup + k_ToolbarSearchSeconds;
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>($"{EditorFolder}/PlayModeLock.Toolbar.uss");
            var window = FindMainToolbarWindow();
            if (style == null || window == null || !window.TryGetOverlay(ToolbarPath, out var overlay))
                return;
            if (EditorUserSettings.GetConfigValue(k_ToolbarShownKey) != ToolbarPath)
            {
                overlay.displayed = true;
                EditorUserSettings.SetConfigValue(k_ToolbarShownKey, ToolbarPath);
            }
            var element = window.rootVisualElement.Q(k_ToolbarElementName);
            if (element == null)
                return;
            if (!element.styleSheets.Contains(style))
                element.styleSheets.Add(style);
            if (!element.ClassListContains(k_ToolbarClass))
                element.schedule.Execute(Spin).Every(SpinnerMilliseconds);
            element.AddToClassList(k_ToolbarClass);
            s_StyledToolbarElement = element;
            s_ToolbarOverlay = overlay;
        }

        static void Spin()
        {
            if (s_IsSpinnerShown && s_StyledToolbarElement?.Q<Image>(className: k_ToolbarIconClass) is { } icon)
                icon.image = SpinnerIcon;
        }

        static EditorWindow FindMainToolbarWindow()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (window.GetType().Name == k_MainToolbarWindowType)
                    return window;
            }
            return null;
        }

        // What the button shows, to rebuild it only when that changes (the skin picks the icon file, so it counts too).
        static string ToolbarKey(bool isActive, string text, Agent agent) =>
            !isActive ? string.Empty : $"{text}|{agent?.IconName}|{EditorGUIUtility.isProSkin}";

        // True while an AI holds the lock in play mode, with the button's "Playing - <session>" text, its tooltip (the run's
        // purpose, empty when none was given) and the AI, whose icon is beside the text; or while something is waited on,
        // with what's being done and whose doing it is (no AI when that isn't known).
        static bool TryGetToolbarText(State state, out string text, out string tooltip, out Agent agent)
        {
            text = tooltip = string.Empty;
            agent = null;
            if (WaitIn(state) is { } wait)
            {
                text = wait.PillText;
                if (wait.Owner != null)
                    agent = AgentOf(state, wait.Owner, out _, out _) ?? OtherAgent;
                string who = wait.Owners.Count == 0 ? string.Empty : $": {string.Join(", ", wait.Owners)}";
                tooltip = $"{wait.Title}{who}.\n{wait.Detail}\n{WhatHappensNext(state)}";
                return true;
            }
            // Paused, in edit mode and while the person plays alike, so they don't forget the line is waiting on them.
            if (IsShowingPause(state))
            {
                text = "Paused";
                tooltip = $"The play-mode line is paused: nothing in it starts until you unpause ({state.Queue.Count(w => w.Kind != TurnKind.Pause)} waiting). Click to unpause.";
                return true;
            }
            if (!state.IsHeld || state.Holder.IsReserved || !EditorApplication.isPlayingOrWillChangePlaymode)
                return false;
            agent = AgentOf(state, state.Holder.Owner, out _, out _);
            if (agent == null)
                return false;
            text = $"{(state.Holder.IsTestRun ? "Testing" : "Playing")} - {state.Holder.Owner}";
            tooltip = string.IsNullOrWhiteSpace(state.Holder.Purpose) ? string.Empty : state.Holder.Purpose.Trim();
            return true;
        }

        // Who goes once the wait is over.
        static string WhatHappensNext(State state)
        {
            if (IsPlayHeld)
                return "You pressed Play: it starts by itself after this. Press Play again to cancel.";
            if (!state.IsHeld && state.Queue.Count > 0 && state.Queue[0].Kind == TurnKind.Pause)
                return "Next: the line pauses, as you asked.";
            string next = state.IsHeld && state.Holder.IsReserved ? state.Holder.Owner : state.Queue.Count > 0 ? state.Queue[0].Owner : null;
            return next == null ? string.Empty : $"Next: {next}.";
        }

        // The same choice as the Stop button: stop the agent's run, take play mode over from it, or leave it. A lock that's
        // held without an agent's run in play mode (stuck) can only be cleared.
        static void OnToolbarClicked()
        {
            if (IsLockRunPlaying())
            {
                AskAboutAgentRun();
                return;
            }
            if (CurrentWait is { } wait)
            {
                OnWaitClicked(wait);
                return;
            }
            if (IsPaused)
            {
                OnPausedClicked();
                return;
            }
            var holder = Current;
            if (holder == null)
                return;
            if (EditorUtility.DisplayDialog("Play-mode lock", $"Held by {holder}.\n\nClear it and call the next in line? A test that's still running carries on, but others may start alongside it.", "Clear", "Keep"))
                ForceRelease();
        }

        static void RefreshToolbar()
        {
            s_ToolbarText = null;
            // The rebuilt button is a new element: look for it again at once.
            s_NextToolbarSearch = 0;
            MainToolbar.Refresh(ToolbarPath);
        }
    }
}
