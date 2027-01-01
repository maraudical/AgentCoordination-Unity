using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Scripting.LifecycleManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AgentCoordination
{
    /// <summary>
    /// How this Editor was started, kept in <see cref="FilePath"/> so an agent can tell from a shell, while the Editor is
    /// down, whether it crashed or a person closed it, and start it again the same way (Recovery~/unity-recovery.ps1).
    /// Written each time the scripts load and marked <c>QuitCleanly</c> when the Editor quits normally. The Hub's own
    /// arguments, which tie the run to a Hub session and carry a sign-in token, are left out, as is anything named like a
    /// secret: the Editor started again without them signs in by itself.
    /// </summary>
    public static partial class EditorLaunch
    {
        /// <summary>Where the record is kept, relative to the project folder.</summary>
        public const string FilePath = "Logs/AgentCoordination/Editor.json";
        /// <summary>Where each crash recovery keeps its logs, the state at the crash and the agent's diagnosis.</summary>
        public const string CrashReportFolder = "Logs/AgentCoordination/Crashes";

        const string k_Marker = "[AgentCoordination]";

        [Serializable]
        sealed class Record
        {
            public int ProcessId;
            // When the process started (UTC, round-trip format), so a reused process id isn't taken for this Editor.
            public string ProcessStartUtc;
            public string ExecutablePath;
            public string[] Arguments = Array.Empty<string>();
            public string ProjectPath;
            public string LogPath;
            public string UnityVersion;
            public bool QuitCleanly;
            // Set by a restart an agent asked for (unity-recovery.ps1 restart): who, and when (UTC, round-trip format).
            public string RestartBy;
            public string RestartUtc;
        }

        /// <summary>Records this Editor's start, from each load of the scripts on. Unity calls this; don't call it.</summary>
        [OnCodeLoaded]
        public static void RecordLaunch()
        {
            // Asset import workers and batch runs load these scripts too, but they aren't the Editor people work in.
            // A Multiplayer Play Mode clone isn't either: the recovery script follows the main Editor.
            if (AssetDatabase.IsAssetImportWorkerProcess() || Application.isBatchMode || CloneEditor.IsClone)
                return;
            EditorApplication.quitting -= MarkQuitCleanly;
            EditorApplication.quitting += MarkQuitCleanly;

            using var process = Process.GetCurrentProcess();
            var previous = Load();
            if (previous != null && previous.ProcessId == process.Id)
                return;
            Save(new Record
            {
                ProcessId = process.Id,
                ProcessStartUtc = process.StartTime.ToUniversalTime().ToString("o"),
                ExecutablePath = EditorApplication.applicationPath,
                Arguments = RelaunchArguments(),
                ProjectPath = Path.GetFullPath(Directory.GetCurrentDirectory()).Replace('\\', '/'),
                LogPath = Application.consoleLogPath,
                UnityVersion = Application.unityVersion
            });
            // A pause is the person's for this Editor session only: a new Editor starts with the line going.
            PlayModeLock.ClearPauses("a new Editor started");
            // The last Editor on this project ended without quitting: it crashed (or was killed).
            if (previous != null && !previous.QuitCleanly)
            {
                Debug.LogWarning($"{k_Marker} The last Editor session on this project (process {previous.ProcessId}) ended without quitting: it crashed or was killed. Crash reports: {CrashReportFolder}.");
                PlayModeLock.ClearAfterCrash();
            }
        }

        /// <summary>Notes that <paramref name="owner"/> is restarting this Editor, so its quitting isn't taken for a person
        /// closing it or a crash.</summary>
        internal static void MarkRestarting(string owner)
        {
            var record = Load();
            if (record == null)
                return;
            record.RestartBy = owner;
            record.RestartUtc = DateTime.UtcNow.ToString("o");
            Save(record);
        }

        internal static void MarkQuitCleanly()
        {
            var record = Load();
            if (record == null)
                return;
            record.QuitCleanly = true;
            Save(record);
        }

        // This Editor's arguments without the program, the Hub's own and any secret (each with its value).
        static string[] RelaunchArguments()
        {
            var args = Environment.GetCommandLineArgs();
            var kept = new List<string>(args.Length);
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (IsHubFlag(arg))
                    continue;
                if (IsHubOption(arg) || IsSecretOption(arg))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                        i++;
                    continue;
                }
                kept.Add(arg);
            }
            return kept.ToArray();
        }

        static bool IsHubFlag(string arg) =>
            arg.Equals("-useHub", StringComparison.OrdinalIgnoreCase) || arg.Equals("-hubIPC", StringComparison.OrdinalIgnoreCase);

        static bool IsHubOption(string arg) =>
            arg.Equals("-hubSessionId", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("-licensingIpc", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("-cloudEnvironment", StringComparison.OrdinalIgnoreCase);

        static bool IsSecretOption(string arg)
        {
            if (!arg.StartsWith("-", StringComparison.Ordinal))
                return false;
            string name = arg.ToLowerInvariant();
            return name.Contains("token") || name.Contains("password") || name.Contains("secret") || name.Contains("apikey")
                || name.Contains("credential");
        }

        static Record Load()
        {
            if (!StateFile.TryRead(FilePath, out string json))
                return null;
            try
            {
                return JsonUtility.FromJson<Record>(json);
            }
            catch (Exception e)
            {
                // Unreadable: kept for a look, and treated as no record (this start isn't taken for one after a crash).
                StateFile.KeepUnreadable(FilePath, e.Message);
                return null;
            }
        }

        static void Save(Record record)
        {
            StateFile.TryWrite(FilePath, JsonUtility.ToJson(record, true));
        }
    }
}
