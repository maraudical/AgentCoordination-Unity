using System;
using System.Diagnostics;
using UnityEditor;

namespace AgentCoordination
{
    /// <summary>
    /// When the asset database last took in what was on disk: a script written after that hasn't been imported or
    /// compiled yet (see <see cref="PlayModeLock.HasPendingScriptChanges"/>). Kept in SessionState, so a script reload
    /// doesn't lose it; when the Editor has just started, its start time stands in (it imports everything as it opens).
    /// </summary>
    sealed class ImportClock : AssetPostprocessor
    {
        const string k_LastImportKey = "AgentCoordination.ImportClock.LastImport";
        const string k_RefreshStartedKey = "AgentCoordination.ImportClock.RefreshStarted";
        // A refresh noted as starting longer ago than this isn't the one that just imported.
        const double k_RefreshMatchMinutes = 10;

        /// <summary>When the last import began taking in the files (UTC).</summary>
        public static DateTime LastImportUtc
        {
            get
            {
                string value = SessionState.GetString(k_LastImportKey, string.Empty);
                if (long.TryParse(value, out long ticks))
                    return new DateTime(ticks, DateTimeKind.Utc);
                using var process = Process.GetCurrentProcess();
                return process.StartTime.ToUniversalTime();
            }
        }

        /// <summary>
        /// Notes that a full refresh is starting, right before <c>AssetDatabase.Refresh()</c>. Once it's done
        /// (<see cref="NoteRefreshDone"/>, or Unity's import callback) everything on disk as of now counts as imported: a
        /// file written while it ran may have been missed, so it counts from its start rather than its end.
        /// </summary>
        public static void NoteRefreshStarting() =>
            SessionState.SetString(k_RefreshStartedKey, DateTime.UtcNow.Ticks.ToString());

        /// <summary>A refresh noted by <see cref="NoteRefreshStarting"/> is over, whether or not it imported anything.</summary>
        public static void NoteRefreshDone()
        {
            if (long.TryParse(SessionState.GetString(k_RefreshStartedKey, string.Empty), out long started))
                MoveTo(new DateTime(started, DateTimeKind.Utc));
            SessionState.EraseString(k_RefreshStartedKey);
        }

        // Unity calls this after every import that took anything in. Only some count: a full refresh this package
        // started, or one that took in scripts (a refresh imports every changed script at once; that's how a person's
        // refresh or the one Unity makes as play mode starts is seen). A single texture imported by hand says nothing
        // about the scripts on disk, so it moves nothing.
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            var now = DateTime.UtcNow;
            if (long.TryParse(SessionState.GetString(k_RefreshStartedKey, string.Empty), out long started)
                && (now - new DateTime(started, DateTimeKind.Utc)).TotalMinutes < k_RefreshMatchMinutes)
            {
                NoteRefreshDone();
                return;
            }
            if (HasScript(imported) || HasScript(deleted) || HasScript(moved))
                MoveTo(now);
        }

        static bool HasScript(string[] paths)
        {
            foreach (string path in paths)
                if (PlayModeLock.IsScriptPath(path))
                    return true;
            return false;
        }

        static void MoveTo(DateTime utc)
        {
            if (utc > LastImportUtc)
                SessionState.SetString(k_LastImportKey, utc.Ticks.ToString());
        }
    }
}
