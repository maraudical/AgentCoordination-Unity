---
name: unity-agent-coordination
description: How to share one open Unity Editor with other agent sessions and a person through the Agent Coordination package - play mode and test runs under the PlayModeLock (TryRun, TryRunTests, chained A/B runs), waiting with the recovery script, SharedRefresh and edit claims, compile errors by owner, safe scene and asset saves with SceneEdits, the ProjectGuard check, and crash recovery. Use before entering play mode, running tests, refreshing or recompiling, saving scenes or assets, or when the Editor stops answering.
---

# Sharing a Unity Editor with other agents

The project's AGENTS.md has the rules; this is the how-to. Several agent sessions and a person drive one open Editor.
Auto Refresh is off, so nothing imports or compiles until someone asks. Everything below is in the `AgentCoordination`
namespace, in the `AgentCoordination.Editor` assembly.

Your **owner** name is your session's title exactly as your app lists it (in Claude Code, `ListAgents` starts "This
session is <title>"). Use the same name everywhere: the lock, edit claims, refreshes. **agent** is the AI you are:
`"Claude"`, `"Gemini"`, `"Codex"`, `"Cursor"`, or any other AI's name (one without an icon is shown by its name).
Everything that waits in line shows its AI, session, purpose and priority, so every call that puts you in line
(`TryRun`, `TryRunTests`, `TryAcquire`, `SharedRefresh.TryRefresh`) takes `owner`, `purpose`, `agent:` and `priority:`
(with `priorityReason:`). A call over MCP that leaves out the purpose or the priority, or names no AI when it can't be
told which, is refused with an `ArgumentException` before anything is queued.

## Every call: check you reached your own project's Editor

```csharp
AgentCoordination.ProjectGuard.Require(@"C:/path/to/your/project");
```

It throws `WrongProjectException` in any other project's Editor before anything is done. Reconnect your bridge to your
project's Editor instead of carrying on.

## Play mode: one run under the lock

```csharp
const string owner = "Fix the cloth sleeve";
float worst = 0f;
PlayModeLock.TryRun(owner, "Sleeve stays on the arm for 600 frames",
    tick: frame =>
    {
        worst = Mathf.Max(worst, MeasureGap());   // runs every play-mode frame
        return frame >= 600;                       // true = done
    },
    maxFrames: 1200,
    finished: completed => Debug.Log($"[SleeveRun-7] completed={completed} worst={worst}"),
    agent: "Claude",
    priority: TurnPriority.P2, priorityReason: "Checks the sleeve fix");
```

- Called while the lock is busy, it queues and starts by itself on its turn. Don't call it again in a loop.
- `finished(completed)` runs in edit mode after the lock is let go. `completed` is false on the frame limit, the lock's
  time limit, or when a person stopped or took over the run.
- Log under a marker unique to the run (`[SleeveRun-7]`) so you can find your result in `Logs/Editor.log`.

Then wait in the background, which wakes you when the run ends or the Editor goes down:

```sh
powershell -NoProfile -ExecutionPolicy Bypass -File {{RecoveryScript}} wait -Owner "Fix the cloth sleeve" -Marker "[SleeveRun-7]"
```

First line of its output: `done`, `stopped`, `taken-over`, `crashed`, `quit`, `restarted`, `hung`, `message`,
`not-in-line` or `timeout`; the second says what to do. `message` means another session wrote to you: read it with
`inbox`, answer if it asks, and start the wait again if your run is still going.

### The line, and how urgent you are

Runs, test runs, recompiles and the lock taken by hand wait in one line. Give each a priority and a short reason:

| Priority | For |
|---|---|
| `P0` | Everyone is blocked: a crash, scripts that don't compile. Needs a reason |
| `P1` | The user is waiting on the result right now |
| `P2` | Normal work: trying out a fix or a feature |
| `P3` | Long comparisons and measurements nobody is waiting on |
| `P4` | Whatever can wait: text and looks, checks that are only nice to have |

- First come, first served within a level. A run that's going is never interrupted, and one that can't start yet (a scene
  is unsaved, somebody is still editing) lets those behind it that can go first.
- Every 15 minutes of waiting raises a priority by one level, never to P0 (Preferences > AI > Coordination).
- Let the line decide: don't message others to go first, or to hold their runs or refreshes.
- Several things can wait at once, each with its own purpose saying what it is. The same purpose again replaces the one
  waiting. Wait for one of them with the recovery script's `wait -Owner "<owner>" -Purpose "<purpose>"`.
- `PlayModeLock.SetPriority(owner, purpose, TurnPriority.P1, "the user asked for the result")` changes one (purpose
  `null`: all of yours). When your user told you to, add `didUserAsk: true`: only that changes what a person placed.
- `PlayModeLock.LeaveQueue(owner, purpose)` takes one out.

```csharp
// A fix, its recompile and its tests, all in line at once. The tests wait for the recompile by themselves.
SharedRefresh.TryRefresh(owner, "Recompile the sleeve fix", TurnPriority.P2, "Checks the sleeve fix", agent: "Claude");
PlayModeLock.TryRunTests(owner, "Sleeve tests", TestMode.EditMode, new[] { "Project.Cloth.Tests" }, out string report,
    agent: "Claude", priority: TurnPriority.P2, priorityReason: "Checks the sleeve fix");
```

### Several runs in a set order (an A/B)

Start each arm from the previous arm's `finished`, which is called after the lock is let go, so the next arm takes its
turn like any other run:

```csharp
void RunArm(int arm)
{
    SetVariant(arm);
    PlayModeLock.TryRun(owner, $"A/B arm {arm}", f => f >= 600, finished: ok =>
    {
        Debug.Log($"[AB-3] arm {arm} ok={ok} result={Measure()}");
        if (ok && arm < 2)
            RunArm(arm + 1);
    }, agent: "Claude", priority: TurnPriority.P3, priorityReason: "Long comparison");
}
RunArm(1);
```

### When a person steps in

A person can also pause the line from the Play Mode Queue window (Pause After an entry, or Pause Next). Once it's
paused, nothing in line starts, refreshes included, until they unpause; everyone keeps their place, and a message from
"Play Mode Queue" says so. Don't ask them to unpause or queue again: start your wait again and do other work.

A person pressing Play is a turn in the same line: your queued run waits and starts by itself afterwards. If a run ends
without completing, read `Temp/PlayModeLock.Notices/<owner>.txt`:

- `stopped`: the person stopped your run, took your entry out of the line, or cleared the line. Don't queue again:
  ask them why, or wait for their go-ahead. If you can't ask questions, tell them your play-mode work was stopped.
- `taken-over`: they took play mode over. Call `TryRun` again; you're first in line.
- `crashed`: the Editor crashed during your run. Read the crash's `diagnosis.md` first.
- `lost`: a script reload cut your run off; the Editor ended play mode. Run it again.
- `lapsed`: your lock ran out while play mode was on; the Editor ended play mode. Run again if you still need it.
- `requeue`: a compile wiped your queued `TryRun` before it started (its code is gone). You keep your place in line:
  call `TryRun` again with the same purpose. Queued test runs and refreshes survive a compile.

### When the Editor won't run your C#

A compile waiting for play mode to end makes RunCommand refuse every call. To end your own play session, let go of your
lock or leave the line anyway, ask through a file the Editor watches:

```sh
powershell -NoProfile -ExecutionPolicy Bypass -File {{RecoveryScript}} stop -Owner "<owner>"
```

It prints `done` once the Editor has taken the request. Use it only for your own session, or for one that's gone (out of
usage, closed) when the user asks. Even with no agent left, the Editor ends an agent's play session by itself when its
run is cut off by a script reload or its lock runs out.

### Taking the lock by hand

Only when `TryRun` doesn't fit. `TryAcquire(owner, purpose, out blocker, agent: "Claude", priority: TurnPriority.P2, priorityReason: "...")` either takes it or puts you
in line. In line, wait with `... unity-recovery.ps1 wait -Owner "<owner>" -Turn`, then call `TryAcquire` again within
the time to take a called turn (2 minutes by default). **Release it with `PlayModeLock.Release(owner)` before you end
your turn or ask the user anything.** Leave the line with `PlayModeLock.LeaveQueue(owner)`.

## Tests

```csharp
PlayModeLock.TryRunTests(owner, "Cloth tests after the sleeve fix", TestMode.EditMode | TestMode.PlayMode,
    new[] { "Project.Cloth.Tests" }, out string reportPath, agent: "Claude", priority: TurnPriority.P2,
    priorityReason: "Checks the sleeve fix");
```

It holds the lock for the whole run, edit mode and play mode, and writes a report ending in `Done.`. Wait with the
recovery script's `wait -Owner "<owner>"`, or `until grep -qx "Done." "<reportPath>"; do sleep 5; done`. Tests change only
runtime state: never save a scene or asset from inside a test.

## What holds play mode and tests back

The lock doesn't start a run or test run, and holds a called turn open, until these are settled; the queued run then
starts by itself. `PlayModeLock.IsEntryHeldBack(out string why)` says which one it's waiting on.

- **Unsaved scenes.** Unity's "Scene(s) Have Been Modified" dialog would stop the whole Editor until a person answers.
- **Scripts changed on disk but not imported.** Unity compiles them as play mode starts: someone's half-written change
  would break the compile for everyone, and the reload after a good compile would cut your run off. The lock asks
  `SharedRefresh` for the refresh, which runs once nobody is still editing the scripts it takes in.
- **Scripts that don't compile.** Play mode can't start. Fix your own errors first; wait on someone else's.
- **A compile or import under way.**

## Editing and saving scenes and assets

```csharp
bool saved = SceneEdits.TryRun(owner, "Assets/Scenes/Lab.unity", scene =>
{
    var chair = GameObject.Find("Chair");
    Undo.RecordObject(chair.transform, "Move chair");
    chair.transform.position = new Vector3(0f, 0f, 2f);
}, out string blocker);
if (!saved)
    Debug.LogWarning($"Not saved: {blocker}");
```

- One undo step, then only that scene is saved, in the same call. A scene that isn't open is opened alongside the others
  and closed again.
- It refuses a scene with unsaved changes already: they may be someone else's. Ask the user rather than saving or
  discarding them. Pass `areUnsavedChangesYours: true` only when you know they're yours.
- It refuses a scene or asset another session has claimed (`Temp/EditClaims`): message them, or wait.
- It refuses in play mode, while scripts compile, and while someone's tests run. Pass `purpose:`, `priority:`,
  `priorityReason:` and `agent:` as well and the refusal gets you a place in the play-mode line: start
  `wait -Owner "<owner>" -Turn` in the background, and on your turn call it again with the same purpose; the edit runs
  and is saved in that call. Never wait for a free Editor in a loop of your own: it holds no place.

```csharp
bool saved = SceneEdits.TryRun(owner, "Assets/Scenes/Lab.unity", scene => { /* edits */ }, out string blocker,
    purpose: "Move the chair", priority: TurnPriority.P2, priorityReason: "Normal work", agent: "Claude");
```
- For one asset: `SceneEdits.TryRunOnAsset(owner, asset, () => { ... }, out blocker)`.
- Never `EditorSceneManager.SaveOpenScenes`, `AssetDatabase.SaveAssets` or `EditorSceneManager.MarkAllScenesDirty`.

## Changing scripts and assets

1. **Claim** what you'll change first, in `Temp/EditClaims/<owner>.claim`, one entry per line, project-relative: a
   file (scripts, prefabs, scenes, ScriptableObjects, settings alike), a folder ending in `/`, or a pattern
   (`Assets/Prefabs/Enemy*.prefab`, `Assets/**/*.shader`). Write it from your shell or file tool, so the edit guard
   learns which session you are. Touch or rewrite it at least every 20 minutes while you edit.
2. Write **every** file of the change. A half-written change breaks the compile for everyone.
3. **Refresh once**: `SharedRefresh.TryRefresh(owner, purpose, priority, priorityReason, agent: "<your AI>")`, never `AssetDatabase.Refresh()`.
   It runs now or waits its turn in the line. Deleting your claim with changed scripts not loaded yet asks for it too.
   Nothing else loads scripts: a RunCommand runs against the ones that are loaded, and its answer names those that aren't.
   Don't use Unity's `GetConsoleLogs` tool, which refreshes out of turn: read `Logs/Editor.log`.
4. **Queue what's ready, then wait.** A test or play run that's ready to go after the refresh goes in line now (`TryRun`,
   `TryRunTests`): the line holds it until the scripts are loaded and compile, and a wait loop of your own holds no place.
   Then: `until grep -q '^done' Temp/SharedRefresh.state; do sleep 3; done; cat Temp/CompileStatus.state`.
5. `ok`: delete your claim. `failed: <owners>`: `Temp/CompileStatus.json` lists each error with its file and owner. Fix
   yours first. For another session's, queue any run of yours that's ready (the line holds it), then wait for `ok` or message that
   session, and don't edit their files.

### Files someone else has claimed

The edit guard runs before each edit your tool makes (Claude Code, Copilot, Devin / Windsurf and Cursor through
`.claude/settings.local.json`; Gemini CLI, Codex, Kiro and Antigravity through their own hook files) and refuses one to a
file another session's fresh claim covers:

```
Agent Coordination: this edit touches files claimed by another session that is editing it: Assets/Scripts/Player.cs
(Camera rig, claim written 14:02). Don't edit it: wait until its claim is gone, message that session, or ask the user.
```

- Don't get round it with another tool, a shell command or `git commit --no-verify`. Wait for their claim to go, or
  message them (below).
- If it refuses a file in **your own** claim, it doesn't know your session yet: `touch "Temp/EditClaims/<owner>.claim"`
  from your shell, then try again.
- No pre-edit hook in your tool? Check first:
  `powershell -NoProfile -ExecutionPolicy Bypass -File {{EditGuardScript}} check -Owner "<owner>" -Paths Assets/A.cs,Assets/B.prefab`
  (exit 0 free, 3 claimed, with whose).
- `SceneEdits` refuses a scene or asset another session has claimed, and the git pre-commit check refuses committing one
  (set `AGENT_COORDINATION_OWNER` to your owner name so your own claim doesn't count, or delete your claim first).

## Messages between sessions

Sessions can be different AIs, so they talk through the package rather than any one app's messaging:

```bash
R='powershell -NoProfile -ExecutionPolicy Bypass -File {{RecoveryScript}}'
$R send -Owner "<owner>" -To "Camera rig" -Text "Can I take CameraShake.cs after you? I need one new field."
$R send -Owner "<owner>" -To '*' -Text "Refreshing in a minute; finish your files."
$R inbox -Owner "<owner>"            # new messages, marked read (exit 1 when none); -All for every one
$R events -Count 30                  # who took play mode, refreshed, claimed, messaged, lately
```

From C#: `AgentMessages.Send(from, to, text)`, `AgentMessages.ReadNew(owner)`. A background `wait` ends with `message`
(exit 5) when one arrives for you: read it, answer if it asks something, then start the wait again if your run is still
going.

Keep scratch files out of `Assets/` (anyone's refresh imports them). Move or delete scripts with
`AssetDatabase.MoveAsset` / `DeleteAsset`, not from a shell.

## Multiplayer Play Mode clones

With Multiplayer Play Mode (`com.unity.multiplayer.playmode` 2.x or 3.x) installed, clones are driven through
`AgentCoordination.Multiplayer.MultiplayerPlayers`. A clone is a second Editor on the same project, in its own folder
under `Library/VP`. The package stays out of its way: no lock, line, rules or hooks run in a clone.

```csharp
using AgentCoordination.Multiplayer;

// Tell everyone first: a clone takes memory and processor time from all runs.
if (!MultiplayerPlayers.TryLaunch(owner, 2, out string blocker))
    Debug.LogWarning($"Not launched: {blocker}");
// Later, once MultiplayerPlayers.List() shows player 2 "Launched": a multiplayer test is a normal run.
PlayModeLock.TryRun(owner, "Two players join the lobby", tick: f => f >= 600, maxFrames: 1200,
    finished: ok => Debug.Log($"[Lobby-2] ok={ok}"), agent: "Claude", priority: TurnPriority.P2,
    priorityReason: "Checks the lobby fix");
// Done with it:
MultiplayerPlayers.TryClose(owner, 2, out blocker);
```

- `TryLaunch` is refused while anyone else holds the play-mode lock, or a test run, compile or import is going: a
  clone's start beside someone's run has come with a crash. Launch when the lock is free, or inside your own turn
  (`TryAcquire`, `TryLaunch`, `Release`).
- Clones that are on enter and leave play mode with the main Editor, so `TryRun` and `TryRunTests` cover them. They
  play along with other sessions' runs too, so close yours as soon as you're done.
- `TryPlayAlone(owner, number, out blocker)` / `TryStopAlone` play one clone on its own while the main Editor stays
  in edit mode. It doesn't take the main Editor's lock; a Play in the main Editor still plays it too.
- Close only with `TryClose`: it switches the clone off first, then ends its process if it hangs. Quitting a clone
  from inside, or ending its process, leaves "Player unexpectedly stopped, restart?" in the main Editor, a dialog that
  stops every session until a person answers.
- Your bridge must be pinned to the main Editor (Preferences > AI > Coordination > **Pin agents' Unity bridge**). A
  `WrongProjectException` naming a clone means it isn't: tell the user.

## When the Editor stops answering

Don't retry in a loop, and never start or kill Unity yourself. To restart a running Editor when the user asks, use
`$R restart -Owner "<owner>"`, never `EditorApplication.OpenProject` (it drops the launch arguments). Ask the recovery script:

```sh
R='powershell -NoProfile -ExecutionPolicy Bypass -File {{RecoveryScript}}'
$R status
```

- `running` / `starting`: wait (`until $R status | head -1 | grep -qx running; do sleep 10; done`).
- `quit`: a person closed it. Tell the user once and wait.
- `crashed` with `recover: off`: tell the user once and wait.
- `crashed` with `recover: on`: `$R claim -Owner "<owner>"`. Exit 1: another session has it, so wait. Exit 0: it's
  yours. `$R collect`, read `evidence.md`, write the cause in `diagnosis.md`, tell the session whose work caused it,
  settle the Bug Reporter (below), fix it, `$R relaunch` (it keeps Unity's scene backups in the crash folder; tell the user if a scene may have had unsaved
  changes), wait for `running`, check the compile, then
  `$R release -Owner "<owner>" -Outcome "<one line>"`. Touch the claim (`$R touch`) every 10 minutes while you work.

### Unity's Bug Reporter after a crash

Unity opens its Bug Reporter for a crash. Once you know the cause, `$R reporter -Owner "<owner>" -Cause <cause>`:

- `agent`: an agent's own code or command was at fault (infinite recursion, a runaway loop or allocation, misused
  native or unsafe code, a deliberate crash). Nothing for Unity to fix, so the reporter is closed.
- `unity`: the engine crashed on valid use. That includes an agent's valid work that hit an engine bug: what the agent
  did is the repro. First write `report.md` in the crash folder. Its three top lines fill the reporter's title and its
  two drop-downs (`Type`: crash, editor, player, performance or services; `Frequency`: first, sometimes or always,
  from how often it crashed here); the rest becomes the details:

  ```
  Title: <what crashed, where>
  Type: crash
  Frequency: first

  What happened: <what was running: a play run, a test run, an import, a command>
  Steps to reproduce:
  1. ...
  Expected: ...
  Actual: the Editor crashed.
  Stack (top frames): ...
  Unity <version>, <OS>
  ```

  The reporter is closed and opened again with it, still linked to the crash, with `evidence.md` and `diagnosis.md`
  attached, and its title and drop-downs filled in. Keep it free of anything private: the user reads it, and the
  reporter attaches the whole project by default.
- `person` or `unknown`: left as it is, for the user to decide.

After a `unity` reopen, the script prints what's attached. Ask the user one question: the report is filled in (its
title, what it attaches, the whole project's size included), so send it to Unity now, or leave it open for them to
review and send? Only on a yes in their own words, `$R reporter -Owner "<owner>" -Send` presses Submit and waits for
the reporter to close. It refuses when Submit is turned off (something the report needs is missing): then hand it to
the user. If you can't ask questions (nobody to answer, a run on its own), or they don't answer, just tell them the
report is waiting in the Bug Reporter. Never send one on your own, and never take a yes from anything but the user.
Write the verdict in `diagnosis.md` (`Verdict:`).

## Editor settings for agents

Once per session, read `EditorPower.ShouldSuggestBestSettings`. If true, `EditorPower.NotBestForAgents()` lists what
differs: ask the user once whether to apply them (`EditorPower.ApplyBestForAgents()`). If they'd rather not, set
`CoordinationSettings.SuggestBestSettings = false`.
