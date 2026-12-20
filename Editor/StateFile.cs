using System;
using System.IO;
using System.Text;
using System.Threading;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Reads and writes the small files other processes watch (the lock's state, the refresh and compile states, the
    /// heartbeat, notices), so that a reader never sees half a file. Only the Editor writes them; shells, the recovery
    /// script and other tools only read.
    /// </summary>
    /// <remarks>
    /// A write goes to a temporary file beside the target and then replaces the target in one step, so a reader sees the
    /// old text or the new, never part of it, and a crash in the middle of a write leaves the old file whole. A reader
    /// holding the target open (a shell's <c>cat</c>, an antivirus scan) can make that step fail for a moment: it is
    /// tried again a few times, a few milliseconds apart, and only then is the target written in place. Reads let other
    /// processes keep writing and deleting the file, and are tried again the same way.
    /// </remarks>
    // Only an encoding that never changes is kept: nothing to reset between play sessions.
    [NoAutoStaticsCleanup]
    public static class StateFile
    {
        const int k_Attempts = 4;
        const int k_RetryMilliseconds = 5;
        const string k_TemporarySuffix = ".tmp";

        static readonly Encoding k_Encoding = new UTF8Encoding(false);

        /// <summary>
        /// Writes <paramref name="text"/> to <paramref name="path"/> in one step, making its folder if needed. Returns
        /// false (after logging a warning, unless <paramref name="shouldWarn"/> is false) when it couldn't be written.
        /// </summary>
        public static bool TryWrite(string path, string text, bool shouldWarn = true)
        {
            text ??= string.Empty;
            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);

                string temporary = path + k_TemporarySuffix;
                File.WriteAllText(temporary, text, k_Encoding);
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(temporary, path, null, true);
                        else
                            File.Move(temporary, path);
                        return true;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        if (attempt >= k_Attempts)
                            break;
                        Thread.Sleep(k_RetryMilliseconds);
                    }
                }

                // Still held after every try: write in place rather than not at all. A reader may see this one write
                // half done; those that matter (the recovery script's wait) read twice before acting.
                File.WriteAllText(path, text, k_Encoding);
                TryDelete(temporary);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (shouldWarn)
                    Debug.LogWarning($"[AgentCoordination] Couldn't write {path}: {e.Message}");
                return false;
            }
        }

        /// <summary>Writes <paramref name="text"/> unless the file already holds exactly that.</summary>
        public static bool TryWriteIfChanged(string path, string text) =>
            (TryRead(path, out string current) && current == text) || TryWrite(path, text);

        /// <summary>
        /// Reads <paramref name="path"/> whole. False when it doesn't exist or couldn't be read (after a few tries).
        /// </summary>
        public static bool TryRead(string path, out string text)
        {
            text = null;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                        return false;
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream, k_Encoding, true);
                    text = reader.ReadToEnd();
                    return true;
                }
                catch (FileNotFoundException)
                {
                    return false;
                }
                catch (DirectoryNotFoundException)
                {
                    return false;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt >= k_Attempts)
                        return false;
                    Thread.Sleep(k_RetryMilliseconds);
                }
            }
        }

        /// <summary>Adds <paramref name="line"/> and a line break to the end of <paramref name="path"/>.</summary>
        public static bool TryAppendLine(string path, string line)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    string folder = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(folder))
                        Directory.CreateDirectory(folder);
                    File.AppendAllText(path, line + "\n", k_Encoding);
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt < k_Attempts)
                    {
                        Thread.Sleep(k_RetryMilliseconds);
                        continue;
                    }
                    Debug.LogWarning($"[AgentCoordination] Couldn't add to {path}: {e.Message}");
                    return false;
                }
            }
        }

        /// <summary>Deletes <paramref name="path"/> if it's there. False when it couldn't be deleted.</summary>
        public static bool TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Keeps a copy of a file that couldn't be understood (beside it, named with the time) before it's started over,
        /// and says so in the Console. Returns the copy's path, or null when it couldn't be made.
        /// </summary>
        public static string KeepUnreadable(string path, string why)
        {
            string copy = $"{Path.ChangeExtension(path, null)}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(path)}";
            try
            {
                File.Copy(path, copy, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                copy = null;
            }
            Debug.LogWarning($"[AgentCoordination] {path} couldn't be read ({why}), so it was started over" +
                             (copy == null ? "." : $"; the old one is kept as {copy}."));
            return copy;
        }
    }
}
