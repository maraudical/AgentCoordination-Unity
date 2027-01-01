using System;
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
    /// Rewrites <see cref="FilePath"/> about once a second from the Editor's main loop, in edit mode and play mode, so a
    /// shell can tell an Editor that stopped ticking (hung, stuck on a modal dialog, or dying) from one that is busy
    /// working. The file holds the Editor's process id; its write time is the heartbeat. Nothing is written while scripts
    /// reload, compile or import, so readers allow for those (Recovery~/unity-recovery.ps1 wait, with the
    /// "Editor unresponsive after" timing).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class EditorHeartbeat
    {
        /// <summary>Where the heartbeat is kept, relative to the project folder.</summary>
        public const string FilePath = "Temp/AgentCoordination.heartbeat";

        const double k_IntervalSeconds = 1.0;

        static double s_NextBeat;
        static bool s_HasReportedFailure;

        [OnCodeLoaded]
        public static void Start()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || Application.isBatchMode || CloneEditor.IsClone)
                return;
            EditorApplication.update -= Beat;
            EditorApplication.update += Beat;
            Beat();
        }

        static void Beat()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < s_NextBeat)
                return;
            s_NextBeat = now + k_IntervalSeconds;
            EventLog.NoteClaims();
            // Written in one step like the other state files: the recovery script reads the process ID from it, and half
            // a number would name the wrong process. A failed beat is warned about once; the next one tries again.
            using var process = Process.GetCurrentProcess();
            if (!StateFile.TryWrite(FilePath, process.Id.ToString(), shouldWarn: !s_HasReportedFailure) && !s_HasReportedFailure)
            {
                s_HasReportedFailure = true;
                Debug.LogWarning("[AgentCoordination] The heartbeat is retried every second.");
            }
        }
    }
}
