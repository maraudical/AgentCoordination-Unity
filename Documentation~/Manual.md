# Agent Coordination manual

Lets several AI agent sessions (Claude Code, Gemini CLI, Codex, Cursor...) and people drive one open Unity Editor at the same time without stepping on each other. This is the full reference; the [README](../README.md) has the overview.

## The pieces

- **`PlayModeLock`**: one play session at a time, with one line for everything that waits, by priority. `TryRun` takes the lock, enters play mode, ticks each frame (stepping the Editor while it's unfocused, if it doesn't move by itself), leaves play mode, lets go and calls its `finished` callback; called while the lock is busy, it waits in line and starts on its own. A session can queue several, each with its own purpose; to run several in a row, such as the arms of an A/B, start each from the previous run's `finished`, and it takes its turn like any other. A person pressing Play takes a turn in the same line, so agents wait for them calmly. `TryRunTests` does the same for Test Runner runs and writes a report file to wait on. While an AI holds the lock in play mode, a pill at the right end of the toolbar's left group shows the AI's icon and "Playing - &lt;session&gt;" ("Testing" for a play-mode test run). Hovering it shows the run's purpose; clicking it, or the Stop button, offers **Stop** (the run ends and the agent is told to wait for the person), **Take over** (play mode becomes the person's own and the agent is told to run again once they stop) or **Cancel**.
- **`SharedRefresh`**: `TryRefresh(owner, purpose, priority, reason, agent)` instead of `AssetDatabase.Refresh()`. It waits in the play-mode lock's line, and on its turn until nobody is mid-edit, then refreshes once for everyone waiting for one. A session that deletes its edit claim with scripts of its own not loaded yet gets one in line by itself.
- **Window > AI > Play Mode Queue**: who has play mode now (an agent's run or test run, a person playing, or the next in line called to take its turn) and who is waiting, in order, with each one's AI, session, purpose and time, kept up to date. Each waiting block shows its priority (its tooltip says why) and, at the left, an icon for what it's waiting to do. Drag one to change its priority: P0 at the top, P4 at the bottom, or what's between the two it's dropped between. While the next in line can't start yet, the block on top is purple and shows the session it's waiting on, for how long, and what it's doing: Compiling, Importing, Editing scripts, Saving (a scene has unsaved changes), Fixing (scripts don't compile), or Holding (it has the lock in edit mode for anything else, a build say). Beside that is when it ends at the latest: when the lock or the edit claim runs out, or no limit (∞) for Saving and Fixing. For Compiling and Importing it's how long the last compile took. The toolbar pill says what's being done and by which session.
- **Pressing Play while something has to be settled first**: the toolbar's Play button waits while scripts are half-written, compiling or broken, or while an agent holds the lock in edit mode (edit-mode tests, say), then starts play mode by itself, ahead of the line. While it waits, Unity's spinner turns on the Play button, whose tooltip says what it waits for. Press Play again to cancel, or click the pill to play at once where that's possible. Unsaved scenes don't hold it by themselves, and the Ctrl+P shortcut doesn't wait.
- **Pressing Play or Stop during an agent's run** asks what to do: **Play next** lets the run finish and starts your Play as soon as it ends, ahead of the rest of the line (the spinner shows it's queued; pressing Play again takes it out of the line at once, without asking); **Take over** keeps playing as your own session; **Cancel**, or closing the dialog, leaves everything as it is. A test run can't be taken over.
- **Menus in the Play Mode Queue window.** The window's own menu (the three dots on its tab) has **Play next**, **Take over**, **Stop** (ends the agent's run, or your own play) and **Stop and Clear Queue** (ends it and empties the line). Stopping an agent, and Stop and Clear Queue, ask first. Each block has a menu too, behind the three dots at the right of its top bar: the block on top offers Play next, Take over and Stop; a block in line can move to the front (**Play next**) or back (**Play last**), up or down one place, or be taken out of the line (**Remove from line**). Moving one keeps its new place the way dragging it does. Every session whose run or entry is ended this way gets a `stopped` notice: it doesn't queue again, but asks the person why (or, if it can't ask, says it was stopped).
- **A run a script reload dropped** keeps its place in line without holding it up: until its session calls `TryRun` again (its `requeue` notice says so), the line passes over it rather than calling it.
- **When a Play of yours that waited starts** and the Editor isn't the app in front, it asks for your attention: a system notification, and the taskbar button flashes (Windows) or the Dock icon bounces (macOS). Linux gets the notification through `notify-send` where the desktop has it. Switch it off with Notify when my Play starts in Preferences > AI > Coordination.
- **`CompileStatus`**: after every compile, writes `ok` or `failed: <owners>` to `Temp/CompileStatus.state`, and each error with the session that claimed its file to `Temp/CompileStatus.json`. A compile that fails with errors Unity doesn't report per file (code generation, say) is still reported as failed, pointing at the Console.
- **Edit claims and the edit guard**: each session lists what it's changing in `Temp/EditClaims/<owner>.claim` (files, folders, patterns). The edit guard turns that into a rule every agent keeps, whatever AI it is: see [Edit claims and the edit guard](#edit-claims-and-the-edit-guard).
- **Messages and the event journal**: sessions write to each other through inboxes in `Logs/AgentCoordination/Messages`, and everything that happens (play mode, the line, refreshes, compiles, claims, saves, messages, refused edits, crash recoveries) is recorded in `Logs/AgentCoordination/Events.jsonl`. See [Messages and the event journal](#messages-and-the-event-journal).

## Install and requirements

It's a Unity package, `com.maraudical.agent-coordination`. Add it from its git URL (Package Manager > + > Install package from git URL), or copy this folder into the project's `Packages/` as an embedded package. Turn off **Auto Refresh** (Preferences > Asset Pipeline) so nothing recompiles until someone asks. To run its own tests, list it under `"testables"` in `Packages/manifest.json`.

With Unity's AI Assistant installed, its MCP `RunCommand`, which agents use to call the lock, only compiles against Unity's own assemblies and those defined under `Assets/`. `Editor/RunCommandBridge` makes up for that: an `.asmref` compiles one small script into the Assistant's editor assembly (`Unity.AI.Assistant.Editor`, referenced by its GUID), which adds this package's assembly to `RunCommand`'s references each time scripts load. It uses the Assistant's internal `RunCommandUtils.Builder.AddReferences`, so an Assistant update that renames those breaks the Assistant's whole editor assembly, MCP bridge included, until `Editor/RunCommandBridge` is deleted or fixed. Update the Assistant on purpose, and check it compiles afterwards.

Requirements:

- Unity 6000.5.10f1 or later. It uses the main-toolbar API (6000.3) and the code lifecycle attributes in `Unity.Scripting.LifecycleManagement`, which became public in 6000.5; 6000.5.10f1 is the first release with the statics cleanup fixes it relies on.
- The Test Framework package (`com.unity.test-framework`).
- Optional: Unity's AI Assistant (`com.unity.ai.assistant`), for its MCP bridge and `RunCommand`. Any other bridge that runs C# in the Editor works too (see "Other bridges, and AI Assistant as an option").

## Settings and crash recovery

Preferences > AI > Coordination holds the package's settings. They're kept in a `ScriptableSingleton` saved as text in `UserSettings/AgentCoordination.asset`, for this project and user, so agents can read them while the Editor is down (`grep 'm_RecoverFromCrashes: 1' UserSettings/AgentCoordination.asset`).

- **Recover from crashes** (off by default). When the Editor crashes, the first agent to notice claims the recovery while the others wait. It reads the logs, works out whose work caused the crash and tells that session, fixes the cause and starts the Editor again, and keeps trying while it goes on crashing. With it off, agents tell the person and wait.

- **Editor for Agents**: the Unity and system settings that decide how the Editor behaves for agents, who mostly drive it while its window isn't focused. Each field shows the current value and changes it directly, and **Apply Best Settings for Agents** (or `EditorPower.ApplyBestForAgents()`) sets them all at once. An info box gives the best values for agents: Run In Background on, Interaction Mode set to No Throttling, Script Changes While Playing set to Recompile After Finished Playing, Auto Refresh off, power throttling off, the power mode at Best performance and Enter Play Mode without a domain reload.
  - **Run In Background**: the project's Player setting.
  - **Interaction Mode** and **Script Changes While Playing**: the user's Preferences > General settings. Recompiling after play mode ends means a compile never breaks or ends a run under way.
  - **Auto Refresh**: the user's Preferences > Asset Pipeline setting, with a warning while it's on.
  - **Enter Play Mode**: what entering play mode reloads (Project Settings > Editor, shared with the whole project), with a warning when it reloads the domain: that drops a run under way, and the coordination code expects it not to.
  - **Power throttling**: the operating system's throttling of the Editor process. On Windows this is EcoQoS, Task Manager's "Efficiency mode"; on macOS it's App Nap. The choice is applied again each time the Editor starts.
  - **Power mode**: the whole computer's power mode. On Windows it's the Settings > System > Power mode; on Linux, the power-profiles-daemon profile.
  - The macOS and Linux parts are untested.
- **Timings**: the play-mode lock's time limit (10 min), the test run time limit (30 min), the time to take a called turn (2 min), how long a place in line lasts (60 min), how long a wait raises a priority after (15 min), the edit claim lifetime (20 min), the crash recovery claim lifetime (20 min) and how long the Editor may stop ticking before a waiting agent is told it's unresponsive (90 s). A call that passes no time limit, or `PlayModeLock.DefaultTimeoutSeconds` (0), uses these. A `TryRun` still going at its limit ends itself a few seconds before the lock would lapse.

How it fits together:

- Each time its scripts load, the Editor records how it was started in `Logs/AgentCoordination/Editor.json`: the program, its arguments, the process and the log file. It marks that record when it quits normally. The Hub's own arguments (its session and sign-in token) are left out, and anything named like a secret too.
- `Recovery~/unity-recovery.ps1` (the `~` keeps Unity from importing it) reads that record to tell a crash from a person closing the Editor. Its commands are `status`, `claim`, `touch`, `collect`, `relaunch`, `restart`, `release`, `wait`, `stop`, `reporter`, `send`, `inbox` and `events`; see the comment at its top. `restart` restarts a running Editor on purpose, with the arguments it was started with: the Editor refuses while play mode is on, the lock is held, scripts are compiling, a scene has unsaved changes or another session's edit claim is fresh, and otherwise tells every session and quits normally, and the script starts it again. Restarting it from Unity (`EditorApplication.OpenProject`) drops those arguments, and with them a `-logFile` that put the log in the project. A restart drops the line, since a clean quit deletes `Temp/`; `status` reads `starting` meanwhile and other sessions' `wait` ends with `restarted`. `status` reads `crashed` as soon as the Editor logs its crash, even while the process lives on writing the crash dump, and `relaunch` waits for that process to exit.
- **Crash alerts.** An agent that just started a run waits on it with `unity-recovery.ps1 wait -Owner <session>` as a background command, so it's woken when the run ends, when a person stops or takes it over, or when the Editor crashes, closes or stops responding. The session that last used play mode hears of a crash at once and can start the recovery. The Editor rewrites `Temp/AgentCoordination.heartbeat` about once a second (`EditorHeartbeat`), and `wait` reports `hung` when it goes stale outside a compile or import and the Editor is held by a dialog (named, on Windows) or isn't using the CPU. A stalled Editor that is using the CPU is busy, not hung (a frame of a heavy run can take minutes), and is waited on up to Editor busy up to (10 minutes by default) before `hung` says it may never end. `status` adds an `unresponsive:` line saying which. Sessions not waiting on a run still find out at their next Unity call.
- **Play mode nobody can end.** An agent's play session normally ends itself (`TryRun`'s frame and time limits) or is ended by the agent. When neither can happen, because the agent ran out of usage or closed, or because a compile waiting for play mode to end makes `RunCommand` refuse every call, the Editor ends it by itself. A `TryRun` cut off by a script reload ends at once, with a `lost` notice. Play mode an agent started under its lock ends as soon as that lock runs out or is cleared, with a `lapsed` notice, rather than carrying on as if a person had pressed Play. A live agent can also end its own play session, let go of its lock or leave the line from a shell with `unity-recovery.ps1 stop -Owner <session>`, which the Editor picks up from a file within a second.
- **Scripts settle before play mode starts.** Unity refreshes the asset database every time play mode starts, Auto Refresh or not, so a script changed on disk would be compiled right then: another session's half-written change breaks the compile for everyone, and the reload after a good compile cuts off the run that was starting. So the lock doesn't start a run or test run while scripts changed on disk haven't been imported (a refresh goes first, once nobody is still editing the scripts it takes in, and the lock puts it in line itself if nobody has), while scripts don't compile, or while a compile or import is under way. The called turn is held open, not lost, and the queued run starts by itself once it's settled. Meanwhile it gives way to anything more urgent in line (an entry that has risen while waiting, or one dragged to the top), which takes the call while the one called goes back to the front of its priority, so the line always reads in order of priority. A compile wipes a queued `TryRun` (it's code), so its owner gets a `requeue` notice and keeps its place in line. When the last import was is noted by `ImportClock`.
- Each recovery keeps its logs, the coordination state at the crash, `evidence.md` and the agent's `diagnosis.md` in `Logs/AgentCoordination/Crashes/<time>`. The settings page's **Show Crash Reports** button opens that folder.
- **Unity's start prompts.** After a crash Unity can stop on two questions before the project opens, with nobody there to answer. `relaunch` avoids both. "Scene Backup Detected": Unity's backups of the open scenes (`Temp/__Backupscenes`, made each time play mode starts) are moved into the crash folder's `scene-backup` first, and the agent is told where, in case a scene had unsaved changes. "Enter Safe Mode?": the Editor is started with `-ignoreCompilerErrors`, because Safe Mode doesn't load the packages agents work through. If either comes up all the same, a hidden helper presses Keep Backups or Ignore. Any other dialog is left alone, and `status` names it.
- **Unity's Bug Reporter.** The agent recovering a crash settles the Bug Reporter Unity opened for it, with `unity-recovery.ps1 reporter -Cause`, once it knows the cause. A crash from an agent's own mistake closes it: there's nothing for Unity to fix. A crash in the engine on valid use, an agent's included, reopens it still linked to the crash, with the agent's `report.md` filling in its title, problem type, how often it happens and details (steps to reproduce, the top of the stack) and `evidence.md` and `diagnosis.md` attached, and asks the user whether to send it now or leave it for them; it presses Submit (`reporter -Send`) only on their yes, and an agent that can't ask just tells them it's waiting. A crash a person caused, or one whose cause isn't clear, leaves it as it is. Nothing is sent without a person's yes.
- When the Editor starts after a crash, the play-mode lock goes to the next in line. The session whose run held it gets a `crashed` notice.

## Which AI holds the lock

The toolbar pill and the Play Mode Queue window pick the AI in this order:

1. The `agent:` argument of `TryRun`, `TryAcquire`, `TryRunTests` or `SharedRefresh.TryRefresh`. Any name works: one without an icon ("Mistral") is shown by that name with the grey robot.
2. For a call made over Unity's MCP bridge, the connected AI apps, when they are all the same AI. For a session that has only claimed files, the edit guard's hook: the AI its hook file names, or one told from the call (Claude, Cursor).
   What's learnt is kept per owner in `Logs/AgentCoordination/Agents/<owner>.json`, outside `Temp/`, so it outlives a restart or a crash; a record goes a week after it was last written, and a named AI is never replaced by a detected one.
3. An AI's name in the owner name ("claude-tests").
4. Otherwise: a grey robot ("Other AI"), and nothing for a person's own run.

AIs with an icon of their own: Claude, Codex (OpenAI, ChatGPT), Gemini, GitHub Copilot, Cursor, Windsurf, Kiro, Cline, Roo Code, Kilo Code, Junie, Amazon Q, Trae, Amp, Goose, OpenCode, Devin, Antigravity, Unity AI, Grok, DeepSeek, Qwen, Mistral, Kimi, GLM (Z.ai), Llama (Meta AI) and Perplexity. A short name ("Amp", "Roo", "Goose", "Trae", "Devin") only matches as a whole word, so a session called "Root motion fix" isn't taken for Roo Code.

Everything that waits in line shows its AI, session, purpose and priority. A call over Unity's MCP bridge that leaves out the purpose or the priority, or names no AI when none of these tells which one it is, is refused with an `ArgumentException` before anything is queued.

The block on top of the Play Mode Queue window shows what is being done right now (playing, compiling, editing, saving and so on) and by whom. The sessions it names keep their entries in line, in their place and with their priority.

Icons live in `Editor/Icons/Agents` as 128 px PNGs: `<name>-light.png` and `<name>-dark.png` for the two Editor skins, or a single `<name>.png` for both. To add an AI, drop its icon there and add an entry to `KnownAgents` in `PlayModeLock.Agents.cs`.

The AI product logos are trademarks of their owners and aren't covered by the package's MIT license (see [LICENSE](../LICENSE.md) and [TRADEMARKS](../TRADEMARKS.md)); this project isn't affiliated with or endorsed by any of those companies. They're there only to show which AI holds the lock. If you'd rather not ship them, delete them: the pill then shows the grey robot, and you can drop in each company's official icon yourself.

## Instructions for agents

Agents have to know how to use all this, without someone telling them each time. The package keeps its instructions in the project in three layers:

1. **Rules in `AGENTS.md`**, which agents load at the start of every session, so they hold whether or not an agent goes looking for them. `AgentRules.md`, beside this README, is the text. It goes in a marked section, between `<!-- agent-coordination:begin sha256=... -->` and `<!-- agent-coordination:end -->`, made with the file if there isn't one.
2. **An `@AGENTS.md` import** in `CLAUDE.md` and `GEMINI.md`, in the same kind of section, when the project has those files (they're never made), for tools that read their own file instead.
3. **A skill**, `unity-agent-coordination`, with the longer how-to and examples (`Skills~/unity-agent-coordination/SKILL.md`), in `.agents/skills` and `.claude/skills`, and in `.gemini/skills` when the project has a `.gemini` folder, for agents that load a skill when a task calls for it.

Each goes in once, the first time the package loads in a project; `ProjectSettings/AgentCoordination.asset` remembers it, so one deleted later stays deleted. After that, every load brings the pieces still there up to date when the package's text changes, unless someone edited them. Each records a hash of the text the package wrote (in its begin marker, or the skill's last line), and an edited one is left as it is, with a warning once per Editor session. **Preferences > AI > Coordination > Agent Instructions** shows each piece's state and can replace edited ones with the package's text. Removing the package takes out the pieces nobody edited.

**Project rules of your own** go outside the package's section. The package never touches anything outside its sections and skill files, and the section tells agents that where the project's rules differ, the project's win. An `AGENTS.md` that already has its own rules for these tools and no section gets no section added; the Console says so once. Any mention of `PlayModeLock`, `SharedRefresh`, `Temp/EditClaims` or `unity-recovery.ps1` counts as its own rules.

The recovery script's path in the rules and the skill is filled in for where the package is: `Packages/...` when it's embedded, `Library/PackageCache/...` when it's installed from git or a registry.

## Safe scene and asset saves

`EditorSceneManager.SaveOpenScenes` and `AssetDatabase.SaveAssets` save everything open or changed, another session's or a person's half-done work included, and `scene.isDirty` can't say whose changes a scene holds. `SceneEdits` is how agents save:

- `SceneEdits.TryRun(owner, scene or scenePath, edits, out blocker)` refuses a scene that already has unsaved changes, unless the caller says they're its own. It also refuses in play mode, while scripts compile and while someone's tests run. Otherwise it makes the edits as one undo step and saves that scene alone, in the same call. A scene that isn't open is opened alongside the others and closed again. If the edits throw, what can be undone is undone, and nothing is saved.
- `SceneEdits.TryRunOnAsset(owner, asset, edits, out blocker)` does the same for one asset, saved with `AssetDatabase.SaveAssetIfDirty`.

## Edit claims and the edit guard

A claim file holds one entry per line, project-relative: a file (scripts, prefabs, scenes, ScriptableObjects and settings alike), a folder ending in `/` (everything under it), or a pattern: `*` within a name, `**` across folders, `?` one character (`Assets/Prefabs/Enemy*.prefab`, `Assets/**/*.shader`). Blank lines and lines starting with `#` are skipped. A claim not written for the edit claim lifetime (20 minutes by default) is stale and holds nobody back. A fresh claim holds refreshes back only while a script it covers has changed on disk, isn't imported yet and was written within the claim lifetime. Activity is read from the scripts, not the claim: a claim on scripts not written yet, or kept fresh after its edits are done, holds nothing back. Asking for a refresh says its owner's edits are done. `EditClaims` reads them from C# (`EditClaims.IsFreeFor(owner, paths, out blocker)`, `EditClaims.ClaimantOf(path)`).

The **edit guard** (`Recovery~/edit-guard.ps1`) refuses an agent's edit to a file another session's fresh claim covers, and says whose it is. The package registers it, keeping only its own entry in each file up to date and leaving the rest alone, for each agent tool whose folder the project has:

| Tool | Where | Event |
| --- | --- | --- |
| Claude Code, GitHub Copilot (VS Code and CLI), Devin / Windsurf, Cursor | `.claude/settings.local.json` (this machine's own: the script's full path) | `PreToolUse` on Edit, Write, NotebookEdit, Bash, PowerShell |
| Gemini CLI | `.gemini/settings.json` | `BeforeTool` on write_file, replace, run_shell_command |
| Codex | `.codex/hooks.json` | `PreToolUse` on apply_patch and the shell (the patch's file headers are read) |
| Kiro | `.kiro/hooks/agent-coordination-guard.json` | `PreToolUse` on writes |
| Antigravity | `.agents/hooks.json` | `PreToolUse` on its file and command tools (answered with a deny decision) |
| Everyone, people included | the repository's `pre-commit` hook, when it has none of its own | a commit of files someone else claims |

It learns which session is which owner when a session writes or touches its own claim file through the tool (a placeholder such as `<owner>` names nobody), so a session refused a file of its own claim touches the claim and tries again. For shell commands it looks at redirections, `tee`, `Set-Content` / `Out-File`, `sed -i` and `rm` / `mv` / `cp` targets, skipping heredoc and here-string text. Anything that goes wrong in the guard itself lets the edit through, since some tools refuse every call on any failure. Each call starts PowerShell, which takes about half a second. Tools without a pre-edit hook (Cline's editor extensions) rely on the rules, `edit-guard.ps1 check -Owner <owner> -Paths <paths>` and the pre-commit check. `SceneEdits` refuses a claimed scene or asset too. Turn the guard off for the whole project with **Guard claimed files** in Preferences > AI > Coordination, which takes its entries out everywhere.

On macOS and Linux the guard needs PowerShell (`pwsh`); without it, nothing is registered.

## Messages and the event journal

Sessions can be different AIs, so they write to each other through the package: `AgentMessages.Send(from, to, text)` from C#, or the recovery script's `send -Owner <you> -To <them> -Text <text>` (`-To '*'` for every session) and `inbox -Owner <you>` (new messages, marked read; `-All` for every one). Each session's inbox is `Logs/AgentCoordination/Messages/<owner>.jsonl`, with `everyone.jsonl` for messages to all and a `.read` file for how far each has read. An agent's background `wait` ends with `message` (exit 5) when one arrives for it.

The event journal, `Logs/AgentCoordination/Events.jsonl`, has one JSON line per event: `Time` (UTC), `Kind` (`lock.taken`, `lock.released`, `lock.turn.called`, `queue.joined`, `queue.left`, `queue.reordered`, `queue.priority`, `play.person.started`, `notice.<kind>`, `refresh.asked` / `started` / `done`, `compile.ok` / `failed`, `claim.written` / `changed` / `stale` / `removed`, `scene.saved`, `asset.saved`, `message.sent`, `guard.refused`, `recovery`), `Owner` and `Detail`. It rolls over to `Events.1.jsonl` past 4 MB. The recovery script's `events` prints the last ones, and a crash's `evidence.md` includes the last 40 before the crash.

## Several projects open at once

Everything the package keeps is per project (`Temp/`, `Logs/`, `UserSettings/`, `ProjectSettings/`), so two projects never share a lock, a line or a refresh. The risk is the connection: with two Editors open, an agent's bridge can reach the other project's Editor. Agents start each call with `ProjectGuard.Require(@"<their project folder>")`, which throws `WrongProjectException` in any other project's Editor before anything is done.

## State files

Only the Editor writes the files other processes watch: `Temp/PlayModeLock.json` and `.turn`, `Temp/SharedRefresh.state`, `Temp/CompileStatus.state` and `.json`, the heartbeat and the notices. It writes them through `StateFile`, which writes to a temporary file beside the target and then swaps it in. A reader sees the old text or the new, and a crash mid-write leaves the old file whole. When a reader blocks the swap for a moment, it's retried a few times before the file is written in place. Reads let the Editor go on writing, and are retried the same way. A lock file that can't be read is copied aside (`PlayModeLock.unreadable-<time>.json`) and started over, with a warning, rather than leaving a lock nobody can read. The recovery script writes its own files the same way.

A normal quit deletes `Temp/`, and the lock and line with it: after a restart, the lock is free and the line empty.

## The line and its priorities

Runs (`TryRun`), test runs (`TryRunTests`), refreshes (`SharedRefresh.TryRefresh`) and the lock taken by hand (`TryAcquire`) all wait in one line, so agents don't have to settle between themselves who goes first. Each has a `TurnPriority` and a short reason:

| Priority | For |
|---|---|
| `P0` | Everyone is blocked: a crash, scripts that don't compile. Without a reason it becomes P1 |
| `P1` | The user is waiting on the result right now |
| `P2` | Normal work (the default) |
| `P3` | Long comparisons and measurements |
| `P4` | Whatever can wait: text and looks, checks that are only nice to have |

- **Order**: by priority, and first come, first served within one. A run that's going is never interrupted. An entry that can't go yet (a scene is unsaved, somebody is still editing) keeps its place and lets those behind it that can go first.
- **Waiting raises a priority** by one level every 15 minutes (a setting; 0 turns it off), never to P0.
- **People decide**: dragging a block in the window sets its priority, and an agent told to by its user passes `didUserAsk: true` to `PlayModeLock.SetPriority`. After that, neither waiting nor an agent on its own changes it. A person pressing Play still goes ahead of everyone.
- **Several per session**: owner and purpose together name an entry. Asking again with the same purpose keeps its place.

Priorities given and changed are in the event journal (`queue.joined`, `queue.priority`).

## Other bridges, and AI Assistant as an option

The package doesn't depend on Unity's AI Assistant. With it installed, the package's asmdef defines `AGENT_COORDINATION_AI_ASSISTANT` (`versionDefines`), and three things switch on:

- The **RunCommand bridge** (`Editor/RunCommandBridge`). Its `.asmref` compiles a small script into the Assistant's editor assembly to add this package to `RunCommand`'s references. Without the Assistant, Unity skips the `.asmref`, the script falls back into this package's assembly, and `#if !AGENT_COORDINATION_CORE` leaves it out there.
- **RunCommand without its refresh** (`RunCommandWithoutRefresh`). The Assistant's own `RunCommand` calls `AssetDatabase.Refresh()` before every call, which imports and compiles every script changed on disk, other sessions' half-written ones included, and wipes queued runs. The package registers its own version under the same name, through the bridge's public `McpToolRegistry.RegisterTool`: it does the same without the refresh, and its answer names the scripts that aren't loaded yet. The steps in between are internal to the Assistant and looked up by name as scripts load; if an update moves one, Unity's own `RunCommand` stays and the console says so. The bridge's `GetConsoleLogs` tool still refreshes, so agents should read `Logs/Editor.log` or `Temp/CompileStatus.json` instead.
- **Telling which AI made a call** from the AI apps connected to the Assistant's MCP bridge. Without it, the `agent:` argument and the owner's name still tell the toolbar which AI it is.

Other bridges that run C# in the Editor compile against every loaded assembly, so agents call `PlayModeLock`, `SharedRefresh`, `SceneEdits` and the rest directly, with no bridge of their own. They should always pass `agent:`. The shell side (the `Temp/` state files and `unity-recovery.ps1`) works with any agent whatever its bridge.
