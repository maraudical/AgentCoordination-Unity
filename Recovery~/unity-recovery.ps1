<#
.SYNOPSIS
Crash recovery for the agent sessions sharing one Unity Editor (Agent Coordination). Run it from the project folder.

.DESCRIPTION
The Editor records how it was started in Logs/AgentCoordination/Editor.json each time its scripts load (EditorLaunch.cs),
and marks it when it quits normally. From that, this script tells a crash from a person closing the Editor, lets the
first agent to notice take on the recovery while the others wait, gathers the evidence and starts the Editor again the
way it was started.

  status                                First line: running | starting | crashed | quit | unknown. Then details.
                                        crashed includes an Editor that has logged its crash but is still writing the
                                        crash dump before it exits.
  wait     -Owner <session> [-Turn] [-Marker <text>] [-TimeoutMinutes <n>]
                                        Wait in the background for your play-mode run, test run or turn, and wake up on
                                        whatever ends it. First line: done | turn | stopped | taken-over | lost |
                                        lapsed | requeue | crashed | quit | restarted | hung | not-in-line | timeout;
                                        then what to do. Without -Turn it waits until you've let go of the lock (after
                                        your run's finished callback), or until -Marker appears in the Editor log; with
                                        -Turn, until it's your turn in line. Exit 0 done/turn, 1 timeout, 2 not-in-line
                                        or bad arguments, 3 a notice (stopped, taken-over, lost, lapsed or requeue: see
                                        its second line), 4 the Editor is down, dying or unresponsive.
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
  relaunch -Owner <session>             Start the Editor again (only while it's down and the claim is yours).
  release  -Owner <session> -Outcome <one line>   Finish the recovery.

From bash:
  R='powershell -NoProfile -ExecutionPolicy Bypass -File Packages/com.maraudical.agent-coordination/Recovery~/unity-recovery.ps1'
  $R status
  $R wait -Owner "<session>"          (run in the background right after TryRun / TryRunTests)
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('status', 'claim', 'touch', 'collect', 'relaunch', 'release', 'wait', 'stop')]
    [string]$Command,
    [string]$Owner,
    [string]$Outcome = '',
    [switch]$Turn,
    [string]$Marker = '',
    [double]$TimeoutMinutes = 60,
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
    if ($launch.QuitCleanly) { return 'quit' }
    return 'crashed'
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
    $md.Add('- Logs here: Editor.log (the Editor that crashed, or the latest start), Editor-prev.log (the one before); state/ holds the coordination files as they were.')
    $md.Add('')
    $md.Add('## Play mode at the crash')
    if ($null -ne $lock -and $lock.Holder -and $lock.Holder.Owner) {
        $md.Add("- Held by **$($lock.Holder.Owner)**: $($lock.Holder.Purpose)$(if ($lock.Holder.IsTestRun) { ' (test run)' })$(if ($lock.Holder.IsReserved) { ' (called, not yet taken)' })")
    } else {
        $md.Add('- Nobody held the play-mode lock.')
    }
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
    $arguments = @($launch.Arguments)
    $hasProject = $false
    foreach ($arg in $arguments) { if ($arg -match '^-projectpath$') { $hasProject = $true } }
    if (-not $hasProject) { $arguments = @('-projectPath', $launch.ProjectPath) + $arguments }

    $process = Start-Process -FilePath $launch.ExecutablePath -ArgumentList (Join-Arguments $arguments) -PassThru
    Write-Json $LaunchedFile @{ ProcessId = $process.Id; ProcessStartUtc = $process.StartTime.ToUniversalTime().ToString('o'); By = $Owner }
    Add-Attempt "relaunched by $Owner (process $($process.Id))"
    Write-Output "relaunched: process $($process.Id). Status reads starting until the scripts load, then running; crashed if it goes down again."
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
        if (Test-Path -LiteralPath $path) { $times += (Get-Item -LiteralPath $path).LastWriteTimeUtc }
    }
    if (Test-Path -LiteralPath $ScriptAssembliesDir) {
        $newest = Get-ChildItem -LiteralPath $ScriptAssembliesDir -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($newest) { $times += $newest.LastWriteTimeUtc }
    }
    if ($times.Count -eq 0) { return $null }
    return ($times | Sort-Object -Descending | Select-Object -First 1)
}

# 'held', 'queued' or $null: where $Owner is in the play-mode lock's line.
function Get-LockPlace {
    $state = Read-Json $LockFile
    if ($null -eq $state) { return $null }
    if ($state.Holder -and $state.Holder.Owner -eq $Owner) { return 'held' }
    foreach ($item in @($state.Queue)) { if ($item -and $item.Owner -eq $Owner) { return 'queued' } }
    return $null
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
    $noticeFile = Join-Path $NoticeDir "$Owner.txt"
    $noticeTime = if (Test-Path -LiteralPath $noticeFile) { (Get-Item -LiteralPath $noticeFile).LastWriteTimeUtc } else { $null }
    $logOffset = if ($launch.LogPath -and (Test-Path -LiteralPath $launch.LogPath)) { (Get-Item -LiteralPath $launch.LogPath).Length } else { 0 }
    $began = Get-UtcNow
    $hasBeenInLine = $false
    # Out of line on two checks running, so one unreadable read of the lock's file isn't taken for the end of the run.
    $missedChecks = 0

    while ($true) {
        $now = Get-UtcNow
        # The Editor went away: closed, crashed, or already started again.
        if (-not (Get-LiveProcess $editorId $editorStart)) {
            $current = Read-Json $LaunchFile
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
        if (Test-Path -LiteralPath $noticeFile) {
            $time = (Get-Item -LiteralPath $noticeFile).LastWriteTimeUtc
            if ($null -eq $noticeTime -or $time -gt $noticeTime) {
                $lines = @((Read-Text $noticeFile) -split "`r?`n" | Where-Object { $_ -ne '' })
                $kind = if ($lines.Count -gt 0) { $lines[0].Trim() } else { 'stopped' }
                $message = if ($lines.Count -gt 1) { ($lines[1..($lines.Count - 1)] -join ' ').Trim() } else { '' }
                Exit-Wait $kind $message 3
            }
        }
        $place = Get-LockPlace
        if ($Turn) {
            $turnOwner = (Read-Text $TurnFile).Trim()
            if ($turnOwner -eq $Owner) { Exit-Wait 'turn' 'Your turn: call TryAcquire again now, within the turn grace time.' 0 }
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
            if ($place) { $hasBeenInLine = $true; $missedChecks = 0 }
            elseif ($hasBeenInLine -and ++$missedChecks -ge 2) { Exit-Wait 'done' 'You let go of the lock: your run finished (its finished callback has run). Read its results.' 0 }
        }
        if (-not $place -and -not $hasBeenInLine -and ($now - $began).TotalSeconds -gt 30) {
            Exit-Wait 'not-in-line' "'$Owner' neither holds the play-mode lock nor waits in line: check the owner name, or that TryRun queued." 2
        }
        # The Editor stopped ticking outside a compile or import.
        if (((Read-Text $HeartbeatFile).Trim() -as [int]) -eq $editorId) {
            $refreshing = (Read-Text $RefreshStateFile) -match '^refreshing'
            $last = Get-LastSignOfLife
            if (-not $refreshing -and $last -and ($now - $last).TotalSeconds -gt $hangSeconds) {
                Exit-Wait 'hung' "The Editor hasn't ticked for $([int]($now - $last).TotalSeconds) s outside a compile or import: hung, or a dialog is waiting for a person. Run status; don't kill or restart it. If it stays like this, tell the user." 4
            }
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

switch ($Command) {
    'status' { Show-Status }
    'claim' { Invoke-Claim }
    'touch' { Invoke-Touch }
    'collect' { Invoke-Collect }
    'relaunch' { Invoke-Relaunch }
    'release' { Invoke-Release }
    'wait' { Invoke-Wait }
    'stop' { Invoke-Stop }
}
