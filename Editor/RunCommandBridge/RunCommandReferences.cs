// Only where the .asmref puts it, in Unity AI Assistant's editor assembly. Without the AI Assistant package Unity skips
// the .asmref ("will not be used") and compiles this file into the package's own assembly instead, which defines
// AGENT_COORDINATION_CORE (its asmdef's versionDefines): there it's left out, so the package compiles without the Assistant.
#if !AGENT_COORDINATION_CORE
using System.Collections.Generic;
using Unity.AI.Assistant.Editor.RunCommand;
using Unity.AI.Assistant.Utils;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination.RunCommandBridge
{
    // Compiled into Unity AI Assistant's editor assembly (Unity.AI.Assistant.Editor), through the .asmref beside it, so it
    // can reach the RunCommand compiler. RunCommand only compiles against Unity's own assemblies and those defined under
    // Assets/, and this package lives in Packages/: this adds the package's editor assembly to RunCommand's references,
    // so agents' RunCommand scripts can call PlayModeLock, SharedRefresh and the rest.
    //
    // It relies on the Assistant's internal RunCommandUtils.Builder and DynamicAssemblyBuilder.AddReferences. If an
    // Assistant update renames those, the whole Assistant editor assembly stops compiling, its MCP bridge included: delete
    // this folder, or fix the call. It uses [InitializeOnLoad] rather than the lifecycle attributes, as RunCommandUtils
    // does, so the Assistant's assembly gets no code generation it doesn't already have.
    [InitializeOnLoad]
    static class RunCommandReferences
    {
        const string k_AssemblyName = "AgentCoordination.Editor";

        // Straight away as scripts load, so agents' RunCommand scripts can use the package right after every reload. Not
        // through EditorApplication.delayCall: in this Editor it sometimes stops being called at all (seen 2026-12-19,
        // 58 callbacks stuck after a restart). RunCommandUtils starts a warm-up compile on a background thread as it
        // loads, which reads the reference list: if the two meet, only that warm-up fails, and the first real compile
        // does its work.
        static RunCommandReferences()
        {
            if (!AssetDatabase.IsAssetImportWorkerProcess())
                AddPackageAssembly();
        }

        static void AddPackageAssembly()
        {
            // The Assistant's own helpers, as its compiler uses them to find assemblies and their files.
            foreach (var assembly in AssemblyUtils.GetLoadedAssemblies())
            {
                if (assembly.IsDynamic || assembly.GetName().Name != k_AssemblyName)
                    continue;
                string path = AssemblyUtils.GetAssemblyPath(assembly);
                if (string.IsNullOrEmpty(path))
                    continue;
                RunCommandUtils.Builder.AddReferences(new List<string> { path });
                return;
            }
            Debug.LogWarning($"[AgentCoordination] {k_AssemblyName} isn't loaded, so agents' RunCommand scripts can't use it.");
        }
    }
}
#endif
