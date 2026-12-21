#if AGENT_COORDINATION_AI_ASSISTANT
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Unity.AI.MCP.Editor.Helpers;
using Unity.AI.MCP.Editor.ToolRegistry;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using AssistantRunCommand = Unity.AI.MCP.Editor.Tools.RunCommand;
using Debug = UnityEngine.Debug;

namespace AgentCoordination
{
    /// <summary>
    /// Stands in for the <c>RunCommand</c> of Unity's AI Assistant, and does the same without its
    /// <c>AssetDatabase.Refresh()</c> before every call. That refresh imports and compiles every script changed on disk,
    /// other sessions' half-written ones included, with no regard for the line, edit claims or runs waiting to start.
    /// Scripts load through <see cref="SharedRefresh"/> instead; an answer names the ones that aren't loaded yet.
    /// </summary>
    /// <remarks>
    /// The steps it needs are internal to the Assistant, so they're looked up by name as scripts load. If an Assistant
    /// update moves one, nothing is replaced: Unity's own RunCommand stays, and the console says so.
    /// </remarks>
    sealed partial class RunCommandWithoutRefresh : IUnityMcpTool
    {
        const string k_ToolsAssembly = "Unity.AI.Assistant.Tools.Editor";
        const string k_FunctionId = "Unity.RunCommand";
        const double k_ReadyTimeoutSeconds = 120;

        readonly MethodInfo m_Validate;
        readonly MethodInfo m_CreateContext;
        readonly MethodInfo m_Execute;

        RunCommandWithoutRefresh(MethodInfo validate, MethodInfo createContext, MethodInfo execute)
        {
            m_Validate = validate;
            m_CreateContext = createContext;
            m_Execute = execute;
        }

        /// <summary>Takes RunCommand's place as scripts load, and again whenever the Assistant finds its tools anew.</summary>
        [OnCodeLoaded]
        public static void ReplaceOnLoad()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || UnityEngine.Application.isBatchMode)
                return;
            if (!TryCreate(out var tool, out string missing))
            {
                Debug.LogWarning($"[AgentCoordination] Unity's own RunCommand stays in place, because this version of the AI Assistant has no {missing}. " +
                                 "It refreshes the project before every call, which compiles every session's changed scripts out of turn.");
                return;
            }
            // The Assistant may look for its tools after this runs, which clears the list.
            McpToolRegistry.ToolsChanged += change =>
            {
                if (change.ChangeType == McpToolRegistry.ToolChangeType.Refreshed)
                    tool.Register();
            };
            tool.Register();
        }

        /// <summary>Finds the Assistant's own steps. False, naming the first one it can't find, when they've changed.</summary>
        internal static bool TryCreate(out RunCommandWithoutRefresh tool, out string missing)
        {
            tool = null;
            var validate = Find($"{k_ToolsAssembly}.RunCommandValidatorTool, {k_ToolsAssembly}", "RunCommandValidator", typeof(string));
            var createContext = Find("Unity.AI.Assistant.FunctionCalling.ToolExecutionContextFactory, Unity.AI.Assistant.Runtime",
                "CreateForExternalCall", typeof(string), typeof(JObject));
            var execute = createContext == null
                ? null
                : Find($"{k_ToolsAssembly}.RunCommandTool, {k_ToolsAssembly}", "ExecuteCommand", createContext.ReturnType, typeof(string), typeof(string));

            missing = !HasFields(validate?.ReturnType, "IsCompilationSuccessful", "CompilationLogs", "LocalFixedCode") ? "RunCommandValidator"
                : createContext == null ? "CreateForExternalCall"
                : !HasFields(ResultTypeOf(execute), "IsExecutionSuccessful", "ExecutionId", "ExecutionLogs") ? "ExecuteCommand"
                : null;
            if (missing != null)
                return false;
            tool = new RunCommandWithoutRefresh(validate, createContext, execute);
            return true;
        }

        void Register() =>
            McpToolRegistry.RegisterTool(AssistantRunCommand.ToolName, this, AssistantRunCommand.Description, enabledByDefault: true,
                groups: new[] { "core", "scripting" });

        /// <inheritdoc/>
        public object GetInputSchema() => new
        {
            type = "object",
            properties = new
            {
                Code = new { type = "string", description = "The C# script code to compile and execute. Should implement IRunCommand interface or be a valid C# script." },
                Title = new { type = "string", description = "Optional title for the execution command" }
            },
            required = new[] { "Code" }
        };

        /// <inheritdoc/>
        public object GetOutputSchema() => AssistantRunCommand.GetOutputSchema();

        /// <summary>Compiles and runs the code, answering as the Assistant's own RunCommand does.</summary>
        public async Task<object> ExecuteAsync(object parameters)
        {
            var given = parameters as JObject;
            string code = Text(given, "Code");
            string title = Text(given, "Title");
            if (string.IsNullOrWhiteSpace(code))
                return Response.Error("CODE_REQUIRED: code parameter cannot be empty.");

            try
            {
                if (!await IsReadyAsync())
                    return Response.Error("COMPILATION_IN_PROGRESS: Unity is still compiling scripts after waiting. Retry after a few seconds.",
                        new { isCompiling = true });

                object checkedCode = m_Validate.Invoke(null, new object[] { code });
                var compilationLogs = Field<string>(checkedCode, "CompilationLogs");
                var localFixedCode = Field<string>(checkedCode, "LocalFixedCode");
                if (!Field<bool>(checkedCode, "IsCompilationSuccessful"))
                    return Response.Error("COMPILATION_FAILED: Code failed to compile." + UnloadedScripts(),
                        new { isCompilationSuccessful = false, isExecutionSuccessful = false, compilationLogs, localFixedCode });

                // Looked up before the code runs: what it changes itself isn't news to whoever sent it.
                string unloaded = UnloadedScripts();
                object context = m_CreateContext.Invoke(null, new object[] { k_FunctionId, new JObject { ["code"] = code, ["title"] = title } });
                var running = (Task)m_Execute.Invoke(null, new[] { context, code, title });
                await running;
                object ran = running.GetType().GetProperty("Result").GetValue(running);

                bool isSuccessful = Field<bool>(ran, "IsExecutionSuccessful");
                string message = (isSuccessful ? "Command executed successfully." : "Command execution failed.") + unloaded;
                return Response.Success(message, new
                {
                    isCompilationSuccessful = true,
                    isExecutionSuccessful = isSuccessful,
                    executionId = Field<int>(ran, "ExecutionId"),
                    compilationLogs,
                    executionLogs = Field<string>(ran, "ExecutionLogs"),
                    localFixedCode,
                    result = message
                });
            }
            catch (Exception e)
            {
                var cause = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                return Response.Error($"UNEXPECTED_ERROR: {cause.Message}");
            }
        }

        /// <summary>What to add to an answer while scripts changed on disk aren't loaded, or nothing.</summary>
        internal static string UnloadedScripts() =>
            PlayModeLock.HasPendingScriptChanges(out string scripts)
                ? $" Scripts changed on disk aren't loaded yet ({scripts}), so this ran against the last ones that were. " +
                  "If any are yours and finished, load them with SharedRefresh.TryRefresh(owner)."
                : string.Empty;

        // Waits for a compile or import that's already going. False when it's still going at the time limit.
        static Task<bool> IsReadyAsync()
        {
            if (!IsBusy())
                return Task.FromResult(true);

            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waited = Stopwatch.StartNew();
            EditorApplication.update += Check;
            return done.Task;

            void Check()
            {
                bool isBusy = IsBusy();
                if (isBusy && waited.Elapsed.TotalSeconds < k_ReadyTimeoutSeconds)
                    return;
                EditorApplication.update -= Check;
                done.TrySetResult(!isBusy);
            }
        }

        static bool IsBusy() => EditorApplication.isCompiling || EditorApplication.isUpdating;

        static MethodInfo Find(string type, string method, params Type[] parameters) =>
            Type.GetType(type)?.GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null);

        // What a method returning Task<T> comes back with.
        static Type ResultTypeOf(MethodInfo method) =>
            method != null && method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)
                ? method.ReturnType.GetGenericArguments()[0]
                : null;

        static bool HasFields(Type type, params string[] names) =>
            type != null && Array.TrueForAll(names, name => type.GetField(name) != null);

        static T Field<T>(object from, string name) => (T)from.GetType().GetField(name).GetValue(from);

        static string Text(JObject parameters, string name) =>
            parameters != null && parameters.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out var value) ? (string)value ?? string.Empty : string.Empty;
    }
}
#endif
