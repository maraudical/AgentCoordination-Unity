using System;
using System.IO;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Stops a call that reached the wrong Editor. With more than one Unity project open, an agent's bridge can connect
    /// to another project's Editor than the one the agent works in, and would then take that project's play-mode lock,
    /// refresh it or edit its scenes. Agents start each call with <see cref="Require"/> and the folder they work in: in
    /// any other project's Editor it throws before anything is done (it fails closed).
    /// </summary>
    public static class ProjectGuard
    {
        /// <summary>This Editor's project folder, whole, with forward slashes and no slash at the end.</summary>
        public static string ProjectPath => Normalize(Path.GetDirectoryName(Application.dataPath));

        /// <summary>
        /// True when <paramref name="projectPath"/> is this Editor's project folder (or a file or folder inside it), however
        /// it's written: either slash, a slash at the end or not, and on Windows and macOS in any letter case.
        /// </summary>
        public static bool IsThisProject(string projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
                return false;
            string given = Normalize(projectPath);
            string project = ProjectPath;
            var comparison = IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return string.Equals(given, project, comparison) || given.StartsWith(project + "/", comparison);
        }

        /// <summary>
        /// Throws <see cref="WrongProjectException"/> unless this Editor has <paramref name="projectPath"/> open. Call it
        /// first in every call you make to the Editor, with the project folder you work in.
        /// </summary>
        public static void Require(string projectPath)
        {
            if (!IsThisProject(projectPath))
                throw new WrongProjectException(projectPath, ProjectPath);
        }

        // Windows and macOS file systems ignore letter case by default; Linux's don't.
        static bool IsCaseSensitive => Application.platform == RuntimePlatform.LinuxEditor;

        static string Normalize(string path)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path.Trim().Trim('"'));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                full = path.Trim();
            }
            return full.Replace('\\', '/').TrimEnd('/');
        }
    }
}
