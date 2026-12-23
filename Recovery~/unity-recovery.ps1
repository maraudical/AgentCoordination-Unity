<#
.SYNOPSIS
Crash recovery for the agent sessions sharing one Unity Editor (Agent Coordination). Run it from the project folder.

.DESCRIPTION
The Editor records how it was started in Logs/AgentCoordination/Editor.json each time its scripts load (EditorLaunch.cs),
and marks it when it quits normally. From that, this script tells a crash from a person closing the Editor, lets the
first agent to notice take on the recovery while the others wait, gathers the evidence and starts the Editor again the
way it was started.

  status                                First line: running | starting | crashed | quit | unknown. Then details, with an
                                        "unresponsive:" line while a running Editor isn't ticking (busy, held by a
                                        dialog, or neither).
                                        crashed includes an Editor that has logged its crash but is still writing the
                                        crash dump before it exits.
  wait     -Owner <session> [-Purpose <text>] [-Turn] [-Marker <text>] [-TimeoutMinutes <n>]
                                        Wait in the background for your play-mode run, test run or turn, and wake up on
                                        whatever ends it. First line: done | turn | stopped | taken-over | lost |
                                        lapsed | requeue | crashed | quit | restarted | hung | message | not-in-line | timeout;
                                        then what to do. A stalled Editor that's busy (using the CPU: a long frame or
                                        editor call) is waited on up to "Editor busy up to"; hung is for one held by a
                                        dialog, one stalled without using the CPU, or one busy past that. Without -Turn it waits until you've let go of the lock (after
                                        your run's finished callback), or until -Marker appears in the Editor log; with
                                        -Turn, until it's your turn in line. Exit 0 done/turn, 1 timeout, 2 not-in-line
                                        or bad arguments, 3 a notice (stopped, taken-over, lost, lapsed or requeue: see
                                        its second line), 4 the Editor is down, dying or unresponsive, 5 a message.
  stop     -Owner <session>             Ask the Editor to end your own play session, let go of your lock, or take you out
                                        of the line, whichever applies, without its C# (when RunCommand refuses calls, a
                                        compile waiting for play mode to end, say). Handled within a second while the
                                        Editor runs. Only for your own session, or for one that's gone (out of usage,
                                        closed) when the user asks.
  claim    -Owner <session>             Take on the recovery (exit 0), or say who has it (exit 1). Refused while
                                        "Recover from crashes" is off (Preferences > AI > Coordination).
  touch    -Owner <session>             Keep your claim fresh: one untouched for the crash recovery claim lifetime
                                        (Preferences > AI > Coordination, 20 minutes by default) passes to the next claimant.
  collect  -Owner <session>             Gather the logs and the state at the crash into a new crash report folder.
  relaunch -Owner <session>             Start the Editor again (only while it's down and the claim is yours), without the
                                        two prompts that would leave it waiting for a person: the scene backups Unity made
                                        go into the crash folder first (scene-backup), and scripts that don't compile are
                                        ignored rather than opening Safe Mode, where the packages agents work through
                                        aren't loaded. A prompt that comes up all the same is answered the same way.
  restart  -Owner <session>             Restart a running Editor on purpose, with the arguments it was started with (never
                                        EditorApplication.OpenProject or killing it: those drop them). The Editor refuses
                                        while play mode is on, a session holds the lock, scripts are compiling, a scene
                                        has unsaved changes or another session's edit claim is fresh. Otherwise it tells
                                        every session, quits normally and is started again; queued runs, test runs and
                                        refreshes are dropped (a clean quit deletes Temp). Exit 0 restarted, 1 refused
                                        or not taken.
  reporter -Owner <session> -Cause <agent|person|unity|unknown> [-Folder <crash folder>]
                                        Deal with the Bug Reporter Unity opened for this project's crash, by what caused
                                        it (the claim's holder only). agent: an agent's own mistake, nothing for Unity
                                        to fix: it's closed. unity: the engine crashed on valid use: it's opened again
                                        from the crash folder's report.md (its Title, Type and Frequency lines fill the
                                        title and the two drop-downs, the rest the details), with evidence.md and
                                        diagnosis.md attached, still linked to the crash. person or unknown: it's left
                                        as it is. Nothing is sent: the agent asks the user whether to send it.
  reporter -Owner <session> -Send       Press Submit on the report reopened above. Only after the user said yes to
                                        sending it, in their own words.
  release  -Owner <session> -Outcome <one line>   Finish the recovery.
  send     -Owner <session> -To <session or *> -Text <message>
                                        Send a message to another session sharing this Editor (whatever AI it is), or
                                        to every session with -To '*'. Its wait wakes with 'message'.
  inbox    -Owner <session> [-All]      Print the messages you haven't read (and mark them read); -All prints every
                                        message you were sent. Exit 0 with messages, 1 without.
  events   [-Count <n>]                 Print the last n entries of the event journal (Logs/AgentCoordination/
                                        Events.jsonl): who took or let go of play mode, refreshes, claims, messages.

wait also wakes with 'message' (exit 5) when a message for you arrives; read it with inbox, then wait again if your run
is still going.

From bash:
  R='powershell -NoProfile -ExecutionPolicy Bypass -File Packages/com.maraudical.agent-coordination/Recovery~/unity-recovery.ps1'
  $R status
  $R wait -Owner "<session>"          (run in the background right after TryRun / TryRunTests)
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('status', 'claim', 'touch', 'collect', 'relaunch', 'restart', 'release', 'wait', 'stop', 'reporter', 'send', 'inbox', 'events', 'answer-prompts')]
    [string]$Command,
    [string]$Owner,
    [string]$Outcome = '',
    [switch]$Turn,
    [string]$Marker = '',
    [string]$Purpose = '',
    [double]$TimeoutMinutes = 60,
    [string]$Cause = '',
    [string]$Folder = '',
    [switch]$Send,
    [string]$To = '',
    [string]$Text = '',
    [int]$ProcessId = 0,
    [switch]$All,
    [int]$Count = 40,
    [string]$Project = (Get-Location).Path
)

$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path -LiteralPath $Project).Path
$Root = Join-Path $Project 'Logs/AgentCoordination'
$LaunchFile = Join-Path $Root 'Editor.json'
$RecoveryDir = Join-Path $Root 'Recovery'
$ClaimFile = Join-Path $RecoveryDir 'claim.json'
$LaunchedFile = Join-Path $RecoveryDir 'launched.json'
$AttemptsFile = Join-Path $RecoveryDir 'attempts.log'
$CrashesDir = Join-Path $Root 'Crashes'
$SettingsFile = Join-Path $Project 'UserSettings/AgentCoordination.asset'
$HeartbeatFile = Join-Path $Project 'Temp/AgentCoordination.heartbeat'
$LockFile = Join-Path $Project 'Temp/PlayModeLock.json'
$TurnFile = Join-Path $Project 'Temp/PlayModeLock.turn'
$NoticeDir = Join-Path $Project 'Temp/PlayModeLock.Notices'
$RefreshStateFile = Join-Path $Project 'Temp/SharedRefresh.state'
$CompileStateFile = Join-Path $Project 'Temp/CompileStatus.state'
$ScriptAssembliesDir = Join-Path $Project 'Library/ScriptAssemblies'
$EventsFile = Join-Path $Root 'Events.jsonl'
$MessagesDir = Join-Path $Root 'Messages'

# Tried a few times: a file held for a moment by its writer reads again a few milliseconds later.
function Read-Json([string]$Path) {
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        if (-not (Test-Path -LiteralPath $Path)) { return $null }
        try { return (Get-Content -LiteralPath $Path -Raw -ErrorAction Stop | ConvertFrom-Json) } catch { Start-Sleep -Milliseconds 20 }
    }
    return $null
}

# Written beside the file and moved over it in one step, like the Editor's own state files, so another session reading
# it at that moment sees the old text or the new, never half.
function Write-Json([string]$Path, $Value) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    $temporary = "$Path.tmp"
    [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 5))
    for ($attempt = 1; ; $attempt++) {
        try { Move-Item -LiteralPath $temporary -Destination $Path -Force -ErrorAction Stop; return }
        catch {
            if ($attempt -ge 4) { [IO.File]::WriteAllText($Path, ($Value | ConvertTo-Json -Depth 5)); Remove-Item -LiteralPath $temporary -ErrorAction SilentlyContinue; return }
            Start-Sleep -Milliseconds 20
        }
    }
}

function Get-UtcNow { return (Get-Date).ToUniversalTime() }

# A small file's text, or '' when it's missing or the Editor is writing it this moment.
function Read-Text([string]$Path) {
    try { if (Test-Path -LiteralPath $Path) { return [string](Get-Content -LiteralPath $Path -Raw -ErrorAction Stop) } } catch { }
    return ''
}

function ConvertFrom-Utc([string]$Text) {
    return [DateTime]::Parse($Text, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
}

# A value from the settings (CoordinationSettings, saved by Unity as YAML text), or $Default when it isn't there.
function Get-Setting([string]$Name, $Default) {
    if (-not (Test-Path -LiteralPath $SettingsFile)) { return $Default }
    foreach ($line in Get-Content -LiteralPath $SettingsFile) {
        if ($line -match "^\s*m_${Name}:\s*(.*?)\s*$") { return $Matches[1] }
    }
    return $Default
}

function Test-RecoveryOn { return (Get-Setting 'RecoverFromCrashes' '0') -eq '1' }

$ClaimStaleMinutes = [double]::Parse((Get-Setting 'RecoveryClaimLifetimeMinutes' '20'), [Globalization.CultureInfo]::InvariantCulture)


# The process, if it's still the one that was recorded (same id and start time), else $null.
function Get-LiveProcess($Id, [string]$StartUtc) {
    if (-not $Id) { return $null }
    $process = Get-Process -Id $Id -ErrorAction SilentlyContinue
    if ($null -eq $process) { return $null }
    if ($StartUtc) {
        try {
            if ([Math]::Abs(($process.StartTime.ToUniversalTime() - (ConvertFrom-Utc $StartUtc)).TotalSeconds) -gt 5) { return $null }
        } catch { }
    }
    return $process
}

# True when an Editor started some other way (a person reopening it from the Hub, say) is open on this project but hasn't
# recorded itself yet: it's still loading. Only its -projectPath is looked at.
function Test-OtherEditorOpen($Launch) {
    try {
        $project = [IO.Path]::GetFullPath($Project).TrimEnd('\', '/')
        foreach ($process in Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" -ErrorAction Stop) {
            if ($Launch -and $process.ProcessId -eq $Launch.ProcessId) { continue }
            if ($process.CommandLine -match '-projectPath\s+("([^"]+)"|(\S+))') {
                $path = if ($Matches[2]) { $Matches[2] } else { $Matches[3] }
                if ([IO.Path]::GetFullPath($path).TrimEnd('\', '/') -ieq $project) { return $true }
            }
        }
    } catch { }
    return $false
}

# The last $Bytes of a file as text, read while the Editor still has it open; empty when it can't be read.
function Get-FileTail([string]$Path, [int]$Bytes = 1MB) {
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return '' }
    try {
        $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]'ReadWrite, Delete')
        try {
            $start = [Math]::Max(0, $stream.Length - $Bytes)
            $stream.Position = $start
            $buffer = New-Object byte[] ($stream.Length - $start)
            $read = $stream.Read($buffer, 0, $buffer.Length)
            return [Text.Encoding]::UTF8.GetString($buffer, 0, $read)
        } finally { $stream.Dispose() }
    } catch { return '' }
}

# True once the Editor has logged its crash ("Crash!!!" from Unity's crash handler). Its process can live on for minutes
# after that while it writes the crash dump, so this is checked as well as whether the process is gone.
function Test-CrashLogged($Launch) {
    return (Get-FileTail $Launch.LogPath) -match '(?m)^Crash!!!\s*$'
}

function Get-EditorState {
    $launch = Read-Json $LaunchFile
    if ($null -eq $launch) { return 'unknown' }
    if (Get-LiveProcess $launch.ProcessId $launch.ProcessStartUtc) {
        if (Test-CrashLogged $launch) { return 'crashed' }
        return 'running'
    }
    $launched = Read-Json $LaunchedFile
    if ($null -ne $launched -and (Get-LiveProcess $launched.ProcessId $launched.ProcessStartUtc)) { return 'starting' }
    if (Test-OtherEditorOpen $launch) { return 'starting' }
    if (Test-Restarting $launch) { return 'starting' }
    if ($launch.QuitCleanly) { return 'quit' }
    return 'crashed'
}

# True while an agent's restart (restart) of the recorded Editor is under way: asked for within the last 5 minutes.
function Test-Restarting($Launch) {
    if (-not $Launch -or -not $Launch.RestartBy -or -not $Launch.RestartUtc) { return $false }
    try { return ((Get-UtcNow) - (ConvertFrom-Utc $Launch.RestartUtc)).TotalMinutes -lt 5 } catch { return $false }
}

function Test-ClaimStale($Claim) {
    try { return ((Get-UtcNow) - (ConvertFrom-Utc $Claim.TouchedUtc)).TotalMinutes -gt $ClaimStaleMinutes } catch { return $true }
}

function Require-Owner {
    if ([string]::IsNullOrWhiteSpace($Owner)) { Write-Output 'Give -Owner <your session name>.'; exit 2 }
}

function Add-Attempt([string]$Line) {
    New-Item -ItemType Directory -Force -Path $RecoveryDir | Out-Null
    [IO.File]::AppendAllText($AttemptsFile, "$((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) $Line`n")
    Add-Event 'recovery' $Owner $Line
}

# One line in the event journal the Editor keeps (EventLog.cs), in the same shape. Never fails the command.
function Add-Event([string]$Kind, [string]$Who, [string]$Detail) {
    try {
        New-Item -ItemType Directory -Force -Path $Root | Out-Null
        $entry = [ordered]@{ Time = (Get-UtcNow).ToString('o'); Kind = $Kind; Owner = [string]$Who; Detail = [string]$Detail }
        $line = ($entry | ConvertTo-Json -Compress) + "`n"
        $stream = [IO.File]::Open($EventsFile, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        try { $bytes = [Text.Encoding]::UTF8.GetBytes($line); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    } catch { }
}

# The last $Lines entries of the event journal, as text lines "HH:mm:ss kind owner: detail".
function Get-EventTail([int]$Lines) {
    $result = @()
    if (-not (Test-Path -LiteralPath $EventsFile)) { return $result }
    foreach ($line in (Get-FileTail $EventsFile 256KB) -split "`n" | Where-Object { $_.Trim() } | Select-Object -Last $Lines) {
        try {
            $entry = $line | ConvertFrom-Json
            $time = (ConvertFrom-Utc $entry.Time).ToLocalTime().ToString('HH:mm:ss')
            $who = if ($entry.Owner) { " $($entry.Owner)" } else { '' }
            $detail = if ($entry.Detail) { ": $($entry.Detail)" } else { '' }
            $result += "$time $($entry.Kind)$who$detail"
        } catch { }
    }
    return $result
}

# Attempts since the last recovery that ended (a release), for telling a crash loop.
function Get-AttemptCount {
    if (-not (Test-Path -LiteralPath $AttemptsFile)) { return 0 }
    $count = 0
    foreach ($line in Get-Content -LiteralPath $AttemptsFile) {
        if ($line -match ' released by ') { $count = 0 } elseif ($line -match ' relaunched by ') { $count++ }
    }
    return $count
}

# Creates the claim file only if there is none (atomic), so only one session gets it.
function New-Claim {
    New-Item -ItemType Directory -Force -Path $RecoveryDir | Out-Null
    try {
        $stream = [IO.File]::Open($ClaimFile, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    } catch [IO.IOException] {
        return $false
    }
    $now = (Get-UtcNow).ToString('o')
    $bytes = [Text.Encoding]::UTF8.GetBytes((@{ Owner = $Owner; ClaimedUtc = $now; TouchedUtc = $now } | ConvertTo-Json))
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Dispose()
    return $true
}

function Show-Status {
    $state = Get-EditorState
    $launch = Read-Json $LaunchFile
    $claim = Read-Json $ClaimFile
    Write-Output $state
    Write-Output ("recover: " + $(if (Test-RecoveryOn) { 'on' } else { 'off' }))
    if ($null -eq $claim) {
        Write-Output 'claim: none'
    } elseif (Test-ClaimStale $claim) {
        Write-Output "claim: stale ($($claim.Owner), last touched $($claim.TouchedUtc)); the next claim takes it"
    } else {
        Write-Output "claim: $($claim.Owner) (since $($claim.ClaimedUtc), touched $($claim.TouchedUtc))"
    }
    Write-Output "attempts since the last recovery: $(Get-AttemptCount)"
    if ($state -eq 'starting' -and (Test-Restarting $launch)) { Write-Output "restart: asked by $($launch.RestartBy) at $($launch.RestartUtc)" }
    if ($state -eq 'starting') {
        $launched = Read-Json $LaunchedFile
        if ($launched) {
            foreach ($dialog in Get-Dialogs $launched.ProcessId) { Write-Output "waiting on a dialog: '$($dialog.Current.Name)'" }
        }
    }
    if ($state -eq 'running' -and ((Read-Text $HeartbeatFile).Trim() -as [int]) -eq $launch.ProcessId -and (Read-Text $RefreshStateFile) -notmatch '^refreshing') {
        $last = Get-LastSignOfLife
        $hangSeconds = [double]::Parse((Get-Setting 'EditorHangSeconds' '90'), [Globalization.CultureInfo]::InvariantCulture)
        if ($last -and ((Get-UtcNow) - $last).TotalSeconds -gt $hangSeconds) {
            $samples = New-Object System.Collections.ArrayList
            foreach ($i in 1..2) {
                $cpu = Get-ProcessorSeconds $launch.ProcessId
                if ($null -ne $cpu) { [void]$samples.Add(@((Get-UtcNow), $cpu)) }
                if ($i -eq 1) { Start-Sleep -Seconds 2 }
            }
            $cause = Get-StallCause $launch.ProcessId (Get-CoresInUse $samples)
            Write-Output "unresponsive: no tick for $([int]((Get-UtcNow) - $last).TotalSeconds) s, $($cause.Text)$(Get-HolderPhrase)"
        }
    }
    if ($null -ne $launch) {
        Write-Output "editor: $($launch.ExecutablePath) (process $($launch.ProcessId), started $($launch.ProcessStartUtc))"
        Write-Output "log: $($launch.LogPath)"
    }
}

function Invoke-Claim {
    Require-Owner
    $state = Get-EditorState
    if (-not (Test-RecoveryOn)) {
        Write-Output "Refused: 'Recover from crashes' is off (Preferences > AI > Coordination). Tell the person the Editor is $state, once, and wait for it to come back."
        exit 1
    }
    $claim = Read-Json $ClaimFile
    if ($null -ne $claim -and $claim.Owner -eq $Owner) { Invoke-Touch; return }
    if ($state -ne 'crashed') {
        Write-Output "Refused: the Editor is $state, not crashed; nothing to recover."
        exit 1
    }
    if ($null -ne $claim -and (Test-ClaimStale $claim)) {
        # Moved aside, not deleted: only one of several sessions taking over a stale claim gets to move it.
        try { Move-Item -LiteralPath $ClaimFile -Destination "$ClaimFile.stale-$([Guid]::NewGuid().ToString('N'))" } catch { }
    }
    if (New-Claim) {
        Add-Attempt "claimed by $Owner (editor $state)"
        Write-Output "claimed: '$Owner' is recovering the Editor. Next: collect, diagnose, fix, relaunch, release."
        return
    }
    $claim = Read-Json $ClaimFile
    Write-Output "taken: '$($claim.Owner)' is recovering the Editor. Wait in the background until status reads running."
    exit 1
}

function Invoke-Touch {
    Require-Owner
    $claim = Read-Json $ClaimFile
    if ($null -eq $claim -or $claim.Owner -ne $Owner) { Write-Output "Not yours: the claim is $(if ($claim) { "'$($claim.Owner)'s" } else { 'free' })."; exit 1 }
    $claim.TouchedUtc = (Get-UtcNow).ToString('o')
    Write-Json $ClaimFile $claim
    Write-Output "touched: still '$Owner'."
}

function Require-Claim {
    Require-Owner
    $claim = Read-Json $ClaimFile
    if ($null -eq $claim -or $claim.Owner -ne $Owner) {
        Write-Output "Refused: '$Owner' doesn't hold the recovery claim (claim first)."
        exit 1
    }
}

function Copy-IfThere([string]$From, [string]$To) {
    if (Test-Path -LiteralPath $From) { Copy-Item -LiteralPath $From -Destination $To -Recurse -Force; return $true }
    return $false
}

function Invoke-Collect {
    Require-Claim
    $launch = Read-Json $LaunchFile
    $folder = Join-Path $CrashesDir ((Get-Date).ToString('yyyy-MM-dd_HHmmss'))
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $state = Join-Path $folder 'state'
    New-Item -ItemType Directory -Force -Path $state | Out-Null

    # The log of the Editor that crashed; once the Editor has been started again, the previous one is Editor-prev.log.
    $log = if ($null -ne $launch -and $launch.LogPath) { $launch.LogPath } else { Join-Path $Project 'Logs/Editor.log' }
    $prevLog = Join-Path (Split-Path -Parent $log) ([IO.Path]::GetFileNameWithoutExtension($log) + '-prev.log')
    Copy-IfThere $log (Join-Path $folder 'Editor.log') | Out-Null
    Copy-IfThere $prevLog (Join-Path $folder 'Editor-prev.log') | Out-Null

    # What everyone was doing: the play-mode lock, test runs, edit claims, the compile, the refresh line, notices.
    foreach ($name in 'PlayModeLock.json', 'PlayModeLock.turn', 'CompileStatus.state', 'CompileStatus.json', 'SharedRefresh.state', 'EditClaims', 'PlayModeLock.Notices') {
        Copy-IfThere (Join-Path $Project "Temp/$name") (Join-Path $state $name) | Out-Null
    }

    # Unity's own crash folder (a copy of the log and a crash.dmp), the newest since this Editor started.
    $crashRoots = @()
    if ($env:LOCALAPPDATA) { $crashRoots += Join-Path $env:LOCALAPPDATA 'Temp/Unity/Editor/Crashes' }
    if ($env:TMPDIR) { $crashRoots += Join-Path $env:TMPDIR 'Unity/Editor/Crashes' }
    $since = if ($null -ne $launch -and $launch.ProcessStartUtc) { (ConvertFrom-Utc $launch.ProcessStartUtc).ToLocalTime() } else { (Get-Date).AddHours(-12) }
    $unityCrash = $null
    foreach ($crashRoot in $crashRoots) {
        if (-not (Test-Path -LiteralPath $crashRoot)) { continue }
        $newest = Get-ChildItem -LiteralPath $crashRoot -Directory | Where-Object { $_.LastWriteTime -ge $since } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($newest) { $unityCrash = $newest.FullName }
    }

    # Changed files, newest first: what someone was working on when it went down.
    $changes = @()
    try {
        Push-Location $Project
        $lines = git status --porcelain -uall 2>$null
        Pop-Location
        foreach ($line in $lines) {
            $path = $line.Substring(3).Trim('"')
            if ($path -match ' -> ') { $path = ($path -split ' -> ')[-1] }
            $full = Join-Path $Project $path
            if (Test-Path -LiteralPath $full -PathType Leaf) {
                $changes += [pscustomobject]@{ Time = (Get-Item -LiteralPath $full).LastWriteTime; Status = $line.Substring(0, 2).Trim(); Path = $path }
            }
        }
    } catch { }
    $changes = $changes | Sort-Object Time -Descending | Select-Object -First 40

    $lock = Read-Json (Join-Path $Project 'Temp/PlayModeLock.json')
    $claims = @()
    if (Test-Path -LiteralPath (Join-Path $Project 'Temp/EditClaims')) {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $Project 'Temp/EditClaims') -Filter '*.claim') {
            $claims += "- **$($file.BaseName)** (claim written $($file.LastWriteTime.ToString('HH:mm'))): " + ((Get-Content -LiteralPath $file.FullName | Where-Object { $_ }) -join ', ')
        }
    }
    $tail = @()
    if (Test-Path -LiteralPath (Join-Path $folder 'Editor.log')) { $tail = Get-Content -LiteralPath (Join-Path $folder 'Editor.log') -Tail 120 }

    $md = New-Object System.Collections.Generic.List[string]
    $md.Add("# Editor crash, collected $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) by $Owner")
    $md.Add('')
    $md.Add("- Editor process: $($launch.ProcessId), started $($launch.ProcessStartUtc) (UTC); state now: $(Get-EditorState)")
    $md.Add("- Recovery attempts since the last recovery: $(Get-AttemptCount)")
    $md.Add("- Unity crash folder: $(if ($unityCrash) { $unityCrash } else { 'none found' })")
    $reporters = @(Get-BugReporters)
    if ($reporters.Count -gt 0) {
        [IO.File]::WriteAllLines((Join-Path $folder 'reporter.txt'), @($reporters | ForEach-Object { $_.CommandLine }))
        $md.Add("- Bug Reporter: open for this project (process $(($reporters | ForEach-Object { $_.ProcessId }) -join ', ')); its command line is in reporter.txt. Deal with it with ``reporter -Cause`` once you know the cause.")
    } else {
        $md.Add('- Bug Reporter: none open for this project.')
    }
    $md.Add('- Logs here: Editor.log (the Editor that crashed, or the latest start), Editor-prev.log (the one before); state/ holds the coordination files as they were.')
    $md.Add('')
    $md.Add('## Play mode at the crash')
    if ($null -ne $lock -and $lock.Holder -and $lock.Holder.Owner) {
        $md.Add("- Held by **$($lock.Holder.Owner)**: $($lock.Holder.Purpose)$(if ($lock.Holder.IsTestRun) { ' (test run)' })$(if ($lock.Holder.IsReserved) { ' (called, not yet taken)' })")
    } else {
        $md.Add('- Nobody held the play-mode lock.')
    }
    $md.Add('')
    $md.Add('## Last events before the crash (Logs/AgentCoordination/Events.jsonl)')
    $events = @(Get-EventTail 40)
    if ($events.Count -gt 0) { $events | ForEach-Object { $md.Add("- $_") } } else { $md.Add('- None recorded.') }
    Copy-IfThere $EventsFile (Join-Path $state 'Events.jsonl') | Out-Null
    $md.Add('')
    $md.Add('## Edit claims')
    if ($claims.Count -gt 0) { $claims | ForEach-Object { $md.Add($_) } } else { $md.Add('- None.') }
    $md.Add('')
    $md.Add('## Changed files, newest first')
    if ($changes.Count -gt 0) { $changes | ForEach-Object { $md.Add("- $($_.Time.ToString('HH:mm:ss')) $($_.Status) $($_.Path)") } } else { $md.Add('- None found.') }
    $md.Add('')
    $md.Add('## End of Editor.log')
    $md.Add('```')
    $tail | ForEach-Object { $md.Add($_) }
    $md.Add('```')
    [IO.File]::WriteAllLines((Join-Path $folder 'evidence.md'), $md)

    $diagnosis = Join-Path $folder 'diagnosis.md'
    if (-not (Test-Path -LiteralPath $diagnosis)) {
        [IO.File]::WriteAllLines($diagnosis, @(
            '# Diagnosis', '',
            'Cause: (what crashed, from the stack and the last log lines)', '',
            'Whose work: (a session, a person, or unknown; how you can tell)', '',
            'Verdict: (agent | person | unity | unknown; see the reporter command)', '',
            'Told: (the session you handed this to, and when)', '',
            'Fix: (what you changed, file by file, so it can be undone)', '',
            'Outcome: (stays up / crashed again)'))
    }
    Add-Attempt "collected by $Owner into $folder"
    Write-Output "collected: $folder"
    Write-Output "Read evidence.md there, then write diagnosis.md."
}

function Join-Arguments($Arguments) {
    $quoted = foreach ($arg in $Arguments) {
        if ($arg -match '[\s"]') { '"' + ($arg -replace '"', '\"') + '"' } else { $arg }
    }
    return ($quoted -join ' ')
}

# The prompts Unity can stop on while it starts, by their window's title, and the button that carries on without losing
# anything: Keep Backups puts the scenes in Assets/_Recovery.
$StartPrompts = @{ 'Enter Safe Mode?' = 'Ignore'; 'Scene Backup Detected' = 'Keep Backups' }

# The dialogs a process has open.
function Get-Dialogs([int]$Id) {
    try {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes -ErrorAction Stop
        $A = [System.Windows.Automation.AutomationElement]
        $ofProcess = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $Id)
        # A dialog with an owner window is that window's child here, one without is the desktop's.
        $found = @()
        foreach ($window in $A::RootElement.FindAll('Children', $ofProcess)) {
            if ($window.Current.ClassName -eq '#32770' -or $StartPrompts.ContainsKey($window.Current.Name)) { $found += $window }
            foreach ($child in $window.FindAll('Children', $ofProcess)) {
                if ($child.Current.ClassName -eq '#32770' -or $StartPrompts.ContainsKey($child.Current.Name)) { $found += $child }
            }
        }
        return $found
    } catch { return @() }
}

# Presses a dialog's button by its text; false when it has no such button. A plain Windows button often comes without a way
# to press it through UI Automation (it's listed as a pane), so it's sent a click then.
function Invoke-DialogButton($Dialog, [string]$Text) {
    try {
        foreach ($element in $Dialog.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition)) {
            if ($element.Current.Name.Replace('&', '') -ne $Text) { continue }
            $pattern = $null
            if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
                $pattern.Invoke()
                return $true
            }
            $handle = $element.Current.NativeWindowHandle
            if ($handle -eq 0 -or $element.Current.ClassName -notmatch 'Button') { continue }
            if (-not ('AgentCoordination.Native' -as [type])) {
                Add-Type -Namespace AgentCoordination -Name Native -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);'
            }
            $click = 0x00F5  # BM_CLICK
            return [AgentCoordination.Native]::PostMessage([IntPtr]$handle, $click, [IntPtr]::Zero, [IntPtr]::Zero)
        }
    } catch { }
    return $false
}

# Run hidden by relaunch: answers Unity's start prompts until its scripts have loaded, it's gone, or half an hour passes.
# Any other dialog is left for a person, and recorded once.
function Invoke-AnswerPrompts {
    $until = (Get-Date).AddMinutes(30)
    $noted = @{}
    while ((Get-Date) -lt $until -and (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
        $launch = Read-Json $LaunchFile
        if ($launch -and $launch.ProcessId -eq $ProcessId -and (Get-LiveProcess $launch.ProcessId $launch.ProcessStartUtc)) { return }
        foreach ($dialog in Get-Dialogs $ProcessId) {
            $title = $dialog.Current.Name
            $answer = $StartPrompts[$title]
            if ($answer -and (Invoke-DialogButton $dialog $answer)) {
                Add-Attempt "answered Unity's '$title' with '$answer'"
            } elseif (-not $noted[$title]) {
                $noted[$title] = $true
                Add-Attempt "Unity is waiting on a dialog while it starts: '$title'"
            }
        }
        Start-Sleep -Seconds 2
    }
}

# Unity backs up the open scenes each time play mode starts and asks what to do with the backups when it starts after a
# crash. Moved into the crash folder, they're kept without the question. Returns where they went, or $null.
function Move-SceneBackups {
    $backups = Join-Path $Project 'Temp/__Backupscenes'
    if (-not (Get-ChildItem -LiteralPath $backups -File -Recurse -ErrorAction SilentlyContinue)) { return $null }
    $crash = Get-ChildItem -LiteralPath $CrashesDir -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $crash) {
        $crash = Join-Path $CrashesDir ((Get-Date).ToString('yyyy-MM-dd_HHmmss'))
        New-Item -ItemType Directory -Force -Path $crash | Out-Null
    }
    $target = Join-Path $crash 'scene-backup'
    for ($i = 2; Test-Path -LiteralPath $target; $i++) { $target = Join-Path $crash "scene-backup-$i" }
    try { Move-Item -LiteralPath $backups -Destination $target -ErrorAction Stop } catch { return $null }
    # Which scenes were open, in the backups' order (0.backup is the first).
    Copy-IfThere (Join-Path $Project 'Library/LastSceneManagerSetup.txt') (Join-Path $target 'open-scenes.txt') | Out-Null
    return $target
}

# Starts the recorded Editor again with the arguments it was started with, notes the start in launched.json (status
# reads starting until its scripts load) and answers Unity's start prompts from a hidden helper. Returns the process.
function Start-Editor($Launch) {
    $arguments = @($Launch.Arguments)
    $hasProject = $false
    foreach ($arg in $arguments) { if ($arg -match '^-projectpath$') { $hasProject = $true } }
    if (-not $hasProject) { $arguments = @('-projectPath', $Launch.ProjectPath) + $arguments }
    if (-not ($arguments -contains '-ignoreCompilerErrors')) { $arguments += '-ignoreCompilerErrors' }
    $process = Start-Process -FilePath $Launch.ExecutablePath -ArgumentList (Join-Arguments $arguments) -PassThru
    Write-Json $LaunchedFile @{ ProcessId = $process.Id; ProcessStartUtc = $process.StartTime.ToUniversalTime().ToString('o'); By = $Owner }
    # Not waited for: it ends by itself once the scripts have loaded.
    $shell = (Get-Process -Id $PID).Path
    Start-Process -FilePath $shell -WindowStyle Hidden -WorkingDirectory (Split-Path -Parent $PSCommandPath) -ArgumentList (Join-Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath,
        'answer-prompts', '-ProcessId', "$($process.Id)", '-Project', $Project))
    return $process
}

# Restarts a running Editor on purpose: the Editor checks nothing would be lost, tells every session and quits normally;
# then it's started again the way it was started.
function Invoke-Restart {
    Require-Owner
    $state = Get-EditorState
    if ($state -ne 'running') {
        Write-Output 'refused'
        Write-Output "The Editor is $state, not running: nothing to restart. If it's down, follow 'When the Editor stops answering'."
        exit 1
    }
    $launch = Read-Json $LaunchFile
    if (-not $launch.ExecutablePath -or -not (Test-Path -LiteralPath $launch.ExecutablePath)) {
        Write-Output 'refused'
        Write-Output "No Editor to start again in $LaunchFile."
        exit 1
    }
    $editor = Get-LiveProcess $launch.ProcessId $launch.ProcessStartUtc
    $name = $Owner
    foreach ($c in [IO.Path]::GetInvalidFileNameChars()) { $name = $name.Replace([string]$c, '-') }
    $folder = Join-Path $Project 'Temp/PlayModeLock.Requests'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $request = Join-Path $folder "$name.restart"
    $answerFile = "$request-answer"
    Remove-Item -LiteralPath $answerFile -ErrorAction SilentlyContinue
    [IO.File]::WriteAllText($request, $Owner)
    $answer = $null
    for ($i = 0; $i -lt 60 -and -not $answer -and -not $editor.HasExited; $i++) {
        Start-Sleep -Milliseconds 500
        if (Test-Path -LiteralPath $answerFile) { $answer = (Read-Text $answerFile).Trim() }
    }
    if (-not $answer -and -not $editor.HasExited) {
        Remove-Item -LiteralPath $request -ErrorAction SilentlyContinue
        Write-Output 'refused'
        Write-Output 'The Editor didn''t take the request within 30 s (busy, or a dialog is up; run status). Nothing was done.'
        exit 1
    }
    Remove-Item -LiteralPath $answerFile -ErrorAction SilentlyContinue
    if ($answer -like 'refused*') {
        Write-Output 'refused'
        Write-Output ("The Editor can't restart now: " + ($answer -replace '^refused:\s*', '') + '. Try again once that''s settled.')
        exit 1
    }
    Write-Output "The Editor (process $($editor.Id)) is quitting; every session has been told."
    if (-not $editor.WaitForExit(180000)) {
        Write-Output 'stuck'
        Write-Output 'The Editor hasn''t quit after 3 minutes: a dialog may be waiting for a person. Tell the user; don''t kill it.'
        exit 1
    }
    Start-Sleep -Seconds 2
    $process = Start-Editor $launch
    Add-Event 'editor.restarted' $Owner "process $($process.Id)"
    Write-Output "restarted: process $($process.Id). Status reads starting until the scripts load, then running."
    Write-Output 'Queued runs, test runs and refreshes were dropped: queue yours again once status reads running.'
    exit 0
}

function Invoke-Relaunch {
    Require-Claim
    $state = Get-EditorState
    if ($state -eq 'running' -or $state -eq 'starting') {
        Write-Output "Refused: the Editor is $state already."
        exit 1
    }
    $launch = Read-Json $LaunchFile
    if ($null -eq $launch -or -not $launch.ExecutablePath -or -not (Test-Path -LiteralPath $launch.ExecutablePath)) {
        Write-Output "Refused: no Editor to start in $LaunchFile; ask the person to open the project."
        exit 1
    }
    # A crashed Editor still writing its crash dump holds the project open: wait for it to exit (never kill it).
    $dying = Get-LiveProcess $launch.ProcessId $launch.ProcessStartUtc
    if ($dying) {
        Write-Output "The crashed Editor (process $($dying.Id)) is still exiting; waiting up to 5 minutes for it..."
        if (-not $dying.WaitForExit(300000)) {
            Write-Output "Refused: the crashed Editor is still running after 5 minutes (a crash dialog may be up). Tell the person; don't kill it."
            exit 1
        }
    }
    $backups = Move-SceneBackups
    $process = Start-Editor $launch
    Add-Attempt "relaunched by $Owner (process $($process.Id))"
    Write-Output "relaunched: process $($process.Id). Status reads starting until the scripts load, then running; crashed if it goes down again."
    if ($backups) {
        Write-Output "Unity's backups of the open scenes are in $backups (open-scenes.txt has the scenes, 0.backup being the first). Unity makes them each time play mode starts, so they matter only if a scene had unsaved changes at the crash."
        Write-Output 'If one may have, tell the user, and on their yes copy its .backup file to Assets/_Recovery/<scene>.unity for them to open. Never put it over the scene itself.'
    }
    Write-Output "If scripts don't compile, the Editor opens anyway: check Temp/CompileStatus.state once it's running."
}

# The Bug Reporters Unity opened for this project's crashes (it passes the project as --unity_project).
function Get-BugReporters {
    $wanted = $Project.TrimEnd('\', '/').Replace('/', '\')
    try { $all = @(Get-CimInstance Win32_Process -Filter "Name = 'UnityBugReporter.exe'" -ErrorAction Stop) } catch { return @() }
    return @($all | Where-Object {
        if (-not $_.CommandLine) { return $false }
        $parts = @(Split-CommandLine $_.CommandLine)
        $at = [Array]::IndexOf($parts, '--unity_project')
        return $at -ge 0 -and $at + 1 -lt $parts.Count -and
            [string]::Equals($parts[$at + 1].TrimEnd('\', '/').Replace('/', '\'), $wanted, [StringComparison]::OrdinalIgnoreCase)
    })
}

# A command line split the way Windows programs split it.
function Split-CommandLine([string]$Line) {
    if (-not ('AgentCoordination.CommandLine' -as [type])) {
        Add-Type -Namespace AgentCoordination -Name CommandLine -MemberDefinition @'
[DllImport("shell32.dll", SetLastError = true)]
static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string line, out int count);
[DllImport("kernel32.dll")]
static extern IntPtr LocalFree(IntPtr memory);
public static string[] Split(string line)
{
    int count;
    IntPtr argv = CommandLineToArgvW(line, out count);
    var args = new string[count];
    for (int i = 0; i < count; i++)
        args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
    LocalFree(argv);
    return args;
}
'@
    }
    return [AgentCoordination.CommandLine]::Split($Line)
}

# report.md: Title, Type and Frequency lines at the top, then the details. Without a Title line, the first line is the title.
function Read-Report([string]$Path) {
    $lines = @(Get-Content -LiteralPath $Path)
    $fields = @{ Title = ''; Type = 'crash'; Frequency = 'first' }
    $at = 0
    while ($at -lt $lines.Count -and $lines[$at] -match '^\s*(Title|Type|Frequency)\s*:\s*(.*)$') {
        $fields[$Matches[1]] = $Matches[2].Trim()
        $at++
    }
    $details = (($lines | Select-Object -Skip $at) -join "`n").Trim()
    if (-not $fields.Title) { $fields.Title = (($details -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1).Trim('# ') }
    if ($details.Length -gt 8000) { $details = $details.Substring(0, 8000) + "`n(cut short; the rest is in the attached files)" }
    $fields.Details = $details
    return $fields
}

# Fills the reporter's title and its two drop-downs through UI Automation (no mouse or keyboard), once its window is up.
# They have no command-line options. Returns a sentence saying what was filled.
function Set-ReporterFields([int]$ProcessId, $Fields) {
    $types = @{ crash = 'Crash'; editor = 'A problem with the Editor'; player = 'A problem with the Player'; performance = 'Performance'; services = 'Services' }
    $frequencies = @{ first = 'This is the first time'; 'first time' = 'This is the first time'; sometimes = 'Sometimes but not always'; always = 'Always' }
    $type = $types[$Fields.Type.ToLowerInvariant()]
    $frequency = $frequencies[$Fields.Frequency.ToLowerInvariant()]
    try {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes -ErrorAction Stop
        $A = [System.Windows.Automation.AutomationElement]
        $byProcess = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcessId)
        $window = $null
        for ($i = 0; $i -lt 120 -and -not $window; $i++) {
            Start-Sleep -Milliseconds 500
            $candidate = $A::RootElement.FindFirst('Children', $byProcess)
            if ($candidate -and $candidate.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, 'BugFrequencyComboBox')))) { $window = $candidate }
        }
        if (-not $window) { return 'Its window didn''t come up within a minute, so the title and drop-downs are empty: the user fills them in.' }
        $find = { param($id) $window.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id))) }
        $missed = @()
        if ($Fields.Title) { (& $find 'TitleTextBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Fields.Title) } else { $missed += 'title' }
        foreach ($pick in @(@('BugTypeComboBox', $type, 'problem type'), @('BugFrequencyComboBox', $frequency, 'how often'))) {
            if (-not $pick[1]) { $missed += $pick[2]; continue }
            # The options only exist while the drop-down is open (in its own pop-up).
            $combo = & $find $pick[0]
            $expand = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $expand.Expand()
            Start-Sleep -Milliseconds 500
            $option = $A::RootElement.FindFirst('Descendants', (New-Object System.Windows.Automation.AndCondition($byProcess, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $pick[1])))))
            if ($option) { $option.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } else { $missed += $pick[2] }
            Start-Sleep -Milliseconds 200
            try { $expand.Collapse() } catch { }
        }
        if ($missed.Count -eq 0) { return "Filled in its title ('$($Fields.Title)'), '$type' and '$frequency'." }
        return "Filled in what it could; the user picks the rest: $($missed -join ', ')."
    } catch {
        return "Couldn't fill in the title and drop-downs ($($_.Exception.Message)): the user fills them in."
    }
}

# The reporter's attachments, as "name (size)", from its window.
function Get-ReporterAttachments([int]$ProcessId) {
    try {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes -ErrorAction Stop
        $A = [System.Windows.Automation.AutomationElement]
        $window = $A::RootElement.FindFirst('Children', (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcessId)))
        $grid = $window.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, 'AttachmentsTable')))
        $isText = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $isRow = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)
        # One row per file: its path, then its size, which the reporter works out a moment later for a folder (the project).
        for ($attempt = 0; $attempt -lt 30; $attempt++) {
            $rows = foreach ($row in $grid.FindAll('Children', $isRow)) { , @($row.FindAll('Descendants', $isText) | ForEach-Object { $_.Current.Name }) }
            if (-not ($rows | Where-Object { $_.Count -lt 2 })) { break }
            Start-Sleep -Seconds 1
        }
        $items = foreach ($cells in $rows) {
            if ($cells.Count -eq 0) { continue }
            $name = if ($cells[0].TrimEnd('\') -ieq $Project.TrimEnd('\')) { 'the whole project' } else { Split-Path -Leaf $cells[0] }
            $size = if ($cells.Count -gt 1) { $cells[1] } else { 'size not worked out yet' }
            "$name ($size)"
        }
        return ($items -join ', ')
    } catch {
        return '(its attachments couldn''t be read)'
    }
}

# Presses Submit on the report reopened with report.md, after the user said yes to sending it.
function Invoke-ReporterSend {
    Require-Owner
    $ours = @(Get-BugReporters | Where-Object { [Array]::IndexOf(@(Split-CommandLine $_.CommandLine), '--description') -ge 0 })
    if ($ours.Count -eq 0) {
        Write-Output 'Refused: no Bug Reporter reopened with report.md is open for this project (closed, or already sent).'
        exit 1
    }
    $reporterId = [int]$ours[0].ProcessId
    try {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes -ErrorAction Stop
        $A = [System.Windows.Automation.AutomationElement]
        $window = $A::RootElement.FindFirst('Children', (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $reporterId)))
        $submit = $window.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, 'SubmitButton')))
        if (-not $submit) { Write-Output 'Refused: the reporter''s Submit button wasn''t found; tell the user to send it themselves.'; exit 1 }
        if (-not $submit.Current.IsEnabled) {
            Write-Output 'Refused: Submit is turned off, so the report is missing something it needs (a title, a choice, an email).'
            Write-Output 'Tell the user to finish it and send it themselves.'
            exit 1
        }
        $submit.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    } catch {
        Write-Output "Refused: Submit couldn't be pressed ($($_.Exception.Message)); tell the user to send it themselves."
        exit 1
    }
    Add-Attempt "${Owner}: pressed Submit on the Bug Reporter ($reporterId) after the user said yes"
    # It uploads, then shows its result or closes; the project can make the upload long.
    $process = Get-Process -Id $reporterId -ErrorAction SilentlyContinue
    if ($process -and -not $process.WaitForExit(180000)) {
        Write-Output 'submitted'
        Write-Output 'Pressed Submit. The reporter is still open after 3 minutes: it may still be uploading, or be showing its result or an error. Tell the user to look at it.'
        exit 0
    }
    Write-Output 'submitted'
    Write-Output 'Pressed Submit, and the reporter closed, which it does once a report is sent. Tell the user it went to Unity (Unity emails a confirmation).'
}

function Invoke-Reporter {
    if ($Send) { Invoke-ReporterSend; return }
    Require-Claim
    if (@('agent', 'person', 'unity', 'unknown') -notcontains $Cause) {
        Write-Output 'Give -Cause agent (an agent''s own mistake), unity (the engine crashed on valid use), person or unknown.'
        exit 2
    }
    $crash = if ($Folder) { $Folder } else {
        Get-ChildItem -LiteralPath $CrashesDir -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    $reporters = @(Get-BugReporters)
    if ($reporters.Count -eq 0) {
        Write-Output 'none'
        Write-Output 'No Bug Reporter is open for this project (it was closed, or Unity didn''t open one).'
        exit 0
    }
    $ids = ($reporters | ForEach-Object { $_.ProcessId }) -join ', '
    switch ($Cause) {
        'agent' {
            foreach ($r in $reporters) { Stop-Process -Id $r.ProcessId -Force -ErrorAction SilentlyContinue }
            Add-Attempt "${Owner}: closed the Bug Reporter ($ids): an agent's own mistake"
            Write-Output 'closed'
            Write-Output "Closed the Bug Reporter (process $ids): the crash was an agent's own mistake, so there's nothing to report to Unity."
        }
        'unity' {
            $report = if ($crash) { Join-Path $crash 'report.md' } else { $null }
            if (-not $report -or -not (Test-Path -LiteralPath $report)) {
                Write-Output 'Refused: write report.md in the crash folder first. It starts with three lines, then a blank line and the details:'
                Write-Output '  Title: <what crashed, where>'
                Write-Output '  Type: crash | editor | player | performance | services'
                Write-Output '  Frequency: first | sometimes | always'
                Write-Output '  The details: what happened; steps to reproduce (what was running: the play run, the command, the scripts'
                Write-Output '  changed); expected and actual; the top of the stack; the Unity version. Nothing private: a person reads it first.'
                exit 1
            }
            $fields = Read-Report $report
            $description = $fields.Details
            if ($description.Length -gt 8000) { $description = $description.Substring(0, 8000) + "`n(cut short; the rest is in the attached files)" }
            $reporter = $reporters[0]
            $parts = @(Split-CommandLine $reporter.CommandLine)
            $exe = $parts[0]
            # Unity's own arguments stay (the crash report id keeps it linked to the dump), with a description and our files added.
            $arguments = New-Object System.Collections.Generic.List[string]
            for ($i = 1; $i -lt $parts.Count; $i++) {
                if ($parts[$i] -eq '--description') { $i++; continue }
                $arguments.Add($parts[$i])
            }
            foreach ($file in 'evidence.md', 'diagnosis.md') {
                $path = Join-Path $crash $file
                if (Test-Path -LiteralPath $path) { $arguments.Add('--attach'); $arguments.Add($path) }
            }
            $arguments.Add('--description'); $arguments.Add($description)
            foreach ($r in $reporters) { Stop-Process -Id $r.ProcessId -Force -ErrorAction SilentlyContinue }
            $process = Start-Process -FilePath $exe -ArgumentList (Join-Arguments $arguments) -PassThru
            $filled = Set-ReporterFields $process.Id $fields
            $attached = Get-ReporterAttachments $process.Id
            Add-Attempt "${Owner}: reopened the Bug Reporter (was $ids, now $($process.Id)) with report.md: a Unity bug"
            Write-Output 'reopened'
            Write-Output "Reopened the Bug Reporter (process $($process.Id)) with report.md's details and the crash folder's files attached. $filled"
            Write-Output "Attached: $attached"
            Write-Output "Now ask the user one question: Unity's Bug Reporter is filled in for this crash ('$($fields.Title)', attaching $attached). Send it to Unity now, or leave it open for them to review and send?"
            Write-Output "Only if they say yes in their own words: $(Split-Path -Leaf $PSCommandPath) reporter -Owner `"$Owner`" -Send. Otherwise, or if you can't ask questions or nobody answers, tell the user it's waiting for them in the Bug Reporter. Never send it on your own."
        }
        default {
            Add-Attempt "${Owner}: left the Bug Reporter ($ids) open: cause $Cause"
            Write-Output 'left'
            Write-Output "Left the Bug Reporter (process $ids) open: the cause is $Cause, so the person decides."
        }
    }
}

function Invoke-Release {
    Require-Claim
    Add-Attempt "released by ${Owner}: $Outcome"
    Remove-Item -LiteralPath $ClaimFile -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $LaunchedFile -Force -ErrorAction SilentlyContinue
    Write-Output "released: $Outcome"
}

# When the Editor last showed it was alive or busy: its heartbeat, or the newest sign of a compile or import, which stop
# the heartbeat while they run.
function Get-LastSignOfLife {
    $times = @()
    foreach ($path in @($HeartbeatFile, $RefreshStateFile, $CompileStateFile)) {
        # Read without a check first: the Editor replaces these files by moving a new one over them, so one can be gone
        # for a moment between a check and the read.
        $item = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
        if ($item) { $times += $item.LastWriteTimeUtc }
    }
    if (Test-Path -LiteralPath $ScriptAssembliesDir) {
        $newest = Get-ChildItem -LiteralPath $ScriptAssembliesDir -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($newest) { $times += $newest.LastWriteTimeUtc }
    }
    if ($times.Count -eq 0) { return $null }
    return ($times | Sort-Object -Descending | Select-Object -First 1)
}

# The Editor working this hard or harder, in CPU cores, is busy rather than stuck: a frame or an editor call that takes
# long keeps at least one core at work (its main thread, or the job workers it waits on), while an Editor held by a
# dialog or a deadlock sits near zero.
$BusyCores = 0.3

# The CPU time the process has used, in seconds, or $null once it's gone.
function Get-ProcessorSeconds([int]$Id) {
    $process = Get-Process -Id $Id -ErrorAction SilentlyContinue
    if ($process) { try { return $process.TotalProcessorTime.TotalSeconds } catch { } }
    return $null
}

# CPU cores in use between the oldest and newest of $Samples (@(time, CPU seconds) pairs, oldest first), or $null.
function Get-CoresInUse($Samples) {
    if ($Samples.Count -lt 2) { return $null }
    $first = $Samples[0]; $latest = $Samples[$Samples.Count - 1]
    $seconds = ($latest[0] - $first[0]).TotalSeconds
    if ($seconds -le 0.5) { return $null }
    return ($latest[1] - $first[1]) / $seconds
}

# Why the Editor stopped ticking: Kind 'dialog' (one it has open: Windows only), 'busy' (working, at $BusyCores cores or
# more) or 'stuck' (neither), with a phrase that says so.
function Get-StallCause([int]$Id, $Cores) {
    $dialog = Get-Dialogs $Id | Select-Object -First 1
    if ($dialog) { return @{ Kind = 'dialog'; Text = "waiting on a dialog, '$($dialog.Current.Name)'" } }
    if ($null -ne $Cores -and $Cores -ge $BusyCores) {
        return @{ Kind = 'busy'; Text = ('busy, using {0:0.0} CPU cores' -f $Cores) }
    }
    if ($null -eq $Cores) { return @{ Kind = 'stuck'; Text = 'not ticking' } }
    return @{ Kind = 'stuck'; Text = ('not using the CPU ({0:0.00} cores)' -f $Cores) }
}

# ", in <holder>'s play session (<purpose>)" when someone holds the play-mode lock, else nothing.
function Get-HolderPhrase {
    $lock = Read-Json $LockFile
    if ($null -eq $lock -or -not $lock.Holder -or -not $lock.Holder.Owner -or $lock.Holder.IsReserved) { return '' }
    $what = if ($lock.Holder.IsTestRun) { 'test run' } else { 'play session' }
    return ", in $($lock.Holder.Owner)'s $what ($($lock.Holder.Purpose))"
}

# True for an entry of $Owner, and of $Purpose when that's given (spaces and line breaks don't matter, as in the Editor).
function Test-OwnEntry($Item) {
    if (-not $Item -or $Item.Owner -ne $Owner) { return $false }
    return -not $Purpose.Trim() -or (($Item.Purpose -split '\s+' | Where-Object { $_ }) -join ' ') -eq (($Purpose -split '\s+' | Where-Object { $_ }) -join ' ')
}

# 'held', 'called', 'queued', 'refresh' (a refresh in line) or $null: where $Owner is in the play-mode lock's line. The
# furthest along of its entries, or the one with -Purpose.
function Get-LockPlace {
    $state = Read-Json $LockFile
    if ($null -eq $state) { return $null }
    if (Test-OwnEntry $state.Holder) { return $(if ($state.Holder.IsReserved) { 'called' } else { 'held' }) }
    $own = @(@($state.Queue) | Where-Object { Test-OwnEntry $_ })
    if ($own.Count -eq 0) { return $null }
    # TurnKind.Refresh is 3.
    return $(if (@($own | Where-Object { $_.Kind -ne 3 }).Count -gt 0) { 'queued' } else { 'refresh' })
}

function Exit-Wait([string]$Event, [string]$Advice, [int]$Code) {
    Write-Output $Event
    Write-Output $Advice
    exit $Code
}

function Invoke-Wait {
    Require-Owner
    $launch = Read-Json $LaunchFile
    $state = Get-EditorState
    if ($state -ne 'running') {
        Exit-Wait $state "The Editor is $state already: follow 'When the Editor stops answering' in the agent rules." 4
    }
    $editorId = $launch.ProcessId
    $editorStart = $launch.ProcessStartUtc
    $hangSeconds = [double]::Parse((Get-Setting 'EditorHangSeconds' '90'), [Globalization.CultureInfo]::InvariantCulture)
    $busySeconds = [double]::Parse((Get-Setting 'EditorBusySeconds' '600'), [Globalization.CultureInfo]::InvariantCulture)
    # The Editor's CPU time over the last 20 s or so, to tell a busy Editor from a stuck one; and the last cause found.
    $cpuSamples = New-Object System.Collections.ArrayList
    $cause = $null
    $causeTime = $null
    $noticeFile = Join-Path $NoticeDir "$Owner.txt"
    $noticeItem = Get-Item -LiteralPath $noticeFile -ErrorAction SilentlyContinue
    $noticeTime = if ($noticeItem) { $noticeItem.LastWriteTimeUtc } else { $null }
    $logOffset = if ($launch.LogPath -and (Test-Path -LiteralPath $launch.LogPath)) { (Get-Item -LiteralPath $launch.LogPath).Length } else { 0 }
    $began = Get-UtcNow
    $unreadAtStart = (Get-Unread).Messages.Count
    $hasBeenInLine = $false
    # The entry waited for is a refresh: over once the refresh is, not when it leaves the line to start.
    $isRefresh = $false
    # Out of line on two checks running, so one unreadable read of the lock's file isn't taken for the end of the run.
    $missedChecks = 0

    while ($true) {
        $now = Get-UtcNow
        $cpuSeconds = Get-ProcessorSeconds $editorId
        if ($null -ne $cpuSeconds) {
            [void]$cpuSamples.Add(@($now, $cpuSeconds))
            while ($cpuSamples.Count -gt 2 -and ($now - $cpuSamples[0][0]).TotalSeconds -gt 20) { $cpuSamples.RemoveAt(0) }
        }
        # The Editor went away: closed, crashed, or already started again.
        if (-not (Get-LiveProcess $editorId $editorStart)) {
            $current = Read-Json $LaunchFile
            if ($current -and $current.ProcessId -eq $editorId -and (Test-Restarting $current)) {
                Exit-Wait 'restarted' "$($current.RestartBy) is restarting the Editor; your run ended. Wait until status reads running, then queue it again." 4
            }
            if ($current -and $current.ProcessId -eq $editorId -and $current.QuitCleanly) {
                Exit-Wait 'quit' 'A person closed the Editor. Tell the user once and wait for it to come back; your run ended.' 4
            }
            if ($current -and $current.ProcessId -ne $editorId) {
                Exit-Wait 'restarted' "The Editor was started again (process $($current.ProcessId)); your run ended. Check status and the crash reports, then run again." 4
            }
            Exit-Wait 'crashed' "The Editor crashed during your wait. Run status and follow 'When the Editor stops answering' (claim if recover is on); you were likely the last to use it." 4
        }
        if (Test-CrashLogged @{ LogPath = $launch.LogPath }) {
            Exit-Wait 'crashed' "The Editor logged a crash and is exiting. Run status and follow 'When the Editor stops answering' (claim if recover is on); you were likely the last to use it." 4
        }
        # A person stopped or took over the run.
        $noticeItem = Get-Item -LiteralPath $noticeFile -ErrorAction SilentlyContinue
        if ($noticeItem) {
            $time = $noticeItem.LastWriteTimeUtc
            if ($null -eq $noticeTime -or $time -gt $noticeTime) {
                $lines = @((Read-Text $noticeFile) -split "`r?`n" | Where-Object { $_ -ne '' })
                $kind = if ($lines.Count -gt 0) { $lines[0].Trim() } else { 'stopped' }
                $message = if ($lines.Count -gt 1) { ($lines[1..($lines.Count - 1)] -join ' ').Trim() } else { '' }
                Exit-Wait $kind $message 3
            }
        }
        # A message from another session (or the person): read it, then wait again if your run is still going.
        $unreadNow = (Get-Unread).Messages
        if ($unreadNow.Count -gt $unreadAtStart) {
            $newest = $unreadNow[$unreadNow.Count - 1]
            Exit-Wait 'message' "New message from $($newest.From): read it with inbox -Owner `"$Owner`", answer if it asks, then start this wait again if your run is still going." 5
        }
        $place = Get-LockPlace
        if ($Turn) {
            if ($place -eq 'called') { Exit-Wait 'turn' 'Your turn: call TryAcquire again now, with the same purpose, within the turn grace time.' 0 }
            if ($place -eq 'held') { Exit-Wait 'turn' 'You hold the lock already.' 0 }
        } else {
            if ($Marker -and $launch.LogPath -and (Test-Path -LiteralPath $launch.LogPath)) {
                $length = (Get-Item -LiteralPath $launch.LogPath).Length
                if ($length -gt $logOffset) {
                    if ((Get-FileTail $launch.LogPath ([int][Math]::Min($length - $logOffset + 4096, 64MB))).Contains($Marker)) {
                        Exit-Wait 'done' "'$Marker' is in the Editor log: your run reported." 0
                    }
                    $logOffset = $length
                }
            }
            $refreshState = Read-Text $RefreshStateFile
            if ($place) { $hasBeenInLine = $true; $isRefresh = $place -eq 'refresh'; $missedChecks = 0 }
            elseif (-not $hasBeenInLine -and $refreshState -match '^refreshing') { $hasBeenInLine = $true; $isRefresh = $true }
            elseif ($hasBeenInLine -and $isRefresh) {
                if ($refreshState -match '^done' -and ++$missedChecks -ge 2) {
                    Exit-Wait 'done' "The refresh is over. Scripts: $((Read-Text $CompileStateFile).Trim()) (Temp/CompileStatus.json has the errors, if any)." 0
                }
            }
            elseif ($hasBeenInLine -and ++$missedChecks -ge 2) { Exit-Wait 'done' 'You let go of the lock: your run finished (its finished callback has run). Read its results.' 0 }
        }
        if (-not $place -and -not $hasBeenInLine -and ($now - $began).TotalSeconds -gt 30) {
            Exit-Wait 'not-in-line' "'$Owner' neither holds the play-mode lock nor waits in line$(if ($Purpose) { " for '$Purpose'" }): check the owner name and purpose, or that TryRun queued." 2
        }
        # The Editor stopped ticking outside a compile or import. Busy (a long frame, a long editor call) it's waited on
        # up to the busy limit; held by a dialog, or still without using the CPU, it's reported.
        if (((Read-Text $HeartbeatFile).Trim() -as [int]) -eq $editorId) {
            $refreshing = (Read-Text $RefreshStateFile) -match '^refreshing'
            $last = Get-LastSignOfLife
            # Judged once the CPU has been watched for a few seconds: a wait started during a stall reads it first.
            $cores = Get-CoresInUse $cpuSamples
            $isCpuKnown = $null -ne $cores -and ($cpuSamples[$cpuSamples.Count - 1][0] - $cpuSamples[0][0]).TotalSeconds -ge 4
            if (-not $refreshing -and $last -and ($now - $last).TotalSeconds -gt $hangSeconds -and $isCpuKnown) {
                $stalled = [int]($now - $last).TotalSeconds
                if (-not $cause -or ($now - $causeTime).TotalSeconds -ge 10) { $cause = Get-StallCause $editorId $cores; $causeTime = $now }
                $holder = Get-HolderPhrase
                if ($cause.Kind -eq 'dialog') {
                    Exit-Wait 'hung' "The Editor hasn't ticked for $stalled s: it's $($cause.Text)$holder, which a person has to answer. Tell the user; don't kill or restart it." 4
                }
                if ($cause.Kind -eq 'busy' -and $stalled -gt $busySeconds) {
                    Exit-Wait 'hung' "The Editor has been $($cause.Text) for $stalled s without ticking${holder}: a frame or call that long may never end. Run status; don't kill or restart it. Tell the user, and the session whose run it is." 4
                }
                if ($cause.Kind -ne 'busy') {
                    Exit-Wait 'hung' "The Editor hasn't ticked for $stalled s outside a compile or import and is $($cause.Text)${holder}: hung, or a dialog is waiting for a person. Run status; don't kill or restart it. If it stays like this, tell the user." 4
                }
            } elseif (-not ($last -and ($now - $last).TotalSeconds -gt $hangSeconds)) { $cause = $null }
        }
        if ($TimeoutMinutes -gt 0 -and ($now - $began).TotalMinutes -gt $TimeoutMinutes) {
            Exit-Wait 'timeout' "Nothing ended the wait in $TimeoutMinutes minutes; check the lock and the log, and wait again if your run is still going." 1
        }
        Start-Sleep -Seconds 2
    }
}

# Asks the Editor, through a file it watches, to end the owner's play session, lock or place in line (PlayModeLock.Orphans.cs).
function Invoke-Stop {
    if (-not $Owner) { Write-Output 'Give -Owner <session>.'; exit 2 }
    $name = $Owner
    foreach ($c in [IO.Path]::GetInvalidFileNameChars()) { $name = $name.Replace([string]$c, '-') }
    $folder = Join-Path $Project 'Temp/PlayModeLock.Requests'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $path = Join-Path $folder "$name.stop"
    [IO.File]::WriteAllText($path, '')
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        if (-not (Test-Path -LiteralPath $path)) {
            Write-Output 'done'
            Write-Output "The Editor took the request: '$Owner' is out of play mode, the lock and the line (whichever it held)."
            exit 0
        }
    }
    Write-Output 'pending'
    Write-Output 'The Editor hasn''t taken the request yet (it may be busy or down; run status). It''s handled as soon as the Editor ticks.'
    exit 1
}

# An owner name made safe for a file name, the way AgentMessages.cs does it.
function Get-InboxName([string]$Name) {
    if ($Name -eq '*') { return 'everyone' }
    foreach ($c in [IO.Path]::GetInvalidFileNameChars()) { $Name = $Name.Replace([string]$c, '-') }
    if ($Name -ieq 'everyone') { $Name += '-' }
    return $Name
}

# The messages in one inbox file, oldest first; an unreadable line still counts, so read positions stay in step.
function Read-Inbox([string]$Name) {
    $path = Join-Path $MessagesDir "$(Get-InboxName $Name).jsonl"
    $messages = @()
    if (-not (Test-Path -LiteralPath $path)) { return ,$messages }
    $text = ''
    try {
        $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        try { $reader = New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8); $text = $reader.ReadToEnd() } finally { $stream.Dispose() }
    } catch { return ,$messages }
    foreach ($line in $text -split "`n") {
        if (-not $line.Trim()) { continue }
        try { $messages += ($line | ConvertFrom-Json) } catch { $messages += [pscustomobject]@{ Time = ''; From = '?'; To = ''; Text = '(unreadable message)' } }
    }
    return ,$messages
}

function Get-ReadPosition {
    $position = @{ inbox = 0; everyone = 0 }
    $path = Join-Path $MessagesDir "$(Get-InboxName $Owner).read"
    foreach ($line in (Read-Text $path) -split "`r?`n") {
        if ($line -match '^(inbox|everyone)=(\d+)$') { $position[$Matches[1]] = [int]$Matches[2] }
    }
    return $position
}

# Messages for $Owner not read yet, oldest first: its own inbox and everyone's (its own broadcasts left out).
function Get-Unread {
    $own = Read-Inbox $Owner
    $everyone = Read-Inbox '*'
    $position = Get-ReadPosition
    $unread = @()
    for ($i = [Math]::Min($position.inbox, $own.Count); $i -lt $own.Count; $i++) { $unread += $own[$i] }
    for ($i = [Math]::Min($position.everyone, $everyone.Count); $i -lt $everyone.Count; $i++) {
        if ($everyone[$i].From -ne $Owner) { $unread += $everyone[$i] }
    }
    return [pscustomobject]@{ Messages = @($unread | Sort-Object Time); OwnCount = $own.Count; EveryoneCount = $everyone.Count }
}

function Format-Message($Message) {
    $time = try { (ConvertFrom-Utc $Message.Time).ToLocalTime().ToString('HH:mm') } catch { '--:--' }
    $to = if ($Message.To -eq '*') { ' (to everyone)' } else { '' }
    return "[$time] $($Message.From)${to}: $($Message.Text)"
}

function Invoke-Send {
    Require-Owner
    if (-not $To -or -not $Text) { Write-Output "Give -To <session, or '*' for everyone> and -Text <message>."; exit 2 }
    New-Item -ItemType Directory -Force -Path $MessagesDir | Out-Null
    $message = [ordered]@{ Time = (Get-UtcNow).ToString('o'); From = $Owner; To = $To; Text = $Text.Trim() }
    $line = ($message | ConvertTo-Json -Compress) + "`n"
    $path = Join-Path $MessagesDir "$(Get-InboxName $To).jsonl"
    $stream = [IO.File]::Open($path, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes($line); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    $short = if ($Text.Length -gt 80) { $Text.Substring(0, 77) + '...' } else { $Text }
    Add-Event 'message.sent' $Owner "to $(if ($To -eq '*') { 'everyone' } else { $To }): $short"
    Write-Output "sent to $(if ($To -eq '*') { 'everyone' } else { "'$To'" })."
}

function Invoke-Inbox {
    Require-Owner
    if ($All) {
        $everyone = @(Read-Inbox '*' | Where-Object { $_.From -ne $Owner })
        $messages = @(@(Read-Inbox $Owner) + $everyone | Sort-Object Time)
        if ($messages.Count -eq 0) { Write-Output 'No messages.'; exit 1 }
        $messages | ForEach-Object { Write-Output (Format-Message $_) }
        return
    }
    $unread = Get-Unread
    New-Item -ItemType Directory -Force -Path $MessagesDir | Out-Null
    [IO.File]::WriteAllText((Join-Path $MessagesDir "$(Get-InboxName $Owner).read"), "inbox=$($unread.OwnCount)`neveryone=$($unread.EveryoneCount)`n")
    if ($unread.Messages.Count -eq 0) { Write-Output 'No new messages.'; exit 1 }
    $unread.Messages | ForEach-Object { Write-Output (Format-Message $_) }
}

function Invoke-Events {
    $lines = @(Get-EventTail $Count)
    if ($lines.Count -eq 0) { Write-Output 'No events recorded yet.'; return }
    $lines | ForEach-Object { Write-Output $_ }
}

switch ($Command) {
    'status' { Show-Status }
    'claim' { Invoke-Claim }
    'touch' { Invoke-Touch }
    'collect' { Invoke-Collect }
    'relaunch' { Invoke-Relaunch }
    'restart' { Invoke-Restart }
    'release' { Invoke-Release }
    'wait' { Invoke-Wait }
    'stop' { Invoke-Stop }
    'reporter' { Invoke-Reporter }
    'send' { Invoke-Send }
    'inbox' { Invoke-Inbox }
    'events' { Invoke-Events }
    'answer-prompts' { Invoke-AnswerPrompts }
}
