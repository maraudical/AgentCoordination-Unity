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

        static void Set(ref bool field, bool value)
        {
            if (field == value)
                return;
            field = value;
            instance.Save(true);
        }
    }
}
