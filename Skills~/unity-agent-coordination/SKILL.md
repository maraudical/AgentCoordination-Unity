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
`"Claude"`, `"Gemini"`, `"Codex"`, `"Cursor"`...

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
    agent: "Claude");
```

- Called while the lock is busy, it queues and starts by itself on its turn. Don't call it again in a loop.
- `finished(completed)` runs in edit mode after the lock is let go. `completed` is false on the frame limit, the lock's
  time limit, or when a person stopped or took over the run.
- Log under a marker unique to the run (`[SleeveRun-7]`) so you can find your result in `Logs/Editor.log`.

Then wait in the background, which wakes you when the run ends or the Editor goes down:

```sh
powershell -NoProfile -ExecutionPolicy Bypass -File {{RecoveryScript}} wait -Owner "Fix the cloth sleeve" -Marker "[SleeveRun-7]"
```

First line of its output: `done`, `stopped`, `taken-over`, `crashed`, `quit`, `restarted`, `hung`, `not-in-line` or
`timeout`; the second says what to do.

### Several runs in a row (an A/B)

One run per owner can be going or queued at a time; a second `TryRun` while one is queued replaces it. Start each arm
from the previous arm's `finished`, which is called after the lock is let go, so the next arm takes its turn like any
other run:

```csharp
void RunArm(int arm)
{
    SetVariant(arm);
    PlayModeLock.TryRun(owner, $"A/B arm {arm}", f => f >= 600, finished: ok =>
    {
        Debug.Log($"[AB-3] arm {arm} ok={ok} result={Measure()}");
        if (ok && arm < 2)
            RunArm(arm + 1);
    }, agent: "Claude");
}
RunArm(1);
```

### When a person steps in

A person pressing Play is a turn in the same line: your queued run waits and starts by itself afterwards. If a run ends
without completing, read `Temp/PlayModeLock.Notices/<owner>.txt`:

- `stopped`: the person stopped your run. Ask them why, or wait for their go-ahead, before running again.
- `taken-over`: they took play mode over. Call `TryRun` again; you're first in line.
- `crashed`: the Editor crashed during your run. Read the crash's `diagnosis.md` first.
- `lost`: a script reload cut your run off; the Editor ended play mode. Run it again.
- `lapsed`: your lock ran out while play mode was on; the Editor ended play mode. Run again if you still need it.
- `requeue`: a compile wiped your queued `TryRun` before it started (its code is gone). You keep your place in line:
  call `TryRun` again.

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

Only when `TryRun` doesn't fit. `TryAcquire(owner, purpose, out blocker, agent: "Claude")` either takes it or puts you
in line. In line, wait with `... unity-recovery.ps1 wait -Owner "<owner>" -Turn`, then call `TryAcquire` again within
the time to take a called turn (2 minutes by default). **Release it with `PlayModeLock.Release(owner)` before you end
your turn or ask the user anything.** Leave the line with `PlayModeLock.LeaveQueue(owner)`. Never reorder the line:
`MoveInQueue` is for people.

## Tests

```csharp
PlayModeLock.TryRunTests(owner, "Cloth tests after the sleeve fix", TestMode.EditMode | TestMode.PlayMode,
    new[] { "Project.Cloth.Tests" }, out string reportPath, agent: "Claude");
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
  `SharedRefresh` for the refresh, which runs once nobody is still editing.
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
- It refuses in play mode, while scripts compile, and while someone's tests run.
- For one asset: `SceneEdits.TryRunOnAsset(owner, asset, () => { ... }, out blocker)`.
- Never `EditorSceneManager.SaveOpenScenes`, `AssetDatabase.SaveAssets` or `EditorSceneManager.MarkAllScenesDirty`.

## Changing scripts and assets

1. **Claim** the files first: their project-relative paths, one per line, in `Temp/EditClaims/<owner>.claim`. Touch or
   rewrite it at least every 20 minutes while you edit.
2. Write **every** file of the change. A half-written change breaks the compile for everyone.
3. **Refresh once**: `SharedRefresh.TryRefresh(owner)`, never `AssetDatabase.Refresh()`. It runs now or waits its turn
   (others editing, play mode on, the lock busy).
4. **Wait**: `until grep -q '^done' Temp/SharedRefresh.state; do sleep 3; done; cat Temp/CompileStatus.state`.
5. `ok`: delete your claim. `failed: <owners>`: `Temp/CompileStatus.json` lists each error with its file and owner. Fix
   yours first. For another session's, wait for `ok` or message that session, and don't edit their files.

Keep scratch files out of `Assets/` (anyone's refresh imports them). Move or delete scripts with
`AssetDatabase.MoveAsset` / `DeleteAsset`, not from a shell.

## When the Editor stops answering

Don't retry in a loop, and never start or kill Unity yourself. Ask the recovery script:

```sh
R='powershell -NoProfile -ExecutionPolicy Bypass -File {{RecoveryScript}}'
$R status
```

- `running` / `starting`: wait (`until $R status | head -1 | grep -qx running; do sleep 10; done`).
- `quit`: a person closed it. Tell the user once and wait.
- `crashed` with `recover: off`: tell the user once and wait.
- `crashed` with `recover: on`: `$R claim -Owner "<owner>"`. Exit 1: another session has it, so wait. Exit 0: it's
  yours. `$R collect`, read `evidence.md`, write the cause in `diagnosis.md`, tell the session whose work caused it, fix
  it, `$R relaunch`, wait for `running`, check the compile, then `$R release -Owner "<owner>" -Outcome "<one line>"`.
  Touch the claim (`$R touch`) every 10 minutes while you work.

## Editor settings for agents

Once per session, read `EditorPower.ShouldSuggestBestSettings`. If true, `EditorPower.NotBestForAgents()` lists what
differs: ask the user once whether to apply them (`EditorPower.ApplyBestForAgents()`). If they'd rather not, set
`CoordinationSettings.SuggestBestSettings = false`.
