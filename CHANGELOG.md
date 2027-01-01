# Change Log:

## 1.2.0
- New: Multiplayer Play Mode support, an optional dependency (`com.unity.multiplayer.playmode` 2.x or 3.x). `AgentCoordination.Multiplayer.MultiplayerPlayers` lists the players, launches and closes clones, and plays or stops one clone on its own while the main Editor stays as it is. Multiplayer tests stay normal runs: clones that are on play along with the main Editor under its lock
- New: `MultiplayerPlayers.TryClose` switches a clone off before it closes, so Unity's "unexpectedly stopped, restart?" dialog never stops the main Editor, and ends a hanging clone's process only once it's off
- New: `TryLaunch` is refused while anyone else holds the play-mode lock, or a test run, compile or import is going, so a clone never starts up beside someone's run
- New: A launched clone gets the main Editor's Unity AI connection approvals, so agents already approved aren't asked about again
- New: **Pin agents' Unity bridge** in Preferences > AI > Coordination, on by default: each agent tool whose user settings start the Unity AI relay gets a project-only entry with `--project-path`, so its calls reach the main Editor and never a clone or another project's Editor (Claude Code, Gemini CLI, Cursor; Codex and Antigravity listed to pin by hand)
- New: `CloneEditor.IsClone`. In a clone the package stays out of the way: no lock, line, rules, hooks, launch record or refresh listening there
- Change: `WrongProjectException` says when the call reached a clone, and to tell the user the bridge isn't pinned
- Change: The rules cover clones: pin the bridge, tell everyone before launching one, close it only with `TryClose`
- Change: The refresh and compile-error rules say to queue a run that's ready before waiting on a compile: the line holds it, and a wait loop holds no place

## 1.1.3
- New: **Save open scenes for a run** in Preferences > AI > Coordination, on by default. A run, test run or turn in line held back only by unsaved scenes gets them saved by the play-mode lock, whoever made the changes, as its turn comes, instead of waiting for whoever made them. Untitled scenes are never saved. Each save is logged (`scene.saved-for-run` in the event log)
- Change: The rules say the lock saves those scenes, so agents still don't save someone else's scene themselves

## 1.1.2
- New: `SceneEdits.TryRun` and `TryRunOnAsset` take `purpose`, `priority`, `priorityReason` and `agent`. Refused because the Editor is busy (play mode, a compile or import, a test run), they then put the caller in the play-mode line by priority and say where, with the `wait -Turn` to start; called again on its turn, the edit runs and is saved in that call and the turn is let go
- Change: Without those, a busy refusal says how to get a place in line instead of "try again later"
- Change: The rules say a refused scene or asset edit gets a place in line, and never to wait for a free Editor in a loop of one's own

## 1.1.1
- New: Pausing the line. **Pause After** on any block's menu (the person playing included) puts a pause block right behind it, with its priority (P0 and first in line for the block on top); **Pause Next** in the window's menu pauses once whatever is going now ends, or at once. A pause block moves like any other and can be removed. Once it's reached, the block on top reads Paused by user, nothing in line starts (runs, test runs, recompiles) until the person chooses **Unpause**, and they can play and stop as they like meanwhile
- New: While paused, the toolbar pill reads Paused (click to unpause), every session in line gets a message saying so, places are kept and nothing rises by waiting. A pause lasts through script reloads; a new Editor starts unpaused
- New: The paused block shows the person icon and reads "Click the ⋮ menu and select *Unpause* to resume", the menu's dots drawn larger and level with the words
- Change: Block tooltips show a purpose's words without its rich text tags
- Change: The rules say a paused line isn't a hung Editor: agents wait on without asking the person to unpause or queueing again

## 1.1.0
- New: The Play Mode Queue window's menu has Play next, Take over, Stop (an agent's run, or the person's own play), and Stop and Clear Queue, which ends what's playing and empties the line. Stopping an agent, and Stop and Clear Queue, ask first
- New: A menu on each block in the Play Mode Queue window (three dots at the right of its top bar). The block on top offers Play next, Take over and Stop; a block in line offers Play next (move to front), Move up, Move down, Play last (move to back) and Remove from line
- Change: A session whose run or entry a person ends (Stop, Remove from line, Stop and Clear Queue) gets a `stopped` notice telling it not to queue again but to ask the person why, or to say it was stopped where it can't ask; the rules say the same
- Fix: A run whose code a script reload dropped is passed over in line, keeping its place, until its session queues it again. Before, it was called with nothing to start, held the line up for the whole turn time and was then dropped
- Fix: The toolbar pill no longer shows up empty while play mode starts right after a wait
- Change: The toolbar pill keeps one colour; it no longer turns purple while something is waited on
- Change: The Windows notification when a person's Play starts comes from Unity (its name and icon, through the Start menu entry Unity's installer adds for the Editor) rather than Windows PowerShell, where that entry exists.
- Change: The tests icon in the Play Mode Queue window is drawn a touch smaller
- New: A person icon (light and dark, in the robot's greys) for a person playing, in place of the Play button

## 1.0.9
- Change: The choice offered when Play or Stop is pressed during an agent's run is Unity's own dialog again, with Play next, Cancel and Take over (Cancel and closing it leave everything as it is). The package's own window from 1.0.8 is gone, and Stop is no longer offered there. Pressing Play again while Play next is queued takes it out of the line at once, without the dialog
- Fix: The Play Mode Queue's block for a wait on edits or imports no longer changes its text while a person's Play is held
- Change: The spinner on the Play button is drawn 2 px inside the icon, a little smaller
- Fix: `wait` no longer reports `hung` while the Editor is only busy. A stall in which the Editor uses the CPU (a frame of a heavy run that takes minutes, a long editor call) is waited on up to the new Editor busy up to setting (10 minutes); `hung` is for an Editor held by a dialog (named, on Windows), one stalled without using the CPU, or one busy past that limit. Its message names the session whose play session it is
- New: `status` prints an `unresponsive:` line while a running Editor isn't ticking, saying whether it's busy, held by a dialog, or neither

## 1.0.8
- New: While a person's Play waits to start, Unity's spinner turns on the toolbar's Play button, and its tooltip says what it waits for and that pressing again cancels
- New: **Play next**, offered when Play or Stop is pressed during an agent's run (or test run): the run finishes and the person's Play starts as soon as it ends, ahead of the rest of the line. The choice is a window of the package's own, with Play next, Take over and Stop; closing it chooses nothing
- New: When a person's Play that waited starts and the Editor isn't in front, a system notification, plus the taskbar button flashing (Windows) or the Dock icon bouncing (macOS); Linux through `notify-send`. Notify when my Play starts in Preferences > AI > Coordination, on by default
- Fix: A held Play is no longer dropped when the agent's run it waits on lets go of the lock while play mode is still ending

## 1.0.7
- Fix: The AI behind each session is kept in `Logs/AgentCoordination/Agents/<owner>.json` instead of the lock's state in `Temp/`, which a restart or a crash recovery wiped, so every session showed as Other AI afterwards. Records last a week from when they were last written
- Fix: `unity-recovery.ps1 wait` no longer stops with an error when the Editor's heartbeat file is being replaced at the moment it reads it
- Fix: A session that has only claimed files shows its AI. The edit guard's hook records the AI once it knows the session: the one its hook file names (Gemini, Codex, Kiro and Antigravity registrations now pass `-Agent`), or, for `.claude/settings.local.json`, one told from the call (Claude, Cursor)

## 1.0.6
- New: `unity-recovery.ps1 restart -Owner <session>` restarts a running Editor on purpose with the arguments it was started with. The Editor refuses while play mode is on, the lock is held, scripts are compiling, a scene has unsaved changes or another session's edit claim is fresh; otherwise it tells every session and quits normally, and the script starts it again. `status` reads `starting` meanwhile, and other sessions' `wait` ends with `restarted` rather than `quit` or `crashed`
- Change: The rules say to restart the Editor only with `restart`, and only when the user asks

## 1.0.5
- Change: An edit claim holds a refresh back only while a script it covers has changed on disk, isn't imported yet and was written within the claim lifetime. Editing is read from the scripts, not the claim: a claim on scripts not written yet, or one kept fresh by a forgotten keep-alive after its edits are done, no longer stalls everyone's recompiles and runs
- Change: The rules ask agents not to run background loops that touch their claim

## 1.0.4
- Fix: An edit claim left in place after its owner's refresh has run no longer holds everyone's refreshes back. It holds them again once it's written or touched (more edits)

## 1.0.3
- Feature: Icons for 14 more AIs: Roo Code, Kilo Code, Junie, Amazon Q, Trae, Amp, Goose, OpenCode, Devin, Mistral, Kimi, GLM, Llama and Perplexity, each with light and dark Editor skins in mind; short names match only as whole words
- Change: An agent's call over MCP that puts it in line without a purpose, a priority, or an AI that can be told is refused, and nothing is queued
- Change: The icon on the left of each block's top bar in the Play Mode Queue window is as wide as the agent icon below it, so the words line up
- Fix: `SharedRefresh.TryRefresh` takes `agent:` and records the AI, so a session whose first entry in line is a refresh no longer shows as "Other AI"
- Fix: An AI named without an icon of its own ("Mistral") is shown by its name in the Play Mode Queue window, not as "Other AI"
- Fix: A session named in the block on top of the Play Mode Queue window keeps its entries in line, in their place and with their priority; the block shows only what's being done
- Fix: `Temp/CompileStatus.state` no longer reads `ok` after a compile pass that rebuilds nothing while scripts still fail: errors are kept per assembly until it compiles cleanly

## 1.0.2
- Feature: One line for everything, by priority: runs, test runs, recompiles and the lock taken by hand each have a priority from P0 (everyone is blocked) to P4 (whenever), and a session can have several in line, each with its own purpose. Waiting raises a priority slowly, `PlayModeLock.SetPriority` changes one, and dragging a block in the Play Mode Queue window sets it (`MoveInQueue` is gone)
- Feature: A session that lets go of its edit claim with changed scripts not loaded yet gets its recompile in line by itself
- Feature: The Play Mode Queue window has an icon for what each block is doing or waiting to do, and the toolbar pill reads `Playing - <session>`
- Feature: The Play Mode Queue window and the toolbar pill show, in purple, the session that goes ahead of the line for something other than playing or testing, and what it's doing: Compiling, Importing, Editing, Saving, Fixing or Holding, for how long, and when that ends at the latest
- Feature: Pressing Play while scripts are half-written, compiling or broken, or while an agent holds the lock in edit mode, waits and then starts by itself; pressing it again cancels
- Fix: A relaunch after a crash no longer stops on Unity's scene backup and Safe Mode prompts: the backups go into the crash folder, and scripts that don't compile are ignored so agents can fix them
- Fix: With Unity's AI Assistant, an agent's RunCommand no longer imports and compiles every script changed on disk before it runs. Scripts load through SharedRefresh, and an answer names the ones that aren't loaded yet
- Change: OpenAI agents (Codex, ChatGPT, GPT) are shown as Codex
- Fix: Runs started while the Editor's window is unfocused no longer draw two frames per tick
- Fix: The line stays in order of priority while play mode is held back: a turn called but not yet started gives way to anything more urgent waiting (one that has risen while waiting, or one dragged to the top), not only to something that can start right away

## 1.0.1
- Fix: The Play Mode Queue window outlines an agent's play-mode test run in blue, like any other agent play session

## 1.0.0
- Feature: Play-mode lock with a first-come queue shared by agents and people, with runs that start and end by themselves
- Feature: Play Mode Queue window, with drag to reorder the line
- Feature: Toolbar pill showing which AI holds play mode, with Stop and Take over for people
- Feature: Shared refreshes that wait until nobody is editing, and compile status by the session that claimed each file
- Feature: Play mode waits for scripts on disk to be imported and for compile errors to be fixed
- Feature: Crash recovery script: tells a crash from a quit, gathers the evidence, settles Unity's Bug Reporter by cause, and starts the Editor again
- Feature: Play sessions end by themselves when their agent is gone, or when asked from a shell
- Feature: Safe scene and asset saves through SceneEdits, and a project guard for several open Editors
- Feature: Agent instructions kept in sync in AGENTS.md, CLAUDE.md, GEMINI.md and a skill
- Feature: Settings page with the best Editor settings for agents
- Feature: Edit claims for any file, folder or pattern, enforced by a pre-edit guard for each agent tool and a git pre-commit check
- Feature: Messages between sessions, and an event journal of who did what (fed into crash evidence)
