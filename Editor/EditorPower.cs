using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Scripting.LifecycleManagement;
using Debug = UnityEngine.Debug;

namespace AgentCoordination
{
    /// <summary>
    /// The Unity and system settings that decide how the Editor behaves for agents, who mostly drive it while its window
    /// isn't focused: the project's Run In Background, the Editor's Interaction Mode, Script Changes While Playing and Auto
    /// Refresh, the operating system's power throttling of the Editor process, and the system power mode. Each reads the
    /// live value and writes straight through to it. <see cref="IsDomainReloadedOnPlay"/> reports the Enter Play Mode
    /// setting the coordination code relies on.
    /// </summary>
    /// <remarks>
    /// <para>Windows: power throttling is the process's execution-speed throttling (EcoQoS, Task Manager's "Efficiency
    /// mode"), set with <c>SetProcessInformation</c>; Windows forgets it when the process ends, so a choice made here is
    /// applied again each time the Editor starts. The power mode is the power-mode overlay (Settings &gt; System &gt; Power).</para>
    /// <para>macOS (untested): power throttling is App Nap, held off with an <c>NSProcessInfo</c> activity while the
    /// Editor runs. There's no power mode to set without admin rights (<c>pmset</c>).</para>
    /// <para>Linux (untested): no per-process throttling; the power mode is the power-profiles-daemon profile
    /// (<c>powerprofilesctl</c>).</para>
    /// </remarks>
    public static partial class EditorPower
    {
        /// <summary>How the operating system may slow the Editor down while it's in the background.</summary>
        public enum Throttling
        {
            /// <summary>The system decides (Windows throttles a background process it thinks isn't doing anything useful).</summary>
            Automatic,
            /// <summary>Never throttled: best for agents.</summary>
            Off,
            /// <summary>Always throttled (Windows' Efficiency mode).</summary>
            On
        }

        /// <summary>The system's power mode, as Windows' Settings &gt; System &gt; Power names them.</summary>
        public enum PowerMode
        {
            /// <summary>A mode this list doesn't name (an older Windows slider step, a vendor's own).</summary>
            Other,
            BestPowerEfficiency,
            Balanced,
            /// <summary>Best for agents.</summary>
            BestPerformance
        }

        /// <summary>The Editor's Interaction Mode (Preferences &gt; General), in Unity's own order.</summary>
        public enum InteractionMode
        {
            /// <summary>The Editor idles up to 4 ms per frame.</summary>
            Default,
            /// <summary>The Editor doesn't idle: best for agents.</summary>
            NoThrottling,
            /// <summary>The Editor idles up to the monitor's refresh interval.</summary>
            MonitorRefreshRate,
            /// <summary>The Editor idles as long as Preferences &gt; General sets.</summary>
            Custom
        }

        /// <summary>Preferences &gt; General &gt; Script Changes While Playing, in Unity's own order.</summary>
        public enum ScriptChangesWhilePlaying
        {
            /// <summary>Recompile and reload in play mode: breaks a run under way.</summary>
            RecompileAndContinuePlaying,
            /// <summary>Hold the compile until play mode ends: best for agents.</summary>
            RecompileAfterFinishedPlaying,
            /// <summary>End play mode to recompile: ends a run under way.</summary>
            StopPlayingAndRecompile
        }

        /// <summary>What entering play mode reloads (Project Settings &gt; Editor &gt; Enter Play Mode Settings).</summary>
        public enum EnterPlayModeReload
        {
            DomainAndScene,
            /// <summary>Best for agents (with <see cref="Nothing"/>): no domain reload.</summary>
            SceneOnly,
            DomainOnly,
            Nothing
        }

        /// <summary>
        /// What entering play mode reloads: a project setting, shared with everyone through version control. The coordination
        /// code (and this project's static-cleanup rules) expect no domain reload: a reload would drop a run in progress.
        /// </summary>
        public static EnterPlayModeReload EnterPlayMode
        {
            get
            {
                bool isDomainReloaded = IsDomainReloadedOnPlay;
                bool isSceneReloaded = !AreEnterPlayModeOptionsOn() || (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableSceneReload) == 0;
                return isDomainReloaded
                    ? isSceneReloaded ? EnterPlayModeReload.DomainAndScene : EnterPlayModeReload.DomainOnly
                    : isSceneReloaded ? EnterPlayModeReload.SceneOnly : EnterPlayModeReload.Nothing;
            }
            set
            {
                var options = EnterPlayModeOptions.None;
                if (value is EnterPlayModeReload.SceneOnly or EnterPlayModeReload.Nothing)
                    options |= EnterPlayModeOptions.DisableDomainReload;
                if (value is EnterPlayModeReload.DomainOnly or EnterPlayModeReload.Nothing)
                    options |= EnterPlayModeOptions.DisableSceneReload;
                // Older Editors only use the options while their (since retired) switch is on.
                var isEnabled = typeof(EditorSettings).GetProperty("enterPlayModeOptionsEnabled", k_AnyStatic);
                if (isEnabled is { CanWrite: true })
                    isEnabled.SetValue(null, options != EnterPlayModeOptions.None);
                EditorSettings.enterPlayModeOptions = options;
            }
        }

        static bool AreEnterPlayModeOptionsOn()
        {
            var isEnabled = typeof(EditorSettings).GetProperty("enterPlayModeOptionsEnabled", k_AnyStatic);
            return isEnabled == null || isEnabled.GetValue(null) is not false;
        }

        /// <summary>Preferences &gt; Asset Pipeline &gt; Auto Refresh, in Unity's own order.</summary>
        public enum AutoRefreshMode
        {
            /// <summary>Nothing imports until someone asks (SharedRefresh): what the coordination relies on.</summary>
            Disabled,
            Enabled,
            EnabledOutsidePlayMode
        }

        const string k_Marker = "[AgentCoordination]";
        // Unity's own EditorPrefs keys for these Preferences.
        const string k_InteractionModeKey = "InteractionMode";
        const string k_ScriptChangesKey = "ScriptCompilationDuringPlay";
        const string k_AutoRefreshKey = "kAutoRefreshMode";
        const BindingFlags k_AnyStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        /// <summary>The project's Run In Background (Player settings): keeps play mode running while the Editor isn't focused.</summary>
        public static bool RunInBackground
        {
            get => PlayerSettings.runInBackground;
            set => PlayerSettings.runInBackground = value;
        }

        /// <summary>The Editor's Interaction Mode (Preferences &gt; General), for this user.</summary>
        public static InteractionMode EditorInteractionMode
        {
            get => (InteractionMode)Math.Clamp(EditorPrefs.GetInt(k_InteractionModeKey, 0), 0, (int)InteractionMode.Custom);
            set
            {
                EditorPrefs.SetInt(k_InteractionModeKey, (int)value);
                // What Preferences > General calls after a change, so it takes effect now rather than at the next start.
                typeof(EditorApplication).GetMethod("UpdateInteractionModeSettings", k_AnyStatic)?.Invoke(null, null);
            }
        }

        /// <summary>What the Editor does with script changes in play mode (Preferences &gt; General), for this user.</summary>
        public static ScriptChangesWhilePlaying ScriptChanges
        {
            get => (ScriptChangesWhilePlaying)Math.Clamp(EditorPrefs.GetInt(k_ScriptChangesKey, 0), 0, (int)ScriptChangesWhilePlaying.StopPlayingAndRecompile);
            set => EditorPrefs.SetInt(k_ScriptChangesKey, (int)value);
        }

        /// <summary>Whether the Editor imports changed files by itself (Preferences &gt; Asset Pipeline), for this user.</summary>
        public static AutoRefreshMode AutoRefresh
        {
            get => (AutoRefreshMode)Math.Clamp(EditorPrefs.GetInt(k_AutoRefreshKey, (int)AutoRefreshMode.Enabled), 0, (int)AutoRefreshMode.EnabledOutsidePlayMode);
            set
            {
                // Preferences > Asset Pipeline sets it through an internal property that also tells the asset database; the
                // preference alone takes effect at the next start.
                var property = AutoRefreshPreference();
                if (property != null)
                    property.SetValue(null, Enum.ToObject(property.PropertyType, (int)value));
                else
                    EditorPrefs.SetInt(k_AutoRefreshKey, (int)value);
            }
        }

        static PropertyInfo AutoRefreshPreference()
        {
            Type[] types;
            try
            {
                types = typeof(EditorApplication).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types;
            }
            foreach (var type in types)
            {
                var property = type?.GetProperty("AutoRefreshModeEditorPref", k_AnyStatic);
                if (property is { CanWrite: true } && property.PropertyType.IsEnum)
                    return property;
            }
            return null;
        }

        /// <summary>
        /// True when entering play mode reloads the domain (Project Settings &gt; Editor &gt; Enter Play Mode Settings). The
        /// coordination code and this project's static-cleanup rules expect it not to.
        /// </summary>
        public static bool IsDomainReloadedOnPlay
        {
            get
            {
                // Older Editors only use the options while this (since retired) switch is on.
                var isEnabled = typeof(EditorSettings).GetProperty("enterPlayModeOptionsEnabled", k_AnyStatic);
                if (isEnabled != null && isEnabled.GetValue(null) is false)
                    return true;
                return (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) == 0;
            }
        }

        /// <summary>Whether this platform lets the Editor's power throttling be set (Windows, macOS).</summary>
        public static bool CanSetThrottling =>
#if UNITY_EDITOR_WIN || UNITY_EDITOR_OSX
            true;
#else
            false;
#endif

        /// <summary>The throttling choices this platform has (macOS has no "always on").</summary>
        public static List<Throttling> ThrottlingChoices =>
#if UNITY_EDITOR_OSX
            new List<Throttling> { Throttling.Automatic, Throttling.Off };
#else
            new List<Throttling> { Throttling.Automatic, Throttling.Off, Throttling.On };
#endif

        /// <summary>
        /// The Editor process's power throttling, as it is now. Setting it applies it at once and keeps it for later
        /// starts (<see cref="CoordinationSettings.EditorThrottling"/>).
        /// </summary>
        public static Throttling EditorThrottling
        {
            get => ReadThrottling();
            set
            {
                if (TryApplyThrottling(value))
                    CoordinationSettings.EditorThrottling = value;
            }
        }

        /// <summary>Whether this platform lets the system power mode be set (Windows, Linux).</summary>
        public static bool CanSetPowerMode =>
#if UNITY_EDITOR_WIN || UNITY_EDITOR_LINUX
            true;
#else
            false;
#endif

        /// <summary>
        /// Sets everything on the settings page to its best value for agents: Run In Background on, Interaction Mode No
        /// Throttling, Script Changes While Playing to Recompile After Finished Playing, Auto Refresh off, and, where the
        /// platform allows, power throttling off and the power mode at Best performance.
        /// </summary>
        public static void ApplyBestForAgents()
        {
            RunInBackground = true;
            EditorInteractionMode = InteractionMode.NoThrottling;
            ScriptChanges = ScriptChangesWhilePlaying.RecompileAfterFinishedPlaying;
            AutoRefresh = AutoRefreshMode.Disabled;
            // Keeps the scene choice; only the domain reload goes.
            if (EnterPlayMode == EnterPlayModeReload.DomainAndScene)
                EnterPlayMode = EnterPlayModeReload.SceneOnly;
            else if (EnterPlayMode == EnterPlayModeReload.DomainOnly)
                EnterPlayMode = EnterPlayModeReload.Nothing;
            if (CanSetThrottling)
                EditorThrottling = Throttling.Off;
            if (CanSetPowerMode)
                SystemPowerMode = PowerMode.BestPerformance;
        }

        /// <summary>The settings <see cref="ApplyBestForAgents"/> would change, by name, each with its value now; empty when all are at their best.</summary>
        public static List<string> NotBestForAgents()
        {
            var differences = new List<string>();
            if (!RunInBackground)
                differences.Add("Run In Background: off");
            if (EditorInteractionMode != InteractionMode.NoThrottling)
                differences.Add($"Interaction Mode: {EditorInteractionMode}");
            if (ScriptChanges != ScriptChangesWhilePlaying.RecompileAfterFinishedPlaying)
                differences.Add($"Script Changes While Playing: {ScriptChanges}");
            if (AutoRefresh != AutoRefreshMode.Disabled)
                differences.Add($"Auto Refresh: {AutoRefresh}");
            if (IsDomainReloadedOnPlay)
                differences.Add($"Enter Play Mode: {EnterPlayMode}");
            if (CanSetThrottling && EditorThrottling != Throttling.Off)
                differences.Add($"Power throttling: {EditorThrottling}");
            if (CanSetPowerMode && SystemPowerMode != PowerMode.BestPerformance)
                differences.Add($"Power mode: {SystemPowerMode}");
            return differences;
        }

        /// <summary>True when everything on the settings page is at its best value for agents.</summary>
        public static bool IsBestForAgents => NotBestForAgents().Count == 0;

        /// <summary>
        /// True when an agent should ask the person whether to apply the best settings for agents: they aren't all at their
        /// best, and the person hasn't said they'd rather keep their own (<see cref="CoordinationSettings.SuggestBestSettings"/>).
        /// </summary>
        public static bool ShouldSuggestBestSettings => CoordinationSettings.SuggestBestSettings && !IsBestForAgents;

        /// <summary>The system's power mode now. Setting it changes it for the whole machine, as Windows' own setting does.</summary>
        public static PowerMode SystemPowerMode
        {
            get => ReadPowerMode();
            set => TryApplyPowerMode(value);
        }

        /// <summary>Applies the power throttling picked on the settings page, each time the Editor starts. Unity calls this.</summary>
        [OnCodeLoaded]
        public static void ApplySavedThrottling()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || UnityEngine.Application.isBatchMode || CloneEditor.IsClone)
                return;
            if (CoordinationSettings.EditorThrottling is { } saved && ReadThrottling() != saved)
                TryApplyThrottling(saved);
        }

#if UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessPowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, PROCESS_POWER_THROTTLING_CURRENT_VERSION and
        // PROCESS_POWER_THROTTLING_EXECUTION_SPEED.
        const int k_ProcessPowerThrottling = 4;
        const uint k_ThrottlingVersion = 1;
        const uint k_ExecutionSpeed = 0x1;

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessInformation(IntPtr process, int infoClass, ref ProcessPowerThrottlingState info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessInformation(IntPtr process, int infoClass, ref ProcessPowerThrottlingState info, uint size);

        // The power-mode overlays (Settings > System > Power > Power mode); the empty one is Balanced. Windows only applies
        // them on the Balanced power plan: on the others the plan itself decides (and Settings hides the slider).
        static readonly Guid k_BestPowerEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        static readonly Guid k_BestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        [DllImport("powrprof.dll")]
        static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

        [DllImport("powrprof.dll")]
        static extern uint PowerSetActiveOverlayScheme(Guid overlay);

        // The built-in power plans (powercfg /list).
        static readonly Guid k_BalancedPlan = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        static readonly Guid k_HighPerformancePlan = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        static readonly Guid k_UltimatePerformancePlan = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61");
        static readonly Guid k_PowerSaverPlan = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");

        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        static Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != 0 || pointer == IntPtr.Zero)
                return null;
            try
            {
                return Marshal.PtrToStructure<Guid>(pointer);
            }
            finally
            {
                LocalFree(pointer);
            }
        }

        // The mode a built-in plan other than Balanced gives, whatever the overlay says; null on Balanced or a custom plan.
        static PowerMode? PlanMode(Guid? plan)
        {
            if (plan == k_HighPerformancePlan || plan == k_UltimatePerformancePlan)
                return PowerMode.BestPerformance;
            if (plan == k_PowerSaverPlan)
                return PowerMode.BestPowerEfficiency;
            return null;
        }

        static Throttling ReadThrottling()
        {
            var state = new ProcessPowerThrottlingState { Version = k_ThrottlingVersion };
            if (!GetProcessInformation(GetCurrentProcess(), k_ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                return CoordinationSettings.EditorThrottling ?? Throttling.Automatic;
            if ((state.ControlMask & k_ExecutionSpeed) == 0)
                return Throttling.Automatic;
            return (state.StateMask & k_ExecutionSpeed) != 0 ? Throttling.On : Throttling.Off;
        }

        static bool TryApplyThrottling(Throttling value)
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = k_ThrottlingVersion,
                ControlMask = value == Throttling.Automatic ? 0 : k_ExecutionSpeed,
                StateMask = value == Throttling.On ? k_ExecutionSpeed : 0
            };
            if (SetProcessInformation(GetCurrentProcess(), k_ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
                return true;
            Debug.LogWarning($"{k_Marker} Couldn't set the Editor's power throttling (error {Marshal.GetLastWin32Error()}).");
            return false;
        }

        static PowerMode ReadPowerMode()
        {
            if (PlanMode(ActivePlan()) is { } planMode)
                return planMode;
            if (PowerGetEffectiveOverlayScheme(out var overlay) != 0)
                return PowerMode.Other;
            if (overlay == Guid.Empty)
                return PowerMode.Balanced;
            if (overlay == k_BestPerformance)
                return PowerMode.BestPerformance;
            return overlay == k_BestPowerEfficiency ? PowerMode.BestPowerEfficiency : PowerMode.Other;
        }

        static bool TryApplyPowerMode(PowerMode value)
        {
            var overlay = value switch
            {
                PowerMode.BestPerformance => k_BestPerformance,
                PowerMode.BestPowerEfficiency => k_BestPowerEfficiency,
                PowerMode.Balanced => Guid.Empty,
                _ => (Guid?)null
            };
            if (overlay == null)
                return false;
            // On High performance, Ultimate performance or Power saver the overlay does nothing: unless the plan already
            // gives this mode, go back to the Balanced plan, where it applies.
            var plan = ActivePlan();
            if (PlanMode(plan) is { } planMode)
            {
                if (planMode == value)
                    return true;
                var balanced = k_BalancedPlan;
                uint planError = PowerSetActiveScheme(IntPtr.Zero, ref balanced);
                if (planError != 0)
                {
                    Debug.LogWarning($"{k_Marker} Couldn't switch to the Balanced power plan to set the power mode (error {planError}).");
                    return false;
                }
            }
            uint error = PowerSetActiveOverlayScheme(overlay.Value);
            if (error == 0)
                return true;
            Debug.LogWarning($"{k_Marker} Couldn't set the power mode (error {error}).");
            return false;
        }
#elif UNITY_EDITOR_OSX
        // App Nap is held off by an NSProcessInfo activity, kept for as long as the Editor runs: across play mode and
        // script reloads alike (a reload loses this field but not the activity, which then lasts until the Editor quits).
        [NoAutoStaticsCleanup]
        static IntPtr s_AppNapActivity;

        const string k_ObjC = "/usr/lib/libobjc.A.dylib";
        // NSActivityUserInitiatedAllowingIdleSystemSleep | NSActivityLatencyCritical.
        const ulong k_ActivityOptions = 0x00EFFFFFUL | 0xFF00000000UL;

        [DllImport(k_ObjC)]
        static extern IntPtr objc_getClass(string name);

        [DllImport(k_ObjC)]
        static extern IntPtr sel_registerName(string name);

        [DllImport(k_ObjC, EntryPoint = "objc_msgSend")]
        static extern IntPtr SendMessage(IntPtr receiver, IntPtr selector);

        [DllImport(k_ObjC, EntryPoint = "objc_msgSend")]
        static extern IntPtr SendMessageWithText(IntPtr receiver, IntPtr selector, string text);

        [DllImport(k_ObjC, EntryPoint = "objc_msgSend")]
        static extern IntPtr SendMessageWithActivity(IntPtr receiver, IntPtr selector, ulong options, IntPtr reason);

        [DllImport(k_ObjC, EntryPoint = "objc_msgSend")]
        static extern void SendMessageWithObject(IntPtr receiver, IntPtr selector, IntPtr argument);

        static IntPtr ProcessInfo() => SendMessage(objc_getClass("NSProcessInfo"), sel_registerName("processInfo"));

        static Throttling ReadThrottling() => s_AppNapActivity != IntPtr.Zero ? Throttling.Off : Throttling.Automatic;

        static bool TryApplyThrottling(Throttling value)
        {
            try
            {
                if (value == Throttling.Off && s_AppNapActivity == IntPtr.Zero)
                {
                    var reason = SendMessageWithText(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"),
                        "Agents drive this Editor while it's in the background");
                    var activity = SendMessageWithActivity(ProcessInfo(), sel_registerName("beginActivityWithOptions:reason:"), k_ActivityOptions, reason);
                    s_AppNapActivity = SendMessage(activity, sel_registerName("retain"));
                }
                else if (value != Throttling.Off && s_AppNapActivity != IntPtr.Zero)
                {
                    SendMessageWithObject(ProcessInfo(), sel_registerName("endActivity:"), s_AppNapActivity);
                    SendMessage(s_AppNapActivity, sel_registerName("release"));
                    s_AppNapActivity = IntPtr.Zero;
                }
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{k_Marker} Couldn't change App Nap for the Editor: {e.Message}");
                return false;
            }
        }

        static PowerMode ReadPowerMode() => PowerMode.Other;

        static bool TryApplyPowerMode(PowerMode value) => false;
#elif UNITY_EDITOR_LINUX
        static Throttling ReadThrottling() => Throttling.Automatic;

        static bool TryApplyThrottling(Throttling value) => false;

        static PowerMode ReadPowerMode() =>
            RunPowerProfiles("get")?.Trim() switch
            {
                "performance" => PowerMode.BestPerformance,
                "balanced" => PowerMode.Balanced,
                "power-saver" => PowerMode.BestPowerEfficiency,
                _ => PowerMode.Other
            };

        static bool TryApplyPowerMode(PowerMode value)
        {
            string profile = value switch
            {
                PowerMode.BestPerformance => "performance",
                PowerMode.Balanced => "balanced",
                PowerMode.BestPowerEfficiency => "power-saver",
                _ => null
            };
            return profile != null && RunPowerProfiles($"set {profile}") != null;
        }

        // power-profiles-daemon's command line tool; null when it isn't there or fails.
        static string RunPowerProfiles(string arguments)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo("powerprofilesctl", arguments)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                });
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(5000);
                return process.ExitCode == 0 ? output : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{k_Marker} powerprofilesctl {arguments} failed: {e.Message}");
                return null;
            }
        }
#else
        static Throttling ReadThrottling() => Throttling.Automatic;

        static bool TryApplyThrottling(Throttling value) => false;

        static PowerMode ReadPowerMode() => PowerMode.Other;

        static bool TryApplyPowerMode(PowerMode value) => false;
#endif
    }
}
