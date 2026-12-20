using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    // Asks a person before the toolbar's Stop button ends a run of the lock's own (an agent's TryRun or play-mode test
    // run): the same Stop / Take over / Cancel choice as the toolbar pill (see PlayModeLock.Interrupt.cs). Unity can't
    // cancel leaving play mode once it has started, so the click is held back on its way to the button and only acted on
    // once the person chooses. The Ctrl+P shortcut still stops without asking, and without a notice to the agent.
    public static partial class PlayModeLock
    {
        // The play-mode controls overlay on the main toolbar (Unity's own name for it).
        const string k_PlayControlsName = "PlayMode";

        static VisualElement s_GuardedPlayControls;
        static double s_NextStopGuardSearch;
        // Set when a person chose to stop a run, so its end is reported as theirs.
        static bool s_IsStoppedByPerson;

        // Puts the guard on the play controls, and again whenever the toolbar is rebuilt. Called from Watch.
        static void GuardStopButton()
        {
            if (s_GuardedPlayControls?.panel != null || EditorApplication.timeSinceStartup < s_NextStopGuardSearch)
                return;
            s_NextStopGuardSearch = EditorApplication.timeSinceStartup + k_ToolbarSearchSeconds;
            var controls = FindMainToolbarWindow()?.rootVisualElement.Q(k_PlayControlsName);
            if (controls == null)
                return;
            controls.RegisterCallback<PointerDownEvent>(e => HoldBackStop(e, false), TrickleDown.TrickleDown);
            controls.RegisterCallback<PointerUpEvent>(e => HoldBackStop(e, true), TrickleDown.TrickleDown);
            controls.RegisterCallback<ClickEvent>(e => HoldBackStop(e, false), TrickleDown.TrickleDown);
            s_GuardedPlayControls = controls;
        }

        // A click on Play/Stop while a run of the lock's own is in play mode goes no further; its release asks.
        static void HoldBackStop(EventBase evt, bool shouldAsk)
        {
            if (!IsLockRunPlaying() || !IsOnPlayButton(evt.target as VisualElement))
                return;
            evt.StopImmediatePropagation();
            if (shouldAsk)
                OnNextTick(AskAboutAgentRun);
        }

        // The Play/Stop toggle is the first toggle of the play controls (then Pause, then Step).
        static bool IsOnPlayButton(VisualElement target)
        {
            var playButton = s_GuardedPlayControls?.Q<EditorToolbarToggle>();
            return playButton != null && target != null && (target == playButton || playButton.Contains(target));
        }

        static bool IsLockRunPlaying() =>
            EditorApplication.isPlaying && Current is { IsReserved: false, IsByHand: false };
    }
}
