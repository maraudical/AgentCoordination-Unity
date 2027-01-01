using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentCoordination
{
    // Preferences > AI > Coordination, beside Unity AI Assistant's own pages there, laid out like them. The layout is in
    // CoordinationSettingsProvider.uxml and the styling in CoordinationSettingsProvider.uss, beside this script.
    static class CoordinationSettingsProvider
    {
        /// <summary>The page's path in Preferences.</summary>
        public const string SettingsPath = "Preferences/AI/Coordination";

        [SettingsProvider]
        static SettingsProvider CreateProvider() =>
            new SettingsProvider(SettingsPath, SettingsScope.User)
            {
                label = "Coordination",
                keywords = new[]
                {
                    "Agent", "Coordination", "Crash", "Recover", "Restart", "Play Mode Lock", "Run In Background",
                    "Interaction Mode", "Throttling", "Power", "App Nap"
                },
                activateHandler = (_, root) => BuildSafely(root)
            };

        // The page must never throw: Unity's Settings window answers an exception from a page by selecting it again, which
        // throws again, until the stack overflows and the Editor crashes (2026-12-19, when the .uxml had been reloaded
        // ahead of the script that reads it). A page that can't be built shows why instead.
        static void BuildSafely(VisualElement root)
        {
            try
            {
                Build(root);
            }
            catch (Exception e)
            {
                root.Clear();
                root.Add(new HelpBox($"The Agent Coordination settings couldn't be shown, most likely because the page's files are mid-update; it shows again after the next compile.\n{e.GetType().Name}: {e.Message}", HelpBoxMessageType.Error));
                Debug.LogException(e);
            }
        }

        static void Build(VisualElement root)
        {
            root.Clear();
            string folder = PlayModeLock.EditorFolder;
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>($"{folder}/CoordinationSettingsProvider.uxml");
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>($"{folder}/CoordinationSettingsProvider.uss");
            tree.CloneTree(root);
            if (!root.styleSheets.Contains(style))
                root.styleSheets.Add(style);

            var recoverToggle = root.Q<Toggle>("recoverFromCrashesToggle");
            recoverToggle.SetValueWithoutNotify(CoordinationSettings.RecoverFromCrashes);
            recoverToggle.RegisterValueChangedCallback(evt => CoordinationSettings.RecoverFromCrashes = evt.newValue);

            var notifyToggle = root.Q<Toggle>("notifyWhenPlayStartsToggle");
            notifyToggle.SetValueWithoutNotify(CoordinationSettings.NotifyWhenPlayStarts);
            notifyToggle.RegisterValueChangedCallback(evt => CoordinationSettings.NotifyWhenPlayStarts = evt.newValue);

            var saveScenesToggle = root.Q<Toggle>("saveScenesForRunsToggle");
            saveScenesToggle.SetValueWithoutNotify(CoordinationSettings.SaveScenesForRuns);
            saveScenesToggle.RegisterValueChangedCallback(evt => CoordinationSettings.SaveScenesForRuns = evt.newValue);

            root.Q<Button>("showCrashReportsButton").clicked += () =>
            {
                Directory.CreateDirectory(EditorLaunch.CrashReportFolder);
                EditorUtility.RevealInFinder(Path.GetFullPath(EditorLaunch.CrashReportFolder));
            };

            BuildEditorForAgents(root);
            BuildAgentInstructions(root);
            BuildEditGuard(root);
            BuildBridgePin(root);
            BuildTimings(root);
        }

        static void BuildEditGuard(VisualElement root)
        {
            var toggle = root.Q<Toggle>("editGuardToggle");
            var status = root.Q<Label>("editGuardStatusLabel");
            // Missing while the page's .uxml is older than this script.
            if (toggle == null || status == null)
                return;
            status.text = EditGuard.Describe();
            toggle.SetValueWithoutNotify(EditGuard.IsEnabled);
            toggle.RegisterValueChangedCallback(evt =>
            {
                EditGuard.IsEnabled = evt.newValue;
                status.text = EditGuard.Describe();
            });
        }

        static void BuildBridgePin(VisualElement root)
        {
            var toggle = root.Q<Toggle>("bridgePinToggle");
            var status = root.Q<Label>("bridgePinStatusLabel");
            // Missing while the page's .uxml is older than this script.
            if (toggle == null || status == null)
                return;
            status.text = BridgePin.Describe();
            toggle.SetValueWithoutNotify(BridgePin.IsEnabled);
            toggle.RegisterValueChangedCallback(evt =>
            {
                BridgePin.IsEnabled = evt.newValue;
                status.text = BridgePin.Describe();
            });
        }

        static void BuildAgentInstructions(VisualElement root)
        {
            var status = root.Q<Label>("agentRulesStatusLabel");
            status.text = AgentRules.Describe();
            root.Q<Button>("replaceAgentRulesButton").clicked += () =>
            {
                AgentRules.Sync(shouldReplaceEdited: true);
                status.text = AgentRules.Describe();
            };
        }

        // Each field shows the live value and writes straight through to it.
        static void BuildEditorForAgents(VisualElement root)
        {
            // Applies them all, then builds the page again to show the values now in force.
            root.Q<Button>("applyBestButton").clicked += () =>
            {
                EditorPower.ApplyBestForAgents();
                BuildSafely(root);
            };

            var runInBackground = root.Q<Toggle>("runInBackgroundToggle");
            runInBackground.SetValueWithoutNotify(EditorPower.RunInBackground);
            runInBackground.RegisterValueChangedCallback(evt => EditorPower.RunInBackground = evt.newValue);

            Bind(root.Q<DropdownField>("interactionModeField"),
                new List<EditorPower.InteractionMode>
                {
                    EditorPower.InteractionMode.Default, EditorPower.InteractionMode.NoThrottling,
                    EditorPower.InteractionMode.MonitorRefreshRate, EditorPower.InteractionMode.Custom
                },
                EditorPower.EditorInteractionMode, mode => EditorPower.EditorInteractionMode = mode, InteractionModeName);

            Bind(root.Q<DropdownField>("scriptChangesField"),
                new List<EditorPower.ScriptChangesWhilePlaying>
                {
                    EditorPower.ScriptChangesWhilePlaying.RecompileAndContinuePlaying,
                    EditorPower.ScriptChangesWhilePlaying.RecompileAfterFinishedPlaying,
                    EditorPower.ScriptChangesWhilePlaying.StopPlayingAndRecompile
                },
                EditorPower.ScriptChanges, value => EditorPower.ScriptChanges = value, ScriptChangesName);

            var autoRefreshWarning = root.Q<HelpBox>("autoRefreshWarning");
            void ShowAutoRefresh() =>
                autoRefreshWarning.style.display = EditorPower.AutoRefresh == EditorPower.AutoRefreshMode.Disabled ? DisplayStyle.None : DisplayStyle.Flex;
            Bind(root.Q<DropdownField>("autoRefreshField"),
                new List<EditorPower.AutoRefreshMode>
                {
                    EditorPower.AutoRefreshMode.Disabled, EditorPower.AutoRefreshMode.Enabled, EditorPower.AutoRefreshMode.EnabledOutsidePlayMode
                },
                EditorPower.AutoRefresh, value =>
                {
                    EditorPower.AutoRefresh = value;
                    ShowAutoRefresh();
                }, AutoRefreshName);
            ShowAutoRefresh();

            var domainReloadWarning = root.Q("domainReloadWarning");
            void ShowDomainReloadWarning() =>
                domainReloadWarning.style.display = EditorPower.IsDomainReloadedOnPlay ? DisplayStyle.Flex : DisplayStyle.None;
            ShowDomainReloadWarning();
            Bind(root.Q<DropdownField>("enterPlayModeField"),
                new List<EditorPower.EnterPlayModeReload>
                {
                    EditorPower.EnterPlayModeReload.DomainAndScene, EditorPower.EnterPlayModeReload.SceneOnly,
                    EditorPower.EnterPlayModeReload.DomainOnly, EditorPower.EnterPlayModeReload.Nothing
                },
                EditorPower.EnterPlayMode,
                value =>
                {
                    EditorPower.EnterPlayMode = value;
                    ShowDomainReloadWarning();
                },
                EnterPlayModeName);

            root.Q("throttlingRow").style.display = EditorPower.CanSetThrottling ? DisplayStyle.Flex : DisplayStyle.None;
            if (EditorPower.CanSetThrottling)
            {
                var label = root.Q<Label>("throttlingLabel");
#if UNITY_EDITOR_OSX
                label.text = "App Nap";
                label.tooltip = "Whether macOS may nap the Editor while it's in the background. Best for agents: Off. Applied again each time the Editor starts.";
#else
                label.tooltip = "Whether Windows may throttle the Editor's process in the background (EcoQoS, Task Manager's Efficiency mode). Best for agents: Off. Applied again each time the Editor starts.";
#endif
                Bind(root.Q<DropdownField>("throttlingField"), EditorPower.ThrottlingChoices, EditorPower.EditorThrottling,
                    value => EditorPower.EditorThrottling = value, ThrottlingName);
            }

            root.Q("powerModeRow").style.display = EditorPower.CanSetPowerMode ? DisplayStyle.Flex : DisplayStyle.None;
            if (EditorPower.CanSetPowerMode)
            {
                var modes = new List<EditorPower.PowerMode>
                {
                    EditorPower.PowerMode.BestPowerEfficiency, EditorPower.PowerMode.Balanced, EditorPower.PowerMode.BestPerformance
                };
                var current = EditorPower.SystemPowerMode;
                // A mode the list doesn't name is shown as it is, but can't be picked again once left.
                if (!modes.Contains(current))
                    modes.Insert(0, current);
                Bind(root.Q<DropdownField>("powerModeField"), modes, current, mode => EditorPower.SystemPowerMode = mode, PowerModeName);
            }
        }

        // The time limits, in the unit each field shows; stored in seconds or minutes as CoordinationSettings keeps them.
        static void BuildTimings(VisualElement root)
        {
            BindNumber(root, "lockTimeoutField", CoordinationSettings.LockTimeoutSeconds / 60f, v => CoordinationSettings.LockTimeoutSeconds = v * 60f);
            BindNumber(root, "testTimeoutField", CoordinationSettings.TestTimeoutSeconds / 60f, v => CoordinationSettings.TestTimeoutSeconds = v * 60f);
            BindNumber(root, "turnGraceField", CoordinationSettings.TurnGraceSeconds, v => CoordinationSettings.TurnGraceSeconds = v);
            BindNumber(root, "priorityRaiseField", CoordinationSettings.PriorityRaiseMinutes, v => CoordinationSettings.PriorityRaiseMinutes = v);
            BindNumber(root, "queueTimeoutField", CoordinationSettings.QueueTimeoutSeconds / 60f, v => CoordinationSettings.QueueTimeoutSeconds = v * 60f);
            BindNumber(root, "editClaimLifetimeField", CoordinationSettings.EditClaimLifetimeMinutes, v => CoordinationSettings.EditClaimLifetimeMinutes = v);
            BindNumber(root, "recoveryClaimLifetimeField", CoordinationSettings.RecoveryClaimLifetimeMinutes, v => CoordinationSettings.RecoveryClaimLifetimeMinutes = v);
            BindNumber(root, "editorHangField", CoordinationSettings.EditorHangSeconds, v => CoordinationSettings.EditorHangSeconds = v);
            BindNumber(root, "editorBusyField", CoordinationSettings.EditorBusySeconds, v => CoordinationSettings.EditorBusySeconds = v);
        }

        // Saved once the field is left (or Enter pressed), not at every keystroke.
        static void BindNumber(VisualElement root, string name, float current, Action<float> apply)
        {
            var field = root.Q<FloatField>(name);
            field.isDelayed = true;
            field.SetValueWithoutNotify(current);
            field.RegisterValueChangedCallback(evt =>
            {
                float value = Mathf.Max(0.1f, evt.newValue);
                if (!Mathf.Approximately(value, evt.newValue))
                    field.SetValueWithoutNotify(value);
                apply(value);
            });
        }

        static void Bind<T>(DropdownField field, List<T> values, T current, Action<T> apply, Func<T, string> name)
        {
            field.choices = values.ConvertAll(v => name(v));
            field.SetValueWithoutNotify(name(current));
            field.RegisterValueChangedCallback(evt =>
            {
                int index = field.choices.IndexOf(evt.newValue);
                if (index >= 0)
                    apply(values[index]);
            });
        }

        static string EnterPlayModeName(EditorPower.EnterPlayModeReload value) => value switch
        {
            EditorPower.EnterPlayModeReload.SceneOnly => "Reload Scene Only",
            EditorPower.EnterPlayModeReload.DomainOnly => "Reload Domain Only",
            EditorPower.EnterPlayModeReload.Nothing => "Do Not Reload",
            _ => "Reload Domain and Scene"
        };

        static string InteractionModeName(EditorPower.InteractionMode mode) => mode switch
        {
            EditorPower.InteractionMode.NoThrottling => "No Throttling",
            EditorPower.InteractionMode.MonitorRefreshRate => "Monitor Refresh Rate",
            EditorPower.InteractionMode.Custom => "Custom",
            _ => "Default"
        };

        static string ScriptChangesName(EditorPower.ScriptChangesWhilePlaying value) => value switch
        {
            EditorPower.ScriptChangesWhilePlaying.RecompileAfterFinishedPlaying => "Recompile After Finished Playing",
            EditorPower.ScriptChangesWhilePlaying.StopPlayingAndRecompile => "Stop Playing And Recompile",
            _ => "Recompile And Continue Playing"
        };

        static string AutoRefreshName(EditorPower.AutoRefreshMode value) => value switch
        {
            EditorPower.AutoRefreshMode.Enabled => "Enabled",
            EditorPower.AutoRefreshMode.EnabledOutsidePlayMode => "Enabled Outside Playmode",
            _ => "Disabled"
        };

        static string ThrottlingName(EditorPower.Throttling value) => value switch
        {
            EditorPower.Throttling.Off => "Off",
#if UNITY_EDITOR_OSX
            EditorPower.Throttling.On => "On",
#else
            EditorPower.Throttling.On => "On (Efficiency mode)",
#endif
            _ => "Let the system decide"
        };

        static string PowerModeName(EditorPower.PowerMode mode) => mode switch
        {
            EditorPower.PowerMode.BestPowerEfficiency => "Best power efficiency",
            EditorPower.PowerMode.Balanced => "Balanced",
            EditorPower.PowerMode.BestPerformance => "Best performance",
            _ => "Other"
        };
    }
}
