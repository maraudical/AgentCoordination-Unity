using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Which AI is behind each session, one file per session in <see cref="Folder"/>: outside <c>Temp/</c>, so it outlives
    /// a restart, a crash and the lock's state being cleared. Written by the play-mode lock when a session puts something
    /// in line, and by the edit guard's hook (Recovery~/edit-guard.ps1) once it knows the session, so a session that has
    /// only claimed files shows its AI too. Forgotten a week after it was last written.
    /// </summary>
    [AutoStaticsCleanup]
    internal static partial class AgentRecords
    {
        /// <summary>Where the records are, relative to the project folder.</summary>
        public const string Folder = "Logs/AgentCoordination/Agents";

        /// <summary>How long a record is kept after it was last written.</summary>
        public const double MemoryDays = 7;

        const double k_CacheSeconds = 2;

        [Serializable]
        internal sealed class Record
        {
            public string Owner;
            public string Agent;
            public long NamedUtcTicks;
            // True when worked out (from the MCP apps connected, or a hook's call) rather than named; a named one is never
            // replaced by it.
            public bool IsDetected;
        }

        static readonly Dictionary<string, (Record Record, double ReadAt)> s_Cache = new Dictionary<string, (Record, double)>();

        /// <summary>The record for <paramref name="owner"/>, or null when there's none from the last week.</summary>
        public static Record Find(string owner)
        {
            if (string.IsNullOrWhiteSpace(owner))
                return null;
            double now = EditorApplication.timeSinceStartup;
            if (s_Cache.TryGetValue(owner, out var cached) && now - cached.ReadAt < k_CacheSeconds)
                return cached.Record;
            var record = Find(Folder, owner, DateTime.UtcNow);
            s_Cache[owner] = (record, now);
            return record;
        }

        internal static Record Find(string folder, string owner, DateTime nowUtc)
        {
            if (!StateFile.TryRead(PathOf(folder, owner), out string json))
                return null;
            Record record;
            try
            {
                record = JsonUtility.FromJson<Record>(json);
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (record == null || record.Owner != owner || string.IsNullOrWhiteSpace(record.Agent))
                return null;
            return nowUtc.Ticks - record.NamedUtcTicks > TimeSpan.FromDays(MemoryDays).Ticks ? null : record;
        }

        /// <summary>Records <paramref name="record"/>, and forgets the records nobody has written for a week.</summary>
        public static void Write(Record record)
        {
            Write(Folder, record, DateTime.UtcNow);
            s_Cache.Remove(record.Owner);
        }

        internal static void Write(string folder, Record record, DateTime nowUtc)
        {
            Directory.CreateDirectory(folder);
            StateFile.TryWrite(PathOf(folder, record.Owner), JsonUtility.ToJson(record, true));
            foreach (string path in Directory.GetFiles(folder, "*.json"))
            {
                if ((nowUtc - File.GetLastWriteTimeUtc(path)).TotalDays > MemoryDays)
                    StateFile.TryDelete(path);
            }
        }

        // An owner name made safe for a file name, the same way edit-guard.ps1 does it.
        internal static string PathOf(string folder, string owner)
        {
            var name = owner.ToCharArray();
            var invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < name.Length; i++)
            {
                if (Array.IndexOf(invalid, name[i]) >= 0)
                    name[i] = '-';
            }
            return $"{folder}/{new string(name)}.json";
        }
    }
}
