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
    /// <para>Edit claims: a session about to change files writes their project-relative paths, one per line, to
    /// <c>Temp/EditClaims/&lt;owner&gt;.claim</c> (plain text, so it can be written from a shell), rewrites it as the
    /// change grows, and deletes it once its change compiles. A claim not written for <see cref="ClaimLifetimeMinutes"/>
    /// is stale: it still names the owner but is marked stale, so others know they can ask the user about it.</para>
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
        public const string ClaimsDirectory = "Temp/EditClaims";
        public const string ClaimExtension = ".claim";
        /// <summary>A claim not written for this long is reported as stale (a setting: Preferences &gt; AI &gt; Coordination).</summary>
        public static float ClaimLifetimeMinutes => CoordinationSettings.EditClaimLifetimeMinutes;
        /// <summary>The owner named for errors in files nobody claims.</summary>
        public const string Unclaimed = "unclaimed";

        const string k_Marker = "[CompileStatus]";
        // Script compile errors gathered over one compile, assembly by assembly.
        static readonly List<CompilerMessage> s_Errors = new List<CompilerMessage>();

        /// <summary>True when the last compile failed.</summary>
        public static bool HasFailed => EditorUtility.scriptCompilationFailed;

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
        }

        static void Write(List<CompilerMessage> errors)
        {
            var claims = ReadClaims();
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
                    if (!claim.Paths.Contains(file))
                        continue;
                    error.ClaimedBy = claim.Owner;
                    error.IsClaimStale = claim.IsStale;
                    break;
                }
                report.Errors.Add(error);
                string owner = string.IsNullOrEmpty(error.ClaimedBy) ? Unclaimed : error.ClaimedBy + (error.IsClaimStale ? " (stale claim)" : string.Empty);
                if (!report.Owners.Contains(owner))
                    report.Owners.Add(owner);
            }

            // The report first: whoever sees the state change reads the report it goes with.
            StateFile.TryWrite(ReportPath, JsonUtility.ToJson(report, true));
            StateFile.TryWrite(StatePath, report.HasFailed ? "failed: " + string.Join(", ", report.Owners) : "ok");

            if (report.HasFailed)
                Debug.LogWarning($"{k_Marker} Scripts don't compile ({report.Errors.Count} errors; files belong to {string.Join(", ", report.Owners)}). " +
                                 $"Sessions that don't own these files: wait for '{StatePath}' to read 'ok', or message the owner; don't edit their files.");
        }

        sealed class Claim
        {
            public string Owner;
            public bool IsStale;
            public HashSet<string> Paths;
        }

        /// <summary>Who claimed <paramref name="path"/> (project-relative), the freshest claim first; null when nobody did.</summary>
        public static string ClaimantOf(string path)
        {
            path = Normalize(path);
            Claim found = null;
            foreach (var claim in ReadClaims())
                if (claim.Paths.Contains(path) && (found == null || (found.IsStale && !claim.IsStale)))
                    found = claim;
            return found?.Owner;
        }

        static List<Claim> ReadClaims()
        {
            var claims = new List<Claim>();
            if (!Directory.Exists(ClaimsDirectory))
                return claims;
            foreach (var path in Directory.GetFiles(ClaimsDirectory, "*" + ClaimExtension))
            {
                try
                {
                    var claim = new Claim
                    {
                        Owner = Path.GetFileNameWithoutExtension(path),
                        IsStale = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalMinutes > ClaimLifetimeMinutes,
                        Paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    };
                    foreach (var line in File.ReadAllLines(path))
                        if (!string.IsNullOrWhiteSpace(line))
                            claim.Paths.Add(Normalize(line));
                    claims.Add(claim);
                }
                catch (IOException)
                {
                }
            }
            return claims;
        }

        // Project-relative with forward slashes, whatever the compiler or a shell wrote.
        static string Normalize(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;
            path = path.Trim().Replace('\\', '/');
            string root = Directory.GetCurrentDirectory().Replace('\\', '/').TrimEnd('/') + "/";
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                path = path.Substring(root.Length);
            return path.TrimStart('.', '/');
        }
    }
}
