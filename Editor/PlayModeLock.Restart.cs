using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    public static partial class PlayModeLock
    {
        /// <summary>How long the Editor waits, after answering a restart request, before it quits: time for the shell to
        /// read the answer, which goes with the Temp folder once the Editor has quit.</summary>
        const double k_RestartQuitDelaySeconds = 1.5;

        /// <summary>
        /// Why the Editor can't be restarted now without losing someone's work, or null when it can: play mode is on, a
        /// session holds the lock (a run, a test run, the lock taken by hand), scripts are being imported or compiled, a
        /// scene has unsaved changes, or a session other than <paramref name="owner"/> is still editing. A clean quit
        /// deletes the Temp folder, and the edit claims and the line with it.
        /// </summary>
        public static string RestartBlocker(string owner)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return "play mode is on";
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || SharedRefresh.IsRefreshing)
                return "scripts are being imported or compiled";
            var state = Load();
            if (state.IsHeld)
                return $"'{state.Holder.Owner}' holds the play-mode lock ({state.Holder.Purpose})";
            if (HasUnsavedScenes(out string unsaved))
                return unsaved;
            var editing = EditClaims.Read()
                .Where(c => !c.IsStale && !string.Equals(c.Owner, owner, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Owner).Distinct().ToList();
            return editing.Count > 0 ? "still editing (a fresh edit claim): " + string.Join(", ", editing) : null;
        }

        // Restart requests from shells (unity-recovery.ps1 restart). The request file holds the asking session's name.
        // Answered in "<request>-answer": "quitting", or "refused: <why>". On "quitting" the Editor quits normally a
        // moment later, and the script starts it again with the arguments it was started with (EditorLaunch).
        static void HandleRestartRequests()
        {
            if (!Directory.Exists(StopRequestFolder))
                return;
            foreach (string path in Directory.GetFiles(StopRequestFolder, "*.restart"))
            {
                StateFile.TryRead(path, out string text);
                StateFile.TryDelete(path);
                string owner = string.IsNullOrWhiteSpace(text) ? Path.GetFileNameWithoutExtension(path) : text.Trim();
                string answer = path + "-answer";
                string why = RestartBlocker(owner);
                if (why != null)
                {
                    StateFile.TryWrite(answer, "refused: " + why);
                    Debug.Log($"{k_Marker} '{owner}' asked to restart the Editor; refused: {why}.");
                    continue;
                }
                QuitForRestart(owner, answer);
                return;
            }
        }

        static void QuitForRestart(string owner, string answerPath)
        {
            var dropped = Load().Queue.Select(w => $"{w.Owner} ({w.Purpose})").ToList();
            EditorLaunch.MarkRestarting(owner);
            string detail = dropped.Count == 0 ? "nothing in line" : "dropped from the line: " + string.Join("; ", dropped);
            EventLog.Write("editor.restart", owner, detail);
            AgentMessages.Send(owner, "*",
                $"{owner} is restarting the Editor; it starts again with the arguments it was started with. Queued runs, test runs and refreshes are dropped ({detail}): " +
                "queue them again once the recovery script's status reads running.");
            Debug.LogWarning($"{k_Marker} '{owner}' is restarting the Editor ({detail}).");
            StateFile.TryWrite(answerPath, "quitting");

            double at = EditorApplication.timeSinceStartup + k_RestartQuitDelaySeconds;
            EditorApplication.CallbackFunction quit = null;
            quit = () =>
            {
                if (EditorApplication.timeSinceStartup < at)
                    return;
                EditorApplication.update -= quit;
                // File > Exit quits the way a person does: quitting callbacks, settings and assets saved.
                if (!EditorApplication.ExecuteMenuItem("File/Exit"))
                {
                    EditorLaunch.MarkQuitCleanly();
                    EditorApplication.Exit(0);
                }
            };
            EditorApplication.update += quit;
        }
    }
}
