using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AgentCoordination
{
    // Which AI is behind a lock owner, for the toolbar's icon. Remembered per owner from each call: the AI the caller
    // names (the agent argument of TryAcquire, TryRun and TryRunTests), else the one making the call when that can be
    // told (see DetectCallingAgent); otherwise guessed from the owner's own name; anything unknown gets the generic icon.
    public static partial class PlayModeLock
    {
        /// <summary>An AI the toolbar has an icon for.</summary>
        public sealed class Agent
        {
            /// <summary>The name shown in the tooltip.</summary>
            public readonly string Name;
            /// <summary>The icon's file name in <see cref="AgentIconFolder"/>, without "-light" / "-dark" or ".png".</summary>
            public readonly string IconName;
            readonly string[] m_Keywords;

            public Agent(string name, string iconName, params string[] keywords)
            {
                Name = name;
                IconName = iconName;
                m_Keywords = keywords;
            }

            /// <summary>
            /// True when a word of <paramref name="words"/> (from <see cref="Words"/>) starts with one of its keywords. A keyword
            /// ending in a space is a whole word: "amp " is "Amp" or "Amp Code", never "Ramp" or "Amplitude".
            /// </summary>
            public bool Matches(string words)
            {
                foreach (string keyword in m_Keywords)
                {
                    if (words.Contains(" " + keyword, StringComparison.Ordinal))
                        return true;
                }
                return false;
            }

            public override string ToString() => Name;
        }

        // An owner and its AI, remembered in the lock's state file.
        [Serializable]
        sealed class OwnerAgent
        {
            public string Owner;
            public string Agent;
            public long NamedUtcTicks;
            // True when worked out from the call rather than named by the caller; a named one is never replaced by it.
            public bool IsDetected;
        }

        /// <summary>Where the agent icons are: <c>&lt;icon&gt;-light.png</c> and <c>&lt;icon&gt;-dark.png</c> for the two Editor skins, or one <c>&lt;icon&gt;.png</c> for both.</summary>
        public static string AgentIconFolder => EditorFolder + "/Icons/Agents";

        /// <summary>The package's name, and its folder as the Asset Database sees it (<c>Packages/&lt;name&gt;</c>).</summary>
        public const string PackageName = "com.maraudical.agent-coordination";

        /// <summary>The package's folder as a project path, wherever it was installed from (embedded, git or local).</summary>
        public const string PackageFolder = "Packages/" + PackageName;

        /// <summary>The folder of these scripts, as a project path.</summary>
        public const string EditorFolder = PackageFolder + "/Editor";

        /// <summary>
        /// The AIs with an icon, checked in this order: tools first (an agent named "Copilot (GPT-5)" is Copilot), then
        /// model families.
        /// </summary>
        public static readonly IReadOnlyList<Agent> KnownAgents = new[]
        {
            new Agent("Antigravity", "antigravity", "antigravity"),
            new Agent("GitHub Copilot", "copilot", "copilot"),
            new Agent("Cursor", "cursor", "cursor"),
            new Agent("Windsurf", "windsurf", "windsurf", "codeium"),
            new Agent("Kiro", "kiro", "kiro"),
            new Agent("Cline", "cline", "cline"),
            new Agent("Roo Code", "roocode", "roo code", "roocode", "roo "),
            new Agent("Kilo Code", "kilocode", "kilo code", "kilocode", "kilo "),
            new Agent("Junie", "junie", "junie", "jetbrains"),
            new Agent("Amazon Q", "aws", "amazon q ", "amazonq", "q developer", "aws "),
            new Agent("Trae", "trae", "trae "),
            new Agent("Amp", "amp", "amp ", "ampcode", "sourcegraph"),
            new Agent("Goose", "goose", "goose "),
            new Agent("OpenCode", "opencode", "opencode", "open code"),
            new Agent("Devin", "devin", "devin "),
            new Agent("Unity AI", "unity", "unity ai", "unityai", "unity assistant"),
            new Agent("Claude", "claude", "claude", "anthropic"),
            new Agent("Codex", "openai", "codex", "openai", "chatgpt", "gpt"),
            new Agent("Gemini", "gemini", "gemini"),
            new Agent("Grok", "grok", "grok", "xai"),
            new Agent("DeepSeek", "deepseek", "deepseek"),
            new Agent("Qwen", "qwen", "qwen"),
            new Agent("Mistral", "mistral", "mistral", "devstral", "codestral", "le chat ", "lechat"),
            new Agent("Kimi", "kimi", "kimi", "moonshot"),
            new Agent("GLM", "zai", "glm", "chatglm", "zhipu", "z ai ", "zai "),
            new Agent("Llama", "meta", "llama", "meta ai", "metaai"),
            new Agent("Perplexity", "perplexity", "perplexity"),
        };

        /// <summary>Any AI without an icon of its own.</summary>
        public static readonly Agent OtherAgent = new Agent("Other AI", "other");

        // How long an owner's named agent is remembered after it last said so.
        const double k_AgentMemoryHours = 24;

        static readonly Dictionary<string, Texture2D> s_AgentIcons = new Dictionary<string, Texture2D>();

        /// <summary>
        /// The known AI that <paramref name="name"/> (an agent or session name) points to, or null. Matched at the start
        /// of a word, ignoring case and punctuation, with camel case split or not: "Claude Code", "claude-code",
        /// "MyClaudeRun", "GPT-5" and "DeepSeek" all match.
        /// </summary>
        public static Agent IdentifyAgent(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            // Split at camel case for "MyClaudeRun", and not for a name written in camel case itself ("DeepSeek", "ChatGPT").
            string words = Words(name, shouldSplitCamelCase: true);
            string wholeWords = Words(name, shouldSplitCamelCase: false);
            foreach (var agent in KnownAgents)
            {
                if (agent.Matches(words) || agent.Matches(wholeWords))
                    return agent;
            }
            return null;
        }

        /// <summary>
        /// The AI behind <paramref name="owner"/>: the one remembered from its calls (<see cref="OtherAgent"/> for an AI
        /// without an icon, or one that couldn't be told apart), else a guess from its own name; null when nothing says
        /// an AI is behind it (a person's run).
        /// </summary>
        public static Agent AgentOf(string owner) => AgentOf(Load(), owner, out _, out _);

        /// <summary>
        /// The name to show for the AI behind <paramref name="owner"/>: a known AI's name, the name the caller gave for one
        /// without an icon ("Mistral"), or <see cref="OtherAgent"/>'s when nothing says.
        /// </summary>
        public static string AgentNameOf(string owner)
        {
            var agent = AgentOf(Load(), owner, out string name, out _);
            return agent == null || string.IsNullOrWhiteSpace(name) ? OtherAgent.Name : name;
        }

        // Also gives the AI's name to show (what the caller named it, for one without an icon) and how it was told.
        static Agent AgentOf(State state, string owner, out string name, out string how)
        {
            var known = state.Agents.Find(a => a.Owner == owner);
            var guessed = IdentifyAgent(owner);
            // An AI that couldn't be told apart when it called is better told by an AI's name in its session name.
            if (known != null && known.IsDetected && guessed != null && IdentifyAgent(known.Agent) == null)
                known = null;
            if (known != null && !string.IsNullOrWhiteSpace(known.Agent))
            {
                var agent = IdentifyAgent(known.Agent) ?? OtherAgent;
                name = agent == OtherAgent && !known.IsDetected ? known.Agent : agent.Name;
                if (!known.IsDetected)
                    how = $"{name}, named by the caller";
                else if (agent == OtherAgent)
                    how = "an AI app over MCP, but the connected apps are different AIs (pass agent: to say which)";
                else
                    how = $"{name}: every AI app connected over MCP when it called was {name}";
                return agent;
            }
            name = guessed?.Name;
            how = guessed != null ? $"{guessed.Name}, guessed from the session name" : "none";
            return guessed;
        }

        /// <summary>
        /// The icon for <paramref name="agent"/> in the current Editor skin; the grey robot if its file is missing, or for
        /// no agent at all.
        /// </summary>
        public static Texture2D IconOf(Agent agent)
        {
            agent ??= OtherAgent;
            string key = agent.IconName + (EditorGUIUtility.isProSkin ? "-dark" : "-light");
            if (s_AgentIcons.TryGetValue(key, out var icon) && icon != null)
                return icon;
            icon = AssetDatabase.LoadAssetAtPath<Texture2D>($"{AgentIconFolder}/{key}.png");
            if (icon == null)
                icon = AssetDatabase.LoadAssetAtPath<Texture2D>($"{AgentIconFolder}/{agent.IconName}.png");
            // An AI whose logo isn't there (left out of a copy of the package, say) gets the grey robot instead.
            if (icon == null && agent != OtherAgent)
                icon = IconOf(OtherAgent);
            s_AgentIcons[key] = icon;
            return icon;
        }

        // Checks an owner's call to <paramref name="method"/>, one that puts it in line, and remembers the AI behind it:
        // the one it named, else the one making the call when that can be told; forgets owners not heard from for a day.
        // A detected AI never replaces one the owner named. Everything that waits in line shows its AI, session, purpose
        // and priority, so an AI's call over MCP is refused (before anything is queued) when it leaves out the purpose or the
        // priority, or names no AI when nothing else tells which one it is: not the connected apps, an earlier call of the
        // owner's, nor the owner's own name.
        internal static void NoteCaller(string owner, string agent, string purpose, TurnPriority? priority, string method)
        {
            if (string.IsNullOrWhiteSpace(owner) || owner == ByHandOwner)
                return;
            bool isDetected = string.IsNullOrWhiteSpace(agent);
            string detected = DetectCallingAgent(out bool isFromMcp);
            if (isFromMcp)
            {
                var missing = new List<string>();
                if (isDetected && detected == null && !IsAgentKnown(owner))
                    missing.Add("agent: \"<your AI>\" (\"Claude\", \"Gemini\", \"Codex\", \"Cursor\", or any other AI's name; the AI apps connected over MCP aren't all the same AI, so it can't be told)");
                if (string.IsNullOrWhiteSpace(purpose))
                    missing.Add("purpose: what it's for (\"Recompile the sleeve fix\")");
                if (priority == null)
                    missing.Add("priority: TurnPriority.P0..P4, with priorityReason:");
                if (missing.Count > 0)
                    throw new ArgumentException($"{k_Marker} Everything that waits in the play-mode line shows its AI, session, purpose and priority. " +
                        $"'{owner}' left out, in {method}: {string.Join("; ", missing)}. Nothing was queued: call again with them.",
                        missing.Count == 1 ? missing[0].Substring(0, missing[0].IndexOf(':')) : method);
            }
            if (isDetected)
            {
                if (detected == null)
                    return;
                agent = detected;
            }
            NoteAgent(owner, agent.Trim(), isDetected);
        }

        // True when something other than the call itself tells which AI is behind the owner.
        static bool IsAgentKnown(string owner)
        {
            if (IdentifyAgent(owner) != null)
                return true;
            var known = Load().Agents.Find(a => a.Owner == owner);
            return known is { IsDetected: false } && !string.IsNullOrWhiteSpace(known.Agent);
        }

        static void NoteAgent(string owner, string agent, bool isDetected)
        {
            var state = Load();
            var known = state.Agents.Find(a => a.Owner == owner);
            if (isDetected && known is { IsDetected: false })
                return;
            if (known != null && known.Agent == agent && known.IsDetected == isDetected
                && DateTime.UtcNow.Ticks - known.NamedUtcTicks < TimeSpan.TicksPerHour)
                return;
            long oldest = DateTime.UtcNow.AddHours(-k_AgentMemoryHours).Ticks;
            state.Agents.RemoveAll(a => a.Owner == owner || a.NamedUtcTicks < oldest);
            state.Agents.Add(new OwnerAgent { Owner = owner, Agent = agent, NamedUtcTicks = DateTime.UtcNow.Ticks, IsDetected = isDetected });
            Save(state);
        }

        /// <summary>
        /// The AI making the current call, when it can be told, else null. A tool call from Unity's MCP bridge (on the
        /// call stack) comes from one of the connected AI apps, which tells the AI when they are all the same one;
        /// Unity's own AI Assistant is told by its code on the stack. A call a person made (a menu, a button) is no AI's.
        /// </summary>
        public static string DetectCallingAgent(out bool isFromMcp)
        {
            string stack = Environment.StackTrace;
            isFromMcp = stack.Contains(k_McpBridgeFrame, StringComparison.Ordinal);
            if (isFromMcp)
                return ConnectedAgent()?.Name;
            if (stack.Contains(k_UnityAssistantFrame, StringComparison.Ordinal))
                return "Unity AI";
            return null;
        }

        const string k_McpBridgeFrame = "Unity.AI.MCP.Editor.Bridge.";
        const string k_UnityAssistantFrame = "Unity.AI.Assistant.";

        /// <summary>
        /// The AI of every app connected to Unity's MCP bridge, or null when none are or they differ. Always null without
        /// Unity's AI Assistant package, which has the bridge; then callers name their AI with the agent argument.
        /// </summary>
        public static Agent ConnectedAgent()
        {
#if AGENT_COORDINATION_AI_ASSISTANT
            Agent found = null;
            foreach (var client in Unity.AI.MCP.Editor.UnityMCPBridge.GetConnectedClients())
            {
                var agent = IdentifyAgent(client?.Title) ?? IdentifyAgent(client?.Name);
                if (agent == null || (found != null && found != agent))
                    return null;
                found = agent;
            }
            return found;
#else
            return null;
#endif
        }

        // " my claude run 2": lower case, words split at punctuation (and at camel case if asked), each word after a space.
        static string Words(string name, bool shouldSplitCamelCase)
        {
            var sb = new StringBuilder(name.Length + 8).Append(' ');
            char previous = ' ';
            foreach (char c in name)
            {
                if (!char.IsLetterOrDigit(c))
                {
                    if (previous != ' ')
                        sb.Append(' ');
                    previous = ' ';
                    continue;
                }
                if (shouldSplitCamelCase && char.IsUpper(c) && char.IsLower(previous))
                    sb.Append(' ');
                sb.Append(char.ToLowerInvariant(c));
                previous = c;
            }
            // Ends in a space, so a whole-word keyword ("amp ") matches the last word too.
            if (previous != ' ')
                sb.Append(' ');
            return sb.ToString();
        }
    }
}
