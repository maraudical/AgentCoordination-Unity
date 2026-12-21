using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Tells every session driving this Editor whether the scripts compile and, when they don't, whose files the
    /// errors are in, so a session that didn't cause an error waits (or asks) instead of editing someone else's
    /// half-finished change. Unity loads no new scripts and refuses to enter play mode while any error stands, so one
    /// session's broken file stalls everyone until it's fixed.
    /// </summary>
    /// <remarks>
    /// <para>After every script compile this writes two files:</para>
    /// <list type="bullet">
    /// <item><c>Temp/CompileStatus.state</c>: one line, <c>ok</c> or <c>failed: owner, owner</c>. To wait for a clean
    /// build from a shell: <c>until grep -qx ok Temp/CompileStatus.state; do sleep 5; done</c>.</item>
    /// <item><c>Temp/CompileStatus.json</c>: each error with its file, line, message and the session that claims the
    /// file.</item>
    /// </list>
    /// <para>Edit claims (<see cref="EditClaims"/>): a session about to change files writes their project-relative paths,
    /// folders or patterns, one per line, to <c>Temp/EditClaims/&lt;owner&gt;.claim</c>, rewrites it as the change grows,
    /// and deletes it once its change compiles. A claim not written for <see cref="ClaimLifetimeMinutes"/> is stale: it
    /// still names the owner but is marked stale, so others know they can ask the user about it.</para>
    /// </remarks>
    [NoAutoStaticsCleanup]
    public static partial class CompileStatus
    {
        /// <summary>One compile error and who it belongs to.</summary>
        [Serializable]
        public sealed class Error
        {
            public string File;
            public int Line;
            public string Message;
            /// <summary>The session claiming the file, or empty when nobody does.</summary>
            public string ClaimedBy;
            /// <summary>True when that claim hasn't been written for <see cref="ClaimLifetimeMinutes"/>.</summary>
            public bool IsClaimStale;
        }

        [Serializable]
        sealed class Report
        {
            public bool HasFailed;
            public string FinishedLocal;
            public List<string> Owners = new List<string>();
            public List<Error> Errors = new List<Error>();
        }

        public const string StatePath = "Temp/CompileStatus.state";
        public const string ReportPath = "Temp/CompileStatus.json";
        /// <summary>Where edit claims are kept: <see cref="EditClaims.Folder"/>.</summary>
        public const string ClaimsDirectory = EditClaims.Folder;
        public const string ClaimExtension = EditClaims.Extension;
        /// <summary>A claim not written for this long is reported as stale (a setting: Preferences &gt; AI &gt; Coordination).</summary>
        public static float ClaimLifetimeMinutes => EditClaims.LifetimeMinutes;
        /// <summary>The owner named for errors in files nobody claims.</summary>
        public const string Unclaimed = "unclaimed";

        const string k_Marker = "[CompileStatus]";
        // Script compile errors gathered over one compile, assembly by assembly.
        static readonly List<CompilerMessage> s_Errors = new List<CompilerMessage>();

        /// <summary>True when the last compile failed.</summary>
        public static bool HasFailed => EditorUtility.scriptCompilationFailed;

        // The sessions whose files the last compile's errors are in; empty when nobody claims them.
        internal static List<string> FailedOwners()
        {
            var owners = new List<string>();
            if (!StateFile.TryRead(ReportPath, out string json) || string.IsNullOrWhiteSpace(json))
                return owners;
            try
            {
                foreach (var error in JsonUtility.FromJson<Report>(json).Errors)
                    if (!string.IsNullOrEmpty(error.ClaimedBy) && !owners.Contains(error.ClaimedBy))
                        owners.Add(error.ClaimedBy);
            }
            catch (ArgumentException)
            {
                // Read while it was being written: the owners are there at the next look.
            }
            return owners;
        }

        /// <summary>Listens to compiles, from each load of the scripts on. Unity calls this; don't call it.</summary>
        [OnCodeLoaded]
        public static void ListenToCompiles()
        {
            CompilationPipeline.compilationStarted -= OnCompilationStarted;
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            CompilationPipeline.assemblyCompilationFinished -= OnAssemblyFinished;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyFinished;
            CompilationPipeline.compilationFinished -= OnCompilationFinished;
            CompilationPipeline.compilationFinished += OnCompilationFinished;
            // Loading scripts means the last compile succeeded (or this is a fresh Editor).
            if (!EditorUtility.scriptCompilationFailed)
                Write(new List<CompilerMessage>());
        }

        static void OnCompilationStarted(object context) => s_Errors.Clear();

        static void OnAssemblyFinished(string assembly, CompilerMessage[] messages)
        {
            foreach (var message in messages)
                if (message.type == CompilerMessageType.Error)
                    s_Errors.Add(message);
        }

        static void OnCompilationFinished(object context)
        {
            Write(s_Errors);
            s_Errors.Clear();
            // Some errors never reach assemblyCompilationFinished (the code generation run after the compiler, UAC0031
            // say), so the compile can fail with nothing caught above. Unity's own flag is looked at once it's settled.
            s_CheckFlagUntil = EditorApplication.timeSinceStartup + k_FlagCheckSeconds;
            EditorApplication.update -= CheckFailedFlag;
            EditorApplication.update += CheckFailedFlag;
        }

        const double k_FlagCheckSeconds = 30;
        static double s_CheckFlagUntil;

        static void CheckFailedFlag()
        {
            if (EditorApplication.isCompiling)
                return;
            if (EditorUtility.scriptCompilationFailed && StateFile.TryRead(StatePath, out string state) && state.Trim() == "ok")
            {
                EditorApplication.update -= CheckFailedFlag;
                WriteUncaught();
                return;
            }
            if (EditorApplication.timeSinceStartup > s_CheckFlagUntil)
                EditorApplication.update -= CheckFailedFlag;
        }

        // The compile failed with no error caught: said so, pointing at the Console, rather than left reading ok.
        static void WriteUncaught()
        {
            var report = new Report { HasFailed = true, FinishedLocal = DateTime.Now.ToString("HH:mm:ss") };
            report.Owners.Add(Unclaimed);
            report.Errors.Add(new Error
            {
                File = string.Empty,
                Message = "The compile failed with errors that weren't reported per file (code generation, say): see the Console or Editor.log for 'error'.",
                ClaimedBy = string.Empty
            });
            StateFile.TryWrite(ReportPath, JsonUtility.ToJson(report, true));
            StateFile.TryWrite(StatePath, "failed: " + Unclaimed);
            EventLog.Write("compile.failed", string.Empty, "errors not reported per file; see the Console");
            Debug.LogWarning($"{k_Marker} Scripts don't compile, but the errors weren't reported per file: see the Console or Editor.log. Whoever changed scripts last, check yours.");
        }

        static void Write(List<CompilerMessage> errors)
        {
            var claims = EditClaims.Read();
            var report = new Report { HasFailed = errors.Count > 0, FinishedLocal = DateTime.Now.ToString("HH:mm:ss") };
            var seen = new HashSet<string>();
            foreach (var message in errors)
            {
                string file = Normalize(message.file);
                if (!seen.Add(file + ":" + message.line + ":" + message.message))
                    continue;
                var error = new Error { File = file, Line = message.line, Message = message.message, ClaimedBy = string.Empty };
                foreach (var claim in claims)
                {
                    if (!claim.Covers(file) || (!string.IsNullOrEmpty(error.ClaimedBy) && (claim.IsStale || !error.IsClaimStale)))
                        continue;
                    error.ClaimedBy = claim.Owner;
                    error.IsClaimStale = claim.IsStale;
                }
                report.Errors.Add(error);
                string owner = string.IsNullOrEmpty(error.ClaimedBy) ? Unclaimed : error.ClaimedBy + (error.IsClaimStale ? " (stale claim)" : string.Empty);
                if (!report.Owners.Contains(owner))
                    report.Owners.Add(owner);
            }

            // The report first: whoever sees the state change reads the report it goes with.
            StateFile.TryWrite(ReportPath, JsonUtility.ToJson(report, true));
            StateFile.TryWrite(StatePath, report.HasFailed ? "failed: " + string.Join(", ", report.Owners) : "ok");
            EventLog.Write(report.HasFailed ? "compile.failed" : "compile.ok", string.Empty,
                report.HasFailed ? $"{report.Errors.Count} errors, in files of {string.Join(", ", report.Owners)}" : string.Empty);

            if (report.HasFailed)
                Debug.LogWarning($"{k_Marker} Scripts don't compile ({report.Errors.Count} errors; files belong to {string.Join(", ", report.Owners)}). " +
                                 $"Sessions that don't own these files: wait for '{StatePath}' to read 'ok', or message the owner; don't edit their files.");
        }

        /// <summary>Who claimed <paramref name="path"/> (project-relative), the freshest claim first; null when nobody did.</summary>
        public static string ClaimantOf(string path) => EditClaims.ClaimantOf(path);

        static string Normalize(string path) => EditClaims.Normalize(path);
    }
}
