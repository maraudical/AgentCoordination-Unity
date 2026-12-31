using System;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// The Agent Coordination settings (Preferences &gt; AI &gt; Coordination), for this project and this user. They're
    /// saved as text in <see cref="AssetPath"/>, so agents can read them from a shell even while the Editor is down, e.g.
    /// <c>grep -q 'm_RecoverFromCrashes: 1' UserSettings/AgentCoordination.asset</c>.
    /// </summary>
    [FilePath(AssetPath, FilePathAttribute.Location.ProjectFolder)]
    public sealed class CoordinationSettings : ScriptableSingleton<CoordinationSettings>
    {
        /// <summary>Where the settings are kept, relative to the project folder.</summary>
        public const string AssetPath = "UserSettings/AgentCoordination.asset";

        [SerializeField] bool m_RecoverFromCrashes;
        [SerializeField] bool m_SuggestBestSettings = true;
        [SerializeField] bool m_NotifyWhenPlayStarts = true;
        [SerializeField] bool m_SaveScenesForRuns = true;
        // The Editor's power throttling picked on the settings page (an EditorPower.Throttling name), applied each time the
        // Editor starts; empty until someone picks one, leaving it to the system.
        [SerializeField] string m_EditorThrottling = string.Empty;
        [SerializeField] float m_LockTimeoutSeconds = 600f;
        [SerializeField] float m_TestTimeoutSeconds = 1800f;
        [SerializeField] float m_TurnGraceSeconds = 120f;
        [SerializeField] float m_QueueTimeoutSeconds = 3600f;
        [SerializeField] float m_PriorityRaiseMinutes = 15f;
        [SerializeField] float m_EditClaimLifetimeMinutes = 20f;
        [SerializeField] float m_RecoveryClaimLifetimeMinutes = 20f;
        [SerializeField] float m_EditorHangSeconds = 90f;
        [SerializeField] float m_EditorBusySeconds = 600f;

        /// <summary>
        /// When on, agents that find the Editor has crashed recover it: the first to notice works out why from the logs,
        /// tells the session whose work caused it, fixes the cause and starts the Editor again, for as long as it keeps
        /// crashing (see Recovery~/unity-recovery.ps1). Off by default: agents then tell the person and wait.
        /// </summary>
        public static bool RecoverFromCrashes
        {
            get => instance.m_RecoverFromCrashes;
            set => Set(ref instance.m_RecoverFromCrashes, value);
        }

        /// <summary>
        /// When on, a person's Play that waited (held while scripts settle, or Play next after an agent's run) asks for
        /// their attention as it starts, if the Editor isn't the app in front: a system notification, and the taskbar
        /// button flashing (Windows) or the Dock icon bouncing (macOS). On by default.
        /// </summary>
        public static bool NotifyWhenPlayStarts
        {
            get => instance.m_NotifyWhenPlayStarts;
            set => Set(ref instance.m_NotifyWhenPlayStarts, value);
        }

        /// <summary>
        /// When on, a run, test run or turn in line that waits only because an open scene has unsaved changes gets those
        /// scenes saved by the play-mode lock, whoever made the changes, as its turn comes, rather than waiting for them to
        /// be saved. Untitled scenes are never saved. On by default.
        /// </summary>
        public static bool SaveScenesForRuns
        {
            get => instance.m_SaveScenesForRuns;
            set => Set(ref instance.m_SaveScenesForRuns, value);
        }

        /// <summary>
        /// When on, an agent that finds the Editor's settings for agents aren't all at their best values asks the person once
        /// whether to apply them (<see cref="EditorPower.ShouldSuggestBestSettings"/>). Agents turn it off when the person
        /// says they'd rather keep their own. Not shown on the settings page: only agents read and set it.
        /// </summary>
        public static bool SuggestBestSettings
        {
            get => instance.m_SuggestBestSettings;
            set => Set(ref instance.m_SuggestBestSettings, value);
        }

        /// <summary>
        /// The Editor's power throttling picked on the settings page, applied again each time the Editor starts (the system
        /// forgets it when the process ends), or null when nobody has picked one.
        /// </summary>
        public static EditorPower.Throttling? EditorThrottling
        {
            get => Enum.TryParse(instance.m_EditorThrottling, out EditorPower.Throttling value) ? value : null;
            set => Set(ref instance.m_EditorThrottling, value?.ToString() ?? string.Empty);
        }

        /// <summary>How long a play-mode lock lasts when the caller doesn't say (<c>TryRun</c>, <c>TryAcquire</c>), before it lapses.</summary>
        public static float LockTimeoutSeconds
        {
            get => Mathf.Max(1f, instance.m_LockTimeoutSeconds);
            set => Set(ref instance.m_LockTimeoutSeconds, value);
        }

        /// <summary>How long a test run (<c>TryRunTests</c>) may hold the lock when the caller doesn't say.</summary>
        public static float TestTimeoutSeconds
        {
            get => Mathf.Max(1f, instance.m_TestTimeoutSeconds);
            set => Set(ref instance.m_TestTimeoutSeconds, value);
        }

        /// <summary>How long the first in line has to take the lock once it's their turn.</summary>
        public static float TurnGraceSeconds
        {
            get => Mathf.Max(5f, instance.m_TurnGraceSeconds);
            set => Set(ref instance.m_TurnGraceSeconds, value);
        }

        /// <summary>How long someone may wait in line before their place lapses (not counting while a person plays).</summary>
        public static float QueueTimeoutSeconds
        {
            get => Mathf.Max(10f, instance.m_QueueTimeoutSeconds);
            set => Set(ref instance.m_QueueTimeoutSeconds, value);
        }

        /// <summary>
        /// How long something waits in line before it goes up one priority level (never to P0), so nothing waits for ever
        /// behind more urgent work. 0: never.
        /// </summary>
        public static float PriorityRaiseMinutes
        {
            get => Mathf.Max(0f, instance.m_PriorityRaiseMinutes);
            set => Set(ref instance.m_PriorityRaiseMinutes, value);
        }

        /// <summary>How long an edit claim (<c>Temp/EditClaims</c>) holds others' refreshes back after it was last written.</summary>
        public static float EditClaimLifetimeMinutes
        {
            get => Mathf.Max(1f, instance.m_EditClaimLifetimeMinutes);
            set => Set(ref instance.m_EditClaimLifetimeMinutes, value);
        }

        /// <summary>How long a crash-recovery claim lasts after it was last touched, before the next session can take it over.</summary>
        public static float RecoveryClaimLifetimeMinutes
        {
            get => Mathf.Max(1f, instance.m_RecoveryClaimLifetimeMinutes);
            set => Set(ref instance.m_RecoveryClaimLifetimeMinutes, value);
        }

        /// <summary>
        /// How long the Editor may go without ticking (see <see cref="EditorHeartbeat"/>), outside compiles and imports,
        /// before an agent waiting on it is told it's unresponsive: held by a dialog a person has to answer, or stalled
        /// without using the CPU. An Editor that is busy (using the CPU) is waited on up to <see cref="EditorBusySeconds"/>.
        /// </summary>
        public static float EditorHangSeconds
        {
            get => Mathf.Max(15f, instance.m_EditorHangSeconds);
            set => Set(ref instance.m_EditorHangSeconds, value);
        }

        /// <summary>
        /// How long the Editor may go without ticking while it's busy (using the CPU: a long frame in a play session, a
        /// long editor call) before an agent waiting on it is told it may be stuck in a loop that never ends.
        /// </summary>
        public static float EditorBusySeconds
        {
            get => Mathf.Max(EditorHangSeconds, instance.m_EditorBusySeconds);
            set => Set(ref instance.m_EditorBusySeconds, value);
        }

        static void Set<T>(ref T field, T value)
        {
            if (Equals(field, value))
                return;
            field = value;
            // As text, so a shell can read it.
            instance.Save(true);
        }
    }
}
