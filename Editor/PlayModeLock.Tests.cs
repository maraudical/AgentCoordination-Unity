using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace AgentCoordination
{
    // Test runs under the lock: queued like TryRun, held from the first run's start to the last run's end (play mode
    // ending inside a play-mode test run doesn't end the turn), the scenes open before put back after, and the results
    // written to a report file to wait on.
    public static partial class PlayModeLock
    {
        /// <summary>Where <see cref="TryRunTests"/> writes its reports.</summary>
        public const string TestReportFolder = "Logs/TestRuns";
        /// <summary>
        /// A test-run time limit that means "the setting": <see cref="CoordinationSettings.TestTimeoutSeconds"/>
        /// (Preferences &gt; AI &gt; Coordination). Any time limit of zero or less does the same.
        /// </summary>
        public const float DefaultTestTimeoutSeconds = 0f;
        /// <summary>The last line of a finished test report, for agents to wait on.</summary>
        public const string TestReportDoneLine = "Done.";

        // A test run asked for: kept in SessionState (a JSON string) so script reloads in the middle of it, and between
        // its edit-mode and play-mode halves, don't lose it.
        [Serializable]
        sealed class TestRequest
        {
            public string Owner;
            public string Purpose;
            public Waiter Turn = new Waiter();
            public string ReportPath;
            public float TimeoutSeconds;
            public int[] Modes = Array.Empty<int>();
            public string[] AssemblyNames = Array.Empty<string>();
            public string[] TestNames = Array.Empty<string>();
            public int Step;
            public int Passed, Failed, Skipped;
            public string[] ScenePaths = Array.Empty<string>();
            [UnityEngine.Serialization.FormerlySerializedAs("SceneLoaded")] public bool[] IsSceneLoaded = Array.Empty<bool>();
            public string ActiveScene;
            // True between steps: the lock's watch starts the next step (or finishes) once the Editor is settled in
            // edit mode. (A delayCall queued for it was sometimes never called, and the run hung holding the lock.)
            public bool IsBetweenSteps;
            // The step's test count in these assemblies: -1 not asked yet, -2 asked (since ListedAtTicks).
            public int Listed = -1;
            public long ListedAtTicks;
            // When the last step's results came in (UTC ticks): how long the test runner's own clean-up has had since.
            public long StepEndedAtTicks;
        }

        [Serializable]
        sealed class TestQueueState
        {
            public List<TestRequest> Items = new List<TestRequest>();
        }

        const string k_ActiveTestsKey = "AgentCoordination.PlayModeLock.ActiveTests";
        const string k_QueuedTestsKey = "AgentCoordination.PlayModeLock.QueuedTests";

        static TestRunnerApi s_TestApi;
        static TestCallbacks s_TestCallbacks;

        /// <summary>
        /// Runs tests under the lock: the <paramref name="modes"/> asked for (edit mode first, then play mode), limited to
        /// <paramref name="assemblyNames"/> (and <paramref name="testNames"/>, full names, if given). The lock is held for
        /// the whole run, play mode ending inside it included, and let go once the last run is over; the scenes open
        /// before are opened again. When the lock is busy, the run waits in line and starts by itself on its turn, so
        /// there's nothing to coordinate. The results go to <paramref name="reportPath"/>, whose last line is
        /// <see cref="TestReportDoneLine"/> once everything has run: wait with
        /// <c>until grep -qx "Done." "&lt;reportPath&gt;"; do sleep 5; done</c>. <paramref name="agent"/> names the AI
        /// calling, for the toolbar's icon. Call it from edit mode.
        /// </summary>
        /// <param name="owner">Your session's own name (as its title shows it), not what the run is for: the toolbar shows it.</param>
        /// <param name="purpose">What the run is for.</param>
        /// <param name="agent">Your AI's name ("Claude", "Gemini", "Codex", "Cursor"...): the toolbar shows it with its
        /// icon. Always say: left out, it is worked out from the call where it can be (see <see cref="DetectCallingAgent"/>),
        /// and a call over MCP that can't be told is refused.</param>
        /// <param name="priority">How urgent it is (see <see cref="TurnPriority"/>). Always say; left out, it's P2.</param>
        /// <param name="priorityReason">Why, in a few words. P0 needs it.</param>
        public static bool TryRunTests(string owner, string purpose, TestMode modes, string[] assemblyNames, out string reportPath,
            string[] testNames = null, float timeoutSeconds = DefaultTestTimeoutSeconds, string agent = null,
            TurnPriority? priority = null, string priorityReason = null)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Name who is running the tests.", nameof(owner));
            NoteCaller(owner, agent, purpose, priority, nameof(TryRunTests));
            var order = new List<int>();
            if ((modes & TestMode.EditMode) != 0)
                order.Add((int)TestMode.EditMode);
            if ((modes & TestMode.PlayMode) != 0)
                order.Add((int)TestMode.PlayMode);
            if (order.Count == 0)
                throw new ArgumentException("Say which test modes to run.", nameof(modes));

            var turn = NewTurn(owner, purpose, TurnKind.Tests, priority, priorityReason);
            purpose = turn.Purpose;
            AskForOwnScripts(turn);
            Directory.CreateDirectory(TestReportFolder);
            string name = $"{TestReportFolder}/{DateTime.Now:yyyyMMdd-HHmmss}-{Sanitize(owner)}";
            reportPath = $"{name}.md";
            // Several queued in the same second each get their own report.
            for (int i = 2; File.Exists(reportPath); i++)
                reportPath = $"{name}-{i}.md";
            var request = new TestRequest
            {
                Owner = owner,
                Purpose = purpose,
                Turn = turn,
                ReportPath = reportPath,
                TimeoutSeconds = timeoutSeconds > 0f ? Mathf.Max(60f, timeoutSeconds) : CoordinationSettings.TestTimeoutSeconds,
                Modes = order.ToArray(),
                AssemblyNames = assemblyNames ?? Array.Empty<string>(),
                TestNames = testNames ?? Array.Empty<string>()
            };
            StateFile.TryWrite(reportPath, $"# Tests: {purpose}\n\n{owner}, asked {DateTime.Now:yyyy-MM-dd HH:mm:ss}. Waiting for the play-mode lock.\n");

            if (ActiveTests() != null)
            {
                // A test run in this Editor is going: wait behind it.
                var state = Load();
                Join(state, turn);
                Save(state);
                QueueTests(request);
                Debug.Log($"{k_Marker} '{owner}' queued tests '{purpose}': a test run is going. They start by itself on their turn; report: {reportPath}");
                return true;
            }
            string blocker = null;
            if (s_Run == null && TryAcquire(turn, out blocker, request.TimeoutSeconds, true))
            {
                StartTests(request);
                return true;
            }
            if (s_Run != null)
            {
                blocker = $"'{s_Run.Owner}' has a run going";
                var state = Load();
                Join(state, turn);
                Save(state);
            }
            QueueTests(request);
            Debug.Log($"{k_Marker} '{owner}' queued tests '{purpose}': {blocker}. They start by themselves on their turn; report: {reportPath}");
            return true;
        }

        /// <summary>True while a test run started by <see cref="TryRunTests"/> is going in this Editor.</summary>
        public static bool IsRunningTests => ActiveTests() != null;

        static string Sanitize(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-');
            return sb.ToString();
        }

        static void StartTests(TestRequest request)
        {
            // Held for the whole run: play mode ending inside it doesn't end the turn (see EndTurnAfterPlayMode).
            var state = Load();
            if (state.IsHeld && state.Holder.Owner == request.Owner)
            {
                state.Holder.IsTestRun = true;
                Save(state);
            }
            var setup = EditorSceneManager.GetSceneManagerSetup();
            request.ScenePaths = Array.ConvertAll(setup, s => s.path);
            request.IsSceneLoaded = Array.ConvertAll(setup, s => s.isLoaded);
            request.ActiveScene = Array.Find(setup, s => s.isActive)?.path;
            request.Step = 0;
            request.IsBetweenSteps = true;
            request.Listed = -1;
            Append(request, $"Started {DateTime.Now:HH:mm:ss}.");
            SetActiveTests(request);
            Debug.Log($"{k_Marker} '{request.Owner}' running tests '{request.Purpose}'; report: {request.ReportPath}");
            AdvanceTests();
        }

        // Called from Watch (and when a run starts): between steps, starts the next one once the Editor is settled in edit
        // mode, or finishes the run after the last. A mode with no tests in these assemblies is skipped: an empty
        // play-mode run still opens the runner's temp scene and goes through play mode, and its results come back before
        // the Editor is out of it.
        static void AdvanceTests()
        {
            var request = ActiveTests();
            if (request == null || !request.IsBetweenSteps || !IsSettledInEditMode)
                return;
            // The test runner reports a step's results before its own clean-up: it puts its stored scenes back, deletes
            // its bootstrap scene, undoes the run and unlocks script reloads after that. Finished (and the lock let go)
            // inside it, the next session could enter play mode before that clean-up and leave the Editor on an empty
            // untitled scene. So the next step, or the end, waits for the test
            // runner's job to be over, for at most k_TestJobEndWait.
            if (IsTestJobActive() && (DateTime.UtcNow - new DateTime(request.StepEndedAtTicks, DateTimeKind.Utc)).TotalSeconds < k_TestJobEndWait)
                return;
            if (request.Step >= request.Modes.Length)
            {
                FinishTests(request);
                return;
            }
            EnsureTestCallbacks();
            var mode = (TestMode)request.Modes[request.Step];
            bool canList = request.AssemblyNames.Length > 0 && request.TestNames.Length == 0;
            if (canList && request.Listed == -1)
            {
                request.Listed = -2;
                request.ListedAtTicks = DateTime.UtcNow.Ticks;
                SetActiveTests(request);
                s_TestApi.RetrieveTestList(mode, root =>
                {
                    var current = ActiveTests();
                    if (current == null || current.Listed != -2)
                        return;
                    current.Listed = CountTests(root, current.AssemblyNames);
                    SetActiveTests(current);
                });
                return;
            }
            // Listing taking over 30 s: run the step anyway rather than wait for ever.
            if (canList && request.Listed == -2 && (DateTime.UtcNow - new DateTime(request.ListedAtTicks, DateTimeKind.Utc)).TotalSeconds < 30)
                return;
            if (canList && request.Listed == 0)
            {
                Append(request, $"{mode}: no tests in {string.Join(", ", request.AssemblyNames)}; skipped.");
                request.Step++;
                request.Listed = -1;
                SetActiveTests(request);
                return;
            }
            request.IsBetweenSteps = false;
            request.Listed = -1;
            SetActiveTests(request);
            Execute(request, mode);
        }

        static int CountTests(ITestAdaptor test, string[] assemblyNames)
        {
            if (test == null)
                return 0;
            if (test.IsTestAssembly)
            {
                string name = test.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? test.Name.Substring(0, test.Name.Length - 4) : test.Name;
                return Array.IndexOf(assemblyNames, name) >= 0 ? test.TestCaseCount : 0;
            }
            int count = 0;
            if (test.HasChildren)
                foreach (var child in test.Children)
                    count += CountTests(child, assemblyNames);
            return count;
        }

        static void Execute(TestRequest request, TestMode mode)
        {
            var filter = new Filter { testMode = mode };
            if (request.AssemblyNames.Length > 0)
                filter.assemblyNames = request.AssemblyNames;
            if (request.TestNames.Length > 0)
                filter.testNames = request.TestNames;
            s_TestApi.Execute(new ExecutionSettings(filter));
        }

        // One step finished: the next mode, or the end of the run.
        static void OnTestStepFinished(ITestResultAdaptor result)
        {
            var request = ActiveTests();
            if (request == null || request.IsBetweenSteps || request.Step < 0 || request.Step >= request.Modes.Length)
                return;
            var mode = (TestMode)request.Modes[request.Step];
            request.Passed += result.PassCount;
            request.Failed += result.FailCount;
            request.Skipped += result.SkipCount + result.InconclusiveCount;
            Append(request, $"{mode}: {result.PassCount} passed, {result.FailCount} failed, {result.SkipCount} skipped, {result.InconclusiveCount} inconclusive.");
            request.Step++;
            // The next step (or the end) is started by the lock's watch, not from inside the test runner's callback.
            request.IsBetweenSteps = true;
            request.StepEndedAtTicks = DateTime.UtcNow.Ticks;
            SetActiveTests(request);
        }

        // How long a step's end waits for the test runner's own clean-up before going on anyway (s).
        const double k_TestJobEndWait = 60.0;

        // The test runner's internal TestRunnerApi.IsRunActive (no public equivalent): true while any of its jobs, clean-up
        // tasks included, is still running.
        static readonly System.Reflection.MethodInfo k_IsRunActive = typeof(TestRunnerApi).GetMethod("IsRunActive",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

        // Whether the test runner still has a job going. Without the internal check (another Test Framework version), false:
        // the step ends as soon as the Editor is settled, as before.
        static bool IsTestJobActive()
        {
            try
            {
                return k_IsRunActive != null && (bool)k_IsRunActive.Invoke(null, null);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Back in edit mode for good: not playing or about to, and not compiling or importing. The test runner reports a
        // play-mode run's results before the Editor is out of play mode.
        static bool IsSettledInEditMode => !EditorApplication.isPlayingOrWillChangePlaymode && !Application.isPlaying
            && !EditorApplication.isCompiling && !EditorApplication.isUpdating;

        static void FinishTests(TestRequest request)
        {
            SetActiveTests(null);
            // Whatever putting the scenes back does, the report ends and the lock is let go: if it throws, the lock must
            // not stay held with no "Done.".
            string scenes;
            try
            {
                scenes = RestoreScenes(request);
            }
            catch (Exception e)
            {
                scenes = $"Scenes not put back: {e.GetType().Name}: {e.Message}";
                Debug.LogWarning($"{k_Marker} '{request.Owner}' tests: couldn't put the scenes back: {e}");
            }
            try
            {
                Append(request, $"Total: {request.Passed} passed, {request.Failed} failed, {request.Skipped} skipped or inconclusive. {scenes}");
                Append(request, TestReportDoneLine);
                Debug.Log($"{k_Marker} '{request.Owner}' tests '{request.Purpose}' done: {request.Passed} passed, {request.Failed} failed; report: {request.ReportPath}");
            }
            finally
            {
                Release(request.Owner);
            }
        }

        // The scenes open before the run, opened again if the test runner left its own (and nothing is unsaved).
        static string RestoreScenes(TestRequest request)
        {
            if (request.ScenePaths == null || request.ScenePaths.Length == 0)
                return string.Empty;
            var setupList = new List<SceneSetup>(request.ScenePaths.Length);
            var paths = new List<string>(request.ScenePaths.Length);
            for (int i = 0; i < request.ScenePaths.Length; i++)
            {
                string path = request.ScenePaths[i];
                if (string.IsNullOrEmpty(path))
                    continue;
                paths.Add(path);
                setupList.Add(new SceneSetup
                {
                    path = path,
                    isLoaded = i < request.IsSceneLoaded.Length && request.IsSceneLoaded[i],
                    isActive = path == request.ActiveScene
                });
            }
            if (setupList.Count == 0)
                return string.Empty;
            var now = EditorSceneManager.GetSceneManagerSetup();
            bool isSame = now.Length == paths.Count;
            for (int i = 0; isSame && i < now.Length; i++)
                isSame = now[i].path == paths[i];
            if (isSame)
                return string.Empty;
            if (HasUnsavedScenes(out string unsaved))
                return $"Scenes not put back: {unsaved}.";
            var setup = setupList.ToArray();
            if (Array.FindIndex(setup, s => s.isActive) < 0)
                setup[0].isActive = true;
            EditorSceneManager.RestoreSceneManagerSetup(setup);
            return $"Scenes put back ({string.Join(", ", paths)}).";
        }

        static void Append(TestRequest request, string line)
        {
            StateFile.TryAppendLine(request.ReportPath, line);
        }

        static TestRequest ActiveTests()
        {
            string json = SessionState.GetString(k_ActiveTestsKey, string.Empty);
            return string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<TestRequest>(json);
        }

        static void SetActiveTests(TestRequest request) =>
            SessionState.SetString(k_ActiveTestsKey, request == null ? string.Empty : JsonUtility.ToJson(request));

        static TestQueueState QueuedTests()
        {
            string json = SessionState.GetString(k_QueuedTestsKey, string.Empty);
            return string.IsNullOrEmpty(json) ? new TestQueueState() : JsonUtility.FromJson<TestQueueState>(json) ?? new TestQueueState();
        }

        static void QueueTests(TestRequest request)
        {
            var queue = QueuedTests();
            List<TestRequest> superseded = null;
            for (int i = queue.Items.Count - 1; i >= 0; i--)
            {
                if (queue.Items[i].Owner == request.Owner && queue.Items[i].Purpose == request.Purpose)
                {
                    superseded ??= new List<TestRequest>();
                    superseded.Add(queue.Items[i]);
                    queue.Items.RemoveAt(i);
                }
            }
            queue.Items.Add(request);
            SessionState.SetString(k_QueuedTestsKey, JsonUtility.ToJson(queue));
            if (superseded != null)
            {
                foreach (var old in superseded)
                {
                    Append(old, $"Replaced by a newer queued test run ('{request.Purpose}').");
                    Append(old, TestReportDoneLine);
                    Debug.LogWarning($"{k_Marker} '{old.Owner}' queued tests '{request.Purpose}' again; they replace the ones waiting.");
                }
            }
        }

        static void DropQueuedTests(string owner, string purpose)
        {
            var queue = QueuedTests();
            if (queue.Items.RemoveAll(r => r.Owner == owner && (purpose == null || r.Purpose == purpose)) > 0)
                SessionState.SetString(k_QueuedTestsKey, JsonUtility.ToJson(queue));
        }

        // Called from Watch: starts the queued tests of the owner whose turn it is.
        static void StartQueuedTests(State state)
        {
            if (!state.IsHeld || !state.Holder.IsReserved || ActiveTests() != null || s_Run != null)
                return;
            var queue = QueuedTests();
            int index = queue.Items.FindIndex(r => state.Holder.Place.Is(r.Owner, r.Purpose));
            if (index < 0)
                return;
            var request = queue.Items[index];
            // Out of the queue only once it has the lock: a failed start stays queued for the next try.
            if (!TryAcquire(request.Turn, out _, request.TimeoutSeconds, false))
                return;
            queue.Items.RemoveAt(index);
            SessionState.SetString(k_QueuedTestsKey, JsonUtility.ToJson(queue));
            Debug.Log($"{k_Marker} Starting '{request.Owner}' queued tests '{request.Purpose}'.");
            StartTests(request);
        }

        // A run held past its time limit lapses (Load); one whose holder is gone is over too.
        static void DropLapsedTests(State state)
        {
            var request = ActiveTests();
            if (request == null || (state.IsHeld && !state.Holder.IsReserved && state.Holder.Place.Is(request.Owner, request.Purpose)))
                return;
            SetActiveTests(null);
            Append(request, "The lock lapsed or was cleared before the run finished.");
            Append(request, TestReportDoneLine);
            Debug.LogWarning($"{k_Marker} '{request.Owner}' tests '{request.Purpose}' lost the lock before they finished.");
        }

        /// <summary>Listens to every test run, from each load of the scripts on. Unity calls this; don't call it.</summary>
        [OnCodeLoaded]
        public static void ListenToTests()
        {
            if (!CloneEditor.IsClone)
                EnsureTestCallbacks();
        }

        static void EnsureTestCallbacks()
        {
            if (s_TestApi != null)
                return;
            s_TestApi = ScriptableObject.CreateInstance<TestRunnerApi>();
            s_TestApi.hideFlags = HideFlags.HideAndDontSave;
            s_TestCallbacks = new TestCallbacks();
            TestRunnerApi.RegisterTestCallback(s_TestCallbacks);
        }

        sealed class TestCallbacks : ICallbacks
        {
            public void RunStarted(ITestAdaptor testsToRun) { }

            public void RunFinished(ITestResultAdaptor result) => OnTestStepFinished(result);

            public void TestStarted(ITestAdaptor test) { }

            public void TestFinished(ITestResultAdaptor result)
            {
                if (result.HasChildren || result.TestStatus != TestStatus.Failed)
                    return;
                var request = ActiveTests();
                if (request == null || request.IsBetweenSteps)
                    return;
                string message = (result.Message ?? string.Empty).Trim().Replace("\n", " ");
                Append(request, $"- FAILED {result.FullName}: {message}");
                SetActiveTests(request);
            }
        }
    }
}
