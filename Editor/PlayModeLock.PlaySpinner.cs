using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    // While a person's Play is held (PlayModeLock.Waits.cs), or is next after an agent's run (Play next, offered when
    // Play or Stop is pressed during one: PlayModeLock.Interrupt.cs), Unity's spinner turns where the toolbar's Play icon is, and
    // the button's tooltip says what it waits for and that pressing it again cancels. The spinner is laid over the icon,
    // which is only hidden, so whatever Unity does with its own picture meanwhile comes back as it is. Found by name
    // each time, so one left over from before a script reload is taken off too.
    public static partial class PlayModeLock
    {
        // Pixels between the Play icon's edges and the spinner drawn over it.
        const float k_SpinnerInset = 2f;

        const string k_PlaySpinnerName = "agentCoordinationPlaySpinner";

        // Called from UpdateToolbar, so twice a second and at once when Play is pressed.
        static void UpdatePlaySpinner(Wait wait)
        {
            var playButton = s_GuardedPlayControls?.panel != null ? s_GuardedPlayControls.Q<EditorToolbarToggle>() : null;
            if (playButton == null)
                return;
            var spinner = playButton.Q<Image>(k_PlaySpinnerName);
            // In edit mode while it waits on something; in play mode while it's next after an agent's run (Play next).
            bool isNext = EditorApplication.isPlayingOrWillChangePlaymode;
            bool shouldSpin = IsPlayHeld && (isNext || wait != null);
            if (!shouldSpin)
            {
                if (spinner != null)
                    RemovePlaySpinner(playButton, spinner);
                return;
            }
            var icon = playButton.Q<Image>(className: k_ToolbarIconClass);
            if (icon?.parent == null)
                return;
            if (spinner == null)
            {
                spinner = new Image { name = k_PlaySpinnerName, image = SpinnerIcon, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                // The button's own tooltip, put back once Play is no longer held.
                spinner.userData = playButton.tooltip;
                spinner.style.position = Position.Absolute;
                icon.parent.Add(spinner);
                spinner.schedule.Execute(() => spinner.image = SpinnerIcon).Every(SpinnerMilliseconds);
            }
            // Where the icon is, which the toolbar may change when it lays itself out again.
            // A little inside the Play icon's square: the spinner fills its picture more than the icon does.
            var place = icon.layout;
            spinner.style.left = place.x + k_SpinnerInset;
            spinner.style.top = place.y + k_SpinnerInset;
            spinner.style.width = Mathf.Max(0f, place.width - 2f * k_SpinnerInset);
            spinner.style.height = Mathf.Max(0f, place.height - 2f * k_SpinnerInset);
            icon.style.visibility = Visibility.Hidden;
            string tooltip = isNext
                ? $"Your Play is next: it starts once {Current?.Owner ?? "this run"}'s run ends. Press Play to cancel it, or to stop or take over the run."
                : $"Play is waiting: {wait.PillText}. It starts by itself once that's done; press Play again to cancel.";
            if (playButton.tooltip != tooltip)
                playButton.tooltip = tooltip;
        }

        static void RemovePlaySpinner(VisualElement playButton, Image spinner)
        {
            playButton.tooltip = spinner.userData as string ?? string.Empty;
            spinner.RemoveFromHierarchy();
            playButton.Query<Image>(className: k_ToolbarIconClass).ForEach(i => i.style.visibility = StyleKeyword.Null);
        }
    }
}
