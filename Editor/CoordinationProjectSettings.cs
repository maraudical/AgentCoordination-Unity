using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// What the package keeps for the whole project, shared through version control (unlike <see cref="CoordinationSettings"/>,
    /// which is each person's own): saved as text in <see cref="AssetPath"/>.
    /// </summary>
    [FilePath(AssetPath, FilePathAttribute.Location.ProjectFolder)]
    public sealed class CoordinationProjectSettings : ScriptableSingleton<CoordinationProjectSettings>
    {
        /// <summary>Where the settings are kept, relative to the project folder.</summary>
        public const string AssetPath = "ProjectSettings/AgentCoordination.asset";

        [SerializeField] bool m_HasSetUpAgentRules;
        [SerializeField] bool m_HasSetUpPointers;
        [SerializeField] bool m_HasSetUpSkills;
        [SerializeField] bool m_HasReportedOwnRules;
        [SerializeField] bool m_EnableEditGuard = true;
        [SerializeField] bool m_EnableBridgePin = true;

        /// <summary>
        /// True once <see cref="AgentRules"/> has dealt with the project's AGENTS.md (added the rules, or found its own),
        /// so it never does it again, even after someone deletes them.
        /// </summary>
        public static bool HasSetUpAgentRules
        {
            get => instance.m_HasSetUpAgentRules;
            set => Set(ref instance.m_HasSetUpAgentRules, value);
        }

        /// <summary>True once <see cref="AgentRules"/> has added its AGENTS.md import to CLAUDE.md and GEMINI.md, where there.</summary>
        public static bool HasSetUpPointers
        {
            get => instance.m_HasSetUpPointers;
            set => Set(ref instance.m_HasSetUpPointers, value);
        }

        /// <summary>True once <see cref="AgentRules"/> has put the skill in the project's skills folders.</summary>
        public static bool HasSetUpSkills
        {
            get => instance.m_HasSetUpSkills;
            set => Set(ref instance.m_HasSetUpSkills, value);
        }

        /// <summary>True once the Console has been told AGENTS.md has rules of its own, so it's said only once.</summary>
        public static bool HasReportedOwnRules
        {
            get => instance.m_HasReportedOwnRules;
            set => Set(ref instance.m_HasReportedOwnRules, value);
        }

        /// <summary>
        /// True while <see cref="EditGuard"/> keeps agents off files other sessions have claimed (on by default): it's
        /// registered as each agent tool's pre-edit hook and as the git pre-commit check.
        /// </summary>
        public static bool EnableEditGuard
        {
            get => instance.m_EnableEditGuard;
            set => Set(ref instance.m_EnableEditGuard, value);
        }

        /// <summary>
        /// True while <see cref="BridgePin"/> pins each agent tool's Unity bridge to this project's main Editor (on by
        /// default), so a Multiplayer Play Mode clone, or another project's Editor, never answers its calls.
        /// </summary>
        public static bool EnableBridgePin
        {
            get => instance.m_EnableBridgePin;
            set => Set(ref instance.m_EnableBridgePin, value);
        }

        static void Set(ref bool field, bool value)
        {
            if (field == value)
                return;
            field = value;
            instance.Save(true);
        }
    }
}
