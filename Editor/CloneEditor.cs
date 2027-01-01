using System;
using System.IO;

namespace AgentCoordination
{
    /// <summary>
    /// Tells a Multiplayer Play Mode clone from the Editor people work in. A clone (a virtual player, or an additional
    /// Editor instance of a play mode scenario) is a second Editor on the same project: its own folder under
    /// <c>Library/VP</c>, with Assets and ProjectSettings linked to the main project's. The package keeps out of a clone's
    /// way: it doesn't watch the play-mode lock there, write agent rules or hooks, record the Editor's launch or listen to
    /// refreshes, since those belong to the main Editor. A clone still plays along with the main Editor's play mode as
    /// Multiplayer Play Mode makes it, so multiplayer tests run under the main Editor's lock as before.
    /// </summary>
    public static class CloneEditor
    {
        const string k_CloneMode = "com.unity.mppm.clone";
        static readonly bool k_IsClone = Detect();

        /// <summary>True in a Multiplayer Play Mode clone, false in the main Editor (and in asset import workers).</summary>
        public static bool IsClone => k_IsClone;

        /// <summary>
        /// In a clone, the main project's folder (with forward slashes); null in the main Editor. A clone's folder is
        /// <c>&lt;project&gt;/Library/VP/&lt;clone&gt;</c>.
        /// </summary>
        public static string MainProjectPath => IsClone ? MainProjectOf(ProjectGuard.ProjectPath) : null;

        // The project a clone folder belongs to, or null when the folder isn't one.
        internal static string MainProjectOf(string clonePath)
        {
            string path = clonePath?.Replace('\\', '/').TrimEnd('/');
            if (string.IsNullOrEmpty(path))
                return null;
            string vp = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (vp == null || !vp.EndsWith("/Library/VP", StringComparison.OrdinalIgnoreCase))
                return null;
            return vp.Substring(0, vp.Length - "/Library/VP".Length);
        }

        static bool Detect()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (string.Equals(args[i], "-editor-mode", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(args[i + 1], k_CloneMode, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
