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
    // The same button's Play is held back, in edit mode, while something has to be settled first (PlayModeLock.Waits.cs).
    public static partial class PlayModeLock
    {
        // The play-mode controls overlay on the main toolbar (Unity's own name for it).
        const string k_PlayControlsName = "PlayMode";

        static VisualElement s_GuardedPlayControls;
        static double s_NextStopGuardSearch;
        // True from a press of Play that's held back (or cancels a held one) until the next press.
        static bool s_IsPlayPressHeld;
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
            controls.RegisterCallback<PointerDownEvent>(e => HoldBack(e, isPress: true, isRelease: false), TrickleDown.TrickleDown);
            controls.RegisterCallback<PointerUpEvent>(e => HoldBack(e, isPress: false, isRelease: true), TrickleDown.TrickleDown);
            controls.RegisterCallback<ClickEvent>(e => HoldBack(e, isPress: false, isRelease: false), TrickleDown.TrickleDown);
            s_GuardedPlayControls = controls;
        }

        // The Play/Stop button's clicks: in play mode the Stop guard's, in edit mode held while something has to be settled
        // first. Whether a press is held is decided once, as the button goes down, so its release always matches it.
        static void HoldBack(EventBase evt, bool isPress, bool isRelease)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                s_IsPlayPressHeld = false;
                HoldBackStop(evt, isRelease);
                return;
            }
            if (!IsOnPlayButton(evt.target as VisualElement))
                return;
            if (isPress)
            {
                // Scripts are looked at afresh: the last look may be a couple of seconds old.
                CheckScriptsSoon();
                s_IsPlayPressHeld = IsPlayHeld || FindPlayWait(Load()) != null;
            }
            if (!s_IsPlayPressHeld)
                return;
            evt.StopImmediatePropagation();
            if (isRelease)
                OnNextTick(ToggleHeldPlay);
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
