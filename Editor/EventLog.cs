using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// A lasting record of who did what in this Editor, one JSON object per line in <see cref="FilePath"/>: the
    /// play-mode lock and its line, notices, refreshes, compiles, edit claims coming and going, scene saves, messages
    /// between sessions, edits the guard refused and crash recoveries (the recovery script writes those). It answers
    /// "who did what, when" after the fact, feeds a crash's evidence and tells the Play Mode Queue window who's around.
    /// Kept in <c>Logs/</c>, so it outlives Editor restarts; it rolls over to <c>Events.1.jsonl</c> past
    /// <see cref="MaxBytes"/>.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class EventLog
    {
        /// <summary>One thing that happened.</summary>
        [Serializable]
        public sealed class Entry
        {
            /// <summary>When, in UTC, ISO 8601.</summary>
            public string Time;
            /// <summary>What happened, as <c>area.what</c>: <c>lock.taken</c>, <c>claim.written</c>, <c>message.sent</c>...</summary>
            public string Kind;
            /// <summary>The session it was about (empty for the Editor itself).</summary>
            public string Owner;
            /// <summary>The rest, in a few words.</summary>
            public string Detail;

            /// <summary>When, as a time; <see cref="DateTime.MinValue"/> when it can't be read.</summary>
            public DateTime TimeUtc => DateTime.TryParse(Time, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t.ToUniversalTime() : DateTime.MinValue;
        }

        /// <summary>Where the record is kept, relative to the project folder.</summary>
        public const string FilePath = "Logs/AgentCoordination/Events.jsonl";
        /// <summary>The size past which the record rolls over to <c>Events.1.jsonl</c> (the one before is dropped).</summary>
        public const long MaxBytes = 4 * 1024 * 1024;

        // A different file for the tests.
        internal static string s_Path = FilePath;
        static readonly object k_Gate = new object();

        /// <summary>Records that <paramref name="kind"/> happened to <paramref name="owner"/>. Never throws.</summary>
        public static void Write(string kind, string owner, string detail = "")
        {
            var entry = new Entry
            {
                Time = DateTime.UtcNow.ToString("o"),
                Kind = kind ?? string.Empty,
                Owner = owner ?? string.Empty,
                Detail = detail ?? string.Empty
            };
            string line = JsonUtility.ToJson(entry) + "\n";
            lock (k_Gate)
            {
                try
                {
                    string folder = Path.GetDirectoryName(s_Path);
                    if (!string.IsNullOrEmpty(folder))
                        Directory.CreateDirectory(folder);
                    var info = new FileInfo(s_Path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string previous = Path.Combine(folder ?? string.Empty, Path.GetFileNameWithoutExtension(s_Path) + ".1" + Path.GetExtension(s_Path));
                        File.Delete(previous);
                        File.Move(s_Path, previous);
                    }
                    // Appended with others allowed to read and write: the recovery script appends to the same file.
                    using var stream = new FileStream(s_Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    stream.Write(bytes, 0, bytes.Length);
                }
                catch (Exception)
                {
                    // A record that can't be written never gets in the way of what it records.
                }
            }
        }

        /// <summary>The last <paramref name="count"/> entries at most, oldest first.</summary>
        public static List<Entry> ReadRecent(int count = 200)
        {
            var entries = new List<Entry>();
            string text;
            try
            {
                if (!File.Exists(s_Path))
                    return entries;
                using var stream = new FileStream(s_Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // The tail is enough: about 300 bytes a line.
                long start = Math.Max(0, stream.Length - Math.Max(4096, count * 400L));
                stream.Seek(start, SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                text = reader.ReadToEnd();
                if (start > 0)
                {
                    int firstBreak = text.IndexOf('\n');
                    text = firstBreak < 0 ? string.Empty : text.Substring(firstBreak + 1);
                }
            }
            catch (Exception)
            {
                return entries;
            }
            foreach (string line in text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    var entry = JsonUtility.FromJson<Entry>(line);
                    if (entry != null && !string.IsNullOrEmpty(entry.Kind))
                        entries.Add(entry);
                }
                catch (ArgumentException)
                {
                    // A line cut short by a crash: skipped.
                }
            }
            if (entries.Count > count)
                entries.RemoveRange(0, entries.Count - count);
            return entries;
        }

        /// <summary>When each session last did anything on record, from the last <paramref name="count"/> entries.</summary>
        public static Dictionary<string, DateTime> LastActivity(int count = 500)
        {
            var last = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in ReadRecent(count))
            {
                if (string.IsNullOrEmpty(entry.Owner))
                    continue;
                var time = entry.TimeUtc;
                if (!last.TryGetValue(entry.Owner, out var known) || time > known)
                    last[entry.Owner] = time;
            }
            return last;
        }
    }
}
