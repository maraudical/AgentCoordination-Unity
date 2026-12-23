using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // What a person can do about an agent's play session, asked the same way from the toolbar pill and the Stop button:
    // - Stop: the run ends, play mode is left and the next in line goes; the agent is told to wait for the person.
    // - Take over: play mode becomes the person's own; the agent's run ends, it goes first in line for when they stop,
    //   and it's told to run again.
    // - Cancel (or closing the dialog): nothing changes.
    // The agent hears about it through its notice file (NoticeFolder/<owner>.txt), a console warning and, for a TryRun,
    // its finished callback getting false.
    public static partial class PlayModeLock
    {
        /// <summary>
        /// Where a session finds out a person stopped or took over its play session: <c>&lt;owner&gt;.txt</c>, its first line
        /// <see cref="StoppedNotice"/> or <see cref="TakenOverNotice"/>, then what to do. Deleted when the owner next takes the
        /// lock. Characters a file name can't hold become '-' (see <see cref="NoticePathOf"/>).
        /// </summary>
        public const string NoticeFolder = "Temp/PlayModeLock.Notices";
        /// <summary>A notice's first line when a person stopped the session's run: wait for them before running again.</summary>
        public const string StoppedNotice = "stopped";
        /// <summary>A notice's first line when a person took over play mode from the session's run: run it again.</summary>
        public const string TakenOverNotice = "taken-over";
        /// <summary>
        /// A notice's first line when the Editor crashed during the session's play session: run again once the crash is
        /// understood.
        /// </summary>
        public const string CrashedNotice = "crashed";

        const string k_InterruptTitle = "An agent is using play mode";

        /// <summary>The path of <paramref name="owner"/>'s notice file (see <see cref="NoticeFolder"/>).</summary>
        public static string NoticePathOf(string owner) => $"{NoticeFolder}/{FileNameOf(owner)}.txt";

        // The owner as a file name: characters a file name can't hold become '-'.
        static string FileNameOf(string owner)
        {
            var name = owner.ToCharArray();
            var invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < name.Length; i++)
            {
                if (Array.IndexOf(invalid, name[i]) >= 0)
                    name[i] = '-';
            }
            return new string(name);
        }

        /// <summary>
        /// <paramref name="owner"/>'s notice (first line <see cref="StoppedNotice"/> or <see cref="TakenOverNotice"/>, then
        /// what to do), or null when a person hasn't stopped or taken over its play session since it last took the lock.
        /// </summary>
        public static string NoticeOf(string owner)
        {
            string path = NoticePathOf(owner);
            return StateFile.TryRead(path, out string text) ? text : null;
        }

        static void WriteNotice(string owner, string kind, string message)
        {
            StateFile.TryWrite(NoticePathOf(owner), $"{kind}\n{message}\n");
            EventLog.Write("notice." + kind, owner, message);
            Debug.LogWarning($"{k_Marker} '{owner}': {message}");
        }

        static void ClearNotice(string owner)
        {
            try
            {
                string path = NoticePathOf(owner);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException e)
            {
                Debug.LogWarning($"{k_Marker} Couldn't delete the notice for '{owner}': {e.Message}");
            }
        }

        /// <summary>
        /// Called once by <see cref="EditorLaunch"/> when the Editor starts after a crash: the run that held the lock died
        /// with the Editor, so its owner is told and the lock goes to the next in line. Don't call it otherwise.
        /// </summary>
        internal static void ClearAfterCrash()
        {
            var state = Load();
            if (!state.IsHeld)
                return;
            var holder = state.Holder;
            if (!holder.IsByHand && !holder.IsReserved)
            {
                string what = string.IsNullOrWhiteSpace(holder.Purpose) ? string.Empty : $" ({holder.Purpose.Trim()})";
                WriteNotice(holder.Owner, CrashedNotice,
                    $"The Editor crashed during your play session{what} and has been started again; your run is gone. Read the crash report in {EditorLaunch.CrashReportFolder} first: if your run caused the crash, fix that before running again. Otherwise, run it again.");
            }
            Free(state, "the Editor crashed");
            Save(state);
        }

        // Asks the person what to do about the agent's play session: from the pill, or a held-back Stop click.
        static void AskAboutAgentRun()
        {
            var holder = Current;
            if (!IsLockRunPlaying() || holder == null)
                return;
            var agent = AgentOf(Load(), holder.Owner, out string aiName, out _);
            string who = agent != null ? $"{aiName} - {holder.Owner}" : holder.Owner;
            string what = string.IsNullOrWhiteSpace(holder.Purpose) ? string.Empty : $" ({holder.Purpose.Trim()})";
            bool isPlayNextHeld = IsPlayHeld;
            var playNext = isPlayNextHeld
                ? new ChoiceDialog.Choice("Cancel Play next", "Don't play when its run ends after all.")
                : new ChoiceDialog.Choice("Play next", "Let its run finish. Your Play starts as soon as it ends, ahead of the rest of the line.");
            var stop = new ChoiceDialog.Choice("Stop", "End its run and let the next in line go. The agent is told to wait for you before it runs again.");
            var takeOver = new ChoiceDialog.Choice("Take over",
                "Keep playing as your own play session. The agent's run ends, it goes first in line for when you stop, and it's told to run again.");
            int choice = holder.IsTestRun
                ? ChoiceDialog.Ask(k_InterruptTitle, $"{who} is running tests in play mode{what}. A test run can't be taken over: the Test Runner drives its play mode.", playNext, stop)
                : ChoiceDialog.Ask(k_InterruptTitle, $"{who} is using play mode{what}.", playNext, takeOver, stop);
            if (choice < 0)
                return;
            if (choice == 0)
            {
                if (isPlayNextHeld)
                {
                    CancelHeldPlay();
                    Debug.Log($"{k_Marker} Play next cancelled.");
                }
                else
                {
                    IsPlayHeld = true;
                    Debug.Log($"{k_Marker} Play next: your Play starts once '{holder.Owner}''s run ends, ahead of the line. Press Play again to cancel.");
                }
                UpdateToolbar(Load());
                return;
            }

            // The dialog waits for the person: the run may have ended meanwhile.
            if (!IsLockRunPlaying() || Current?.Owner != holder.Owner)
                return;
            bool shouldStop = holder.IsTestRun ? choice == 1 : choice == 2;
            if (shouldStop)
                StopAgentRun(holder, what);
            else
                TakeOverAgentRun(holder, what);
        }

        // Ends the run: play mode is left, which lets the lock go and calls the next in line (a test run lets go once its
        // last step is over).
        static void StopAgentRun(Holder holder, string what)
        {
            WriteNotice(holder.Owner, StoppedNotice,
                $"A person stopped your play-mode run{what} at {DateTime.Now:HH:mm}. Stop what you're doing with play mode: ask them in your session why they stopped it, or wait for their go-ahead, before you run anything in play mode again.");
            if (ActiveTests() is { } request)
                Append(request, "A person stopped play mode during this run; its play-mode results may be missing. Wait for their go-ahead before running again.");
            s_IsStoppedByPerson = true;
            EditorApplication.ExitPlaymode();
        }

        // Play mode carries on as the person's own: they hold the lock as if they had pressed Play, and the agent goes
        // first in line. A TryRun of the agent's ends here, its finished callback told false straight away (while the
        // person plays), so the agent can call TryRun again: that waits in line and starts by itself when they stop.
        static void TakeOverAgentRun(Holder holder, string what)
        {
            string owner = holder.Owner;
            var state = Load();
            if (!state.IsHeld || state.Holder.Owner != owner)
                return;
            ReturnToLine(state, state.Holder.Place);
            state.Holder = NewByHandHolder();
            Save(state);
            // Play mode is the person's now: not the agent's to be ended when its lock is gone.
            SessionState.SetString(k_PlayOwnerKey, string.Empty);
            SessionState.EraseString(k_RunOwnerKey);
            WriteNotice(owner, TakenOverNotice,
                $"A person took over play mode from your run{what} at {DateTime.Now:HH:mm}. Your run ended early, so redo whatever it was doing in play mode. You keep your place at the front of the line for when they stop: call TryRun again now with the same purpose and it starts by itself on your turn (holding the lock with TryAcquire, wait for your name in {TurnFilePath} and take it within {TurnGraceSeconds:F0} s). No need to ask them first.");

            var run = s_Run;
            if (run == null || run.Owner != owner)
                return;
            s_Run = null;
            EditorApplication.update -= Pump;
            run.IsDone = true;
            run.HasCompleted = false;
            var finished = run.Finished;
            if (finished == null)
                return;
            // Not from inside the dialog's call: a callback that runs again would start inside it.
            OnNextTick(() =>
            {
                try
                {
                    finished(false);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            });
        }
    }
}
