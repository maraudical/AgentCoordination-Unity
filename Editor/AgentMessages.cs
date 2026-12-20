using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace AgentCoordination
{
    /// <summary>
    /// Short messages between the sessions sharing this Editor, whatever AI each one is: a question for whoever holds
    /// play mode, "I'm renaming PlayerController, leave it alone", a hand-over note. Each session has an inbox,
    /// <c>Logs/AgentCoordination/Messages/&lt;owner&gt;.jsonl</c>, and messages to <see cref="Everyone"/> go to
    /// <c>everyone.jsonl</c>; a <c>.read</c> file beside the inbox says how far its owner has read. The recovery script
    /// sends and reads them from a shell (<c>send</c>, <c>inbox</c>), and its <c>wait</c> wakes a waiting session when
    /// one arrives. Kept in <c>Logs/</c>, so they outlive Editor restarts.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class AgentMessages
    {
        /// <summary>One message.</summary>
        [Serializable]
        public sealed class Message
        {
            /// <summary>When it was sent, in UTC, ISO 8601.</summary>
            public string Time;
            public string From;
            /// <summary>Its addressee: a session's owner name, or <see cref="Everyone"/>.</summary>
            public string To;
            public string Text;
        }

        /// <summary>The addressee for a message to every session.</summary>
        public const string Everyone = "*";
        /// <summary>Where the inboxes are kept, relative to the project folder.</summary>
        public const string Folder = "Logs/AgentCoordination/Messages";
        const string k_EveryoneFile = "everyone";

        // A different folder for the tests.
        internal static string s_Folder = Folder;
        static readonly object k_Gate = new object();

        /// <summary>Sends <paramref name="text"/> from <paramref name="from"/> to <paramref name="to"/> (an owner, or <see cref="Everyone"/>).</summary>
        public static void Send(string from, string to, string text)
        {
            if (string.IsNullOrWhiteSpace(from))
                throw new ArgumentException("Say who the message is from (your session's owner name).", nameof(from));
            if (string.IsNullOrWhiteSpace(to))
                throw new ArgumentException($"Say who it's for: an owner name, or \"{Everyone}\" for every session.", nameof(to));
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("A message needs some text.", nameof(text));
            var message = new Message { Time = DateTime.UtcNow.ToString("o"), From = from, To = to, Text = text.Trim() };
            string line = JsonUtility.ToJson(message) + "\n";
            lock (k_Gate)
            {
                Directory.CreateDirectory(s_Folder);
                using var stream = new FileStream(InboxPath(to), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                stream.Write(bytes, 0, bytes.Length);
            }
            EventLog.Write("message.sent", from, $"to {(to == Everyone ? "everyone" : to)}: {Shorten(message.Text)}");
        }

        /// <summary>The messages <paramref name="owner"/> hasn't read yet, oldest first, marked read.</summary>
        public static List<Message> ReadNew(string owner) => Unread(owner, shouldMarkRead: true);

        /// <summary>The messages <paramref name="owner"/> hasn't read yet, left unread.</summary>
        public static List<Message> PeekNew(string owner) => Unread(owner, shouldMarkRead: false);

        /// <summary>How many messages <paramref name="owner"/> hasn't read.</summary>
        public static int UnreadCount(string owner) => PeekNew(owner).Count;

        /// <summary>Every message <paramref name="owner"/> was sent (its own broadcasts left out), oldest first.</summary>
        public static List<Message> History(string owner)
        {
            var all = new List<Message>();
            all.AddRange(ReadLines(InboxPath(owner)));
            foreach (var message in ReadLines(InboxPath(Everyone)))
                if (!string.Equals(message.From, owner, StringComparison.OrdinalIgnoreCase))
                    all.Add(message);
            all.Sort((a, b) => string.CompareOrdinal(a.Time, b.Time));
            return all;
        }

        static List<Message> Unread(string owner, bool shouldMarkRead)
        {
            lock (k_Gate)
            {
                var own = ReadLines(InboxPath(owner));
                var everyone = ReadLines(InboxPath(Everyone));
                ReadPosition(owner, out int ownRead, out int everyoneRead);
                var unread = new List<Message>();
                for (int i = Math.Min(ownRead, own.Count); i < own.Count; i++)
                    unread.Add(own[i]);
                for (int i = Math.Min(everyoneRead, everyone.Count); i < everyone.Count; i++)
                    if (!string.Equals(everyone[i].From, owner, StringComparison.OrdinalIgnoreCase))
                        unread.Add(everyone[i]);
                unread.Sort((a, b) => string.CompareOrdinal(a.Time, b.Time));
                if (shouldMarkRead && (ownRead != own.Count || everyoneRead != everyone.Count))
                {
                    Directory.CreateDirectory(s_Folder);
                    StateFile.TryWrite(ReadPositionPath(owner), $"inbox={own.Count}\neveryone={everyone.Count}\n");
                }
                return unread;
            }
        }

        static List<Message> ReadLines(string path)
        {
            var messages = new List<Message>();
            string text;
            try
            {
                if (!File.Exists(path))
                    return messages;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                text = reader.ReadToEnd();
            }
            catch (IOException)
            {
                return messages;
            }
            foreach (string line in text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    var message = JsonUtility.FromJson<Message>(line);
                    if (message != null)
                        messages.Add(message);
                }
                catch (ArgumentException)
                {
                    // Counted all the same, so read positions stay in step with the lines.
                    messages.Add(new Message { Time = string.Empty, From = "?", To = string.Empty, Text = "(unreadable message)" });
                }
            }
            return messages;
        }

        // How many lines of its own inbox and of everyone's the owner has read.
        static void ReadPosition(string owner, out int own, out int everyone)
        {
            own = 0;
            everyone = 0;
            if (!StateFile.TryRead(ReadPositionPath(owner), out string text))
                return;
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Trim().Split('=');
                if (parts.Length != 2 || !int.TryParse(parts[1], out int value))
                    continue;
                if (parts[0] == "inbox")
                    own = value;
                else if (parts[0] == "everyone")
                    everyone = value;
            }
        }

        internal static string InboxPath(string owner) =>
            Path.Combine(s_Folder, (owner == Everyone ? k_EveryoneFile : FileNameOf(owner)) + ".jsonl");

        static string ReadPositionPath(string owner) => Path.Combine(s_Folder, FileNameOf(owner) + ".read");

        // An owner name made safe for a file name, the same way the recovery script does it.
        internal static string FileNameOf(string owner)
        {
            var sb = new StringBuilder(owner.Length);
            var invalid = Path.GetInvalidFileNameChars();
            foreach (char c in owner)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '-' : c);
            string name = sb.ToString();
            // "everyone" is the broadcast inbox.
            return string.Equals(name, k_EveryoneFile, StringComparison.OrdinalIgnoreCase) ? name + "-" : name;
        }

        static string Shorten(string text) => text.Length <= 80 ? text : text.Substring(0, 77) + "...";
    }
}
