using System.IO;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // Play mode nobody can end. An agent's play session normally ends itself (TryRun's frame and time limits) or is ended
    // by the agent. These are the fallbacks for when neither can happen, all run by the Editor itself, so they work when
    // the agent is gone (out of usage, closed, crashed) and when the Editor won't run its calls (a compile waiting for
    // play mode to end makes RunCommand refuse everything):
    // - A TryRun whose code a script reload wiped (s_Run is a static) ends at once: nothing is left to tick or end it.
    // - Play mode that an agent started under its lock (TryRun, or TryAcquire and entering play mode itself) ends as soon
    //   as that lock lapses or is cleared, rather than carrying on as if a person had pressed Play.
    // - An agent (or a person) can ask from a shell for its play session, lock or place in line to end, through a file
    //   the Editor watches: unity-recovery.ps1 stop -Owner <owner>.
    public static partial class PlayModeLock
    {
        /// <summary>A notice's first line when a script reload cut off the session's run: play mode was ended; run it again.</summary>
        public const string LostNotice = "lost";
        /// <summary>
        /// A notice's first line when the session's lock lapsed (or was cleared) while its play mode was still on: play mode
        /// was ended. Run again if it's still needed, and let go in time.
        /// </summary>
        public const string LapsedNotice = "lapsed";
        /// <summary>
        /// Where a shell asks the Editor to end an owner's play session, lock or place in line: an empty file named like
        /// the notices (<c>&lt;owner&gt;.stop</c>). Handled within a second, then deleted.
        /// </summary>
        public const string StopRequestFolder = "Temp/PlayModeLock.Requests";

        // Whose lock play mode was entered under (an agent's, not a person's), and whose TryRun is going: kept across
        // script reloads, which wipe s_Run.
        const string k_PlayOwnerKey = "AgentCoordination.PlayModeLock.PlayOwner";
        const string k_RunOwnerKey = "AgentCoordination.PlayModeLock.RunOwner";
        const string k_IsEndingOrphanKey = "AgentCoordination.PlayModeLock.IsEndingOrphan";

        /// <summary>The path of <paramref name="owner"/>'s stop request (see <see cref="StopRequestFolder"/>).</summary>
        public static string StopRequestPathOf(string owner) => $"{StopRequestFolder}/{FileNameOf(owner)}.stop";

        // Play mode is starting: notes whose it is, when an agent holds the lock for it.
        static void NotePlayOwner()
        {
            var state = Load();
            bool isAgentsPlay = state.IsHeld && !state.Holder.IsReserved && !state.Holder.IsByHand;
            SessionState.SetString(k_PlayOwnerKey, isAgentsPlay ? state.Holder.Owner : string.Empty);
            SessionState.SetBool(k_IsEndingOrphanKey, false);
        }

        static void ForgetPlayOwner()
        {
            SessionState.EraseString(k_PlayOwnerKey);
            SessionState.EraseBool(k_IsEndingOrphanKey);
        }

        static string PlayOwner => SessionState.GetString(k_PlayOwnerKey, string.Empty);

        // Ends an agent's play session that nothing can end any more. True when play mode is being ended.
        static bool TryEndOrphanedPlay(State state)
        {
            string owner = PlayOwner;
            if (!EditorApplication.isPlaying || owner.Length == 0 || s_Run != null)
                return false;
            if (SessionState.GetBool(k_IsEndingOrphanKey, false))
                return true;

            bool isLost = SessionState.GetString(k_RunOwnerKey, string.Empty) == owner;
            bool hasLapsed = !(state.IsHeld && state.Holder.Owner == owner && !state.Holder.IsReserved);
            if (!isLost && !hasLapsed)
                return false;

            SessionState.SetBool(k_IsEndingOrphanKey, true);
            SessionState.EraseString(k_RunOwnerKey);
            if (isLost)
                WriteNotice(owner, LostNotice, "A script reload cut off your run in play mode (its code is gone), so play mode was ended. Run it again.");
            else
                WriteNotice(owner, LapsedNotice, "Your play-mode lock ran out (or was cleared) while play mode was still on, so play mode was ended. Run again if you still need it; a lock taken by hand has to be let go before it runs out.");
            EditorApplication.ExitPlaymode();
            return true;
        }

        // Stop requests from shells: an agent ending its own play session, lock or place in line when it can't reach the
        // Editor's C# (or a person doing it for an agent that's gone).
        // Run before Watch loads the state: Release and LeaveQueue save it themselves.
        static void HandleStopRequests()
        {
            if (!Directory.Exists(StopRequestFolder))
                return;
            foreach (string path in Directory.GetFiles(StopRequestFolder, "*.stop"))
            {
                StateFile.TryDelete(path);
                var state = Load();
                string name = Path.GetFileNameWithoutExtension(path);
                if (state.IsHeld && FileNameOf(state.Holder.Owner) == name && !state.Holder.IsByHand)
                {
                    string owner = state.Holder.Owner;
                    if (EditorApplication.isPlaying && !state.Holder.IsTestRun)
                    {
                        Debug.LogWarning($"{k_Marker} '{owner}' asked from a shell to stop; ending its play session.");
                        if (s_Run is { IsDone: false } run && run.Owner == owner)
                            EndRunEarly(run);
                        else
                        {
                            SessionState.SetBool(k_IsEndingOrphanKey, true);
                            EditorApplication.ExitPlaymode();
                        }
                    }
                    else if (!EditorApplication.isPlaying && !state.Holder.IsTestRun)
                    {
                        Debug.LogWarning($"{k_Marker} '{owner}' asked from a shell to let go of the lock.");
                        Release(owner);
                    }
                    else
                        Debug.LogWarning($"{k_Marker} '{owner}' asked from a shell to stop, but it's running tests; they end at their time limit.");
                    continue;
                }
                var waiter = state.Queue.Find(w => FileNameOf(w.Owner) == name);
                if (waiter != null)
                {
                    Debug.Log($"{k_Marker} '{waiter.Owner}' asked from a shell to leave the line.");
                    LeaveQueue(waiter.Owner);
                }
            }
        }
    }
}
