<#
.SYNOPSIS
Keeps agents off files another session has claimed (Agent Coordination edit claims), whatever AI each one is.

.DESCRIPTION
Edit claims (Temp/EditClaims/<owner>.claim: files, folders ending in /, or patterns with * ** ?) say what each session
sharing this Unity project is editing. This script turns them from a request into a guard:

  hook                                  Run by an agent's pre-edit hook, with the tool call as JSON on stdin. Refuses
                                        an edit to a file another session's fresh claim covers, and tells the agent
                                        whose claim it is. Claude Code, GitHub Copilot, Devin / Windsurf and Cursor
                                        (all through .claude/settings.json), Gemini CLI (.gemini/settings.json), Codex
                                        (.codex/hooks.json, apply_patch included), Kiro (.kiro/hooks) and Antigravity
                                        (.agents/hooks.json) call it; the package registers it in each tool's own file.
                                        It learns which session is which owner from the session writing (or touching)
                                        its own claim file. Exit 2 refuses (Antigravity: a deny decision on stdout);
                                        anything that goes wrong in the script itself lets the edit through. Once it
                                        knows the session, it records its AI in Logs/AgentCoordination/Agents (the one
                                        -Agent names, which a tool's own hook file passes, or else one told from the
                                        call), so the Play Mode Queue shows it for a session that has only claimed files.
  check    -Owner <session> -Paths <p1,p2,...>
                                        For agents with no hook: exit 0 when the paths are free for you, 3 (with who
                                        has them) when another session's fresh claim covers one.
  precommit                             Run by the git pre-commit hook: refuses a commit of staged files another
                                        session claims. Set AGENT_COORDINATION_OWNER to your owner name so your own
                                        claim doesn't count, or delete your claim once your change is done.
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('hook', 'check', 'precommit')]
    [string]$Command,
    [string]$Owner = $env:AGENT_COORDINATION_OWNER,
    [string[]]$Paths = @(),
    [string]$Agent = '',
    [string]$Project = ''
)

$ErrorActionPreference = 'Stop'

# The Unity project: the folder above this script that has ProjectSettings and Assets (the package sits in Packages/ or
# Library/PackageCache/), or else the folder the agent runs in.
function Find-Project([string]$Fallback) {
    $folder = $PSScriptRoot
    while ($folder) {
        if ((Test-Path -LiteralPath (Join-Path $folder 'ProjectSettings')) -and (Test-Path -LiteralPath (Join-Path $folder 'Assets'))) { return $folder }
        $parent = Split-Path -Parent $folder
        if ($parent -eq $folder) { break }
        $folder = $parent
    }
    if ($Fallback) { return $Fallback }
    return (Get-Location).Path
}

function Get-Setting([string]$Root, [string]$Name, $Default) {
    $file = Join-Path $Root 'UserSettings/AgentCoordination.asset'
    if (-not (Test-Path -LiteralPath $file)) { return $Default }
    foreach ($line in [IO.File]::ReadAllLines($file)) {
        if ($line -match "^\s*m_${Name}:\s*(.*?)\s*$") { return $Matches[1] }
    }
    return $Default
}

# A path made project-relative with forward slashes; $null when it's outside the project.
function ConvertTo-ProjectPath([string]$Path, [string]$Root, [string]$WorkingFolder) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return $null }
    $path = $Path.Trim().Trim('"', "'")
    if (-not [IO.Path]::IsPathRooted($path)) {
        $base = if ($WorkingFolder) { $WorkingFolder } else { $Root }
        $path = Join-Path $base $path
    }
    try { $full = [IO.Path]::GetFullPath($path) } catch { return $null }
    $full = $full.Replace('\', '/')
    $rootFull = [IO.Path]::GetFullPath($Root).Replace('\', '/').TrimEnd('/') + '/'
    if (-not $full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { return $null }
    return $full.Substring($rootFull.Length).TrimEnd('/')
}

# Same rules as EditClaims.Matches: a file, a folder ending in /, or a pattern (* within a name, ** across folders, ?).
function Test-EntryMatches([string]$Entry, [string]$Path) {
    $entry = $Entry.Trim().Replace('\', '/')
    while ($entry.StartsWith('./')) { $entry = $entry.Substring(2) }
    $entry = $entry.TrimStart('/')
    if (-not $entry -or -not $Path) { return $false }
    if ($entry.EndsWith('/')) {
        return $Path.StartsWith($entry, [StringComparison]::OrdinalIgnoreCase) -or $Path -ieq $entry.TrimEnd('/')
    }
    if ($entry.IndexOfAny([char[]]'*?') -lt 0) { return $Path -ieq $entry }
    $regex = New-Object Text.StringBuilder '^'
    for ($i = 0; $i -lt $entry.Length; $i++) {
        $c = $entry[$i]
        if ($c -eq '*' -and $i + 1 -lt $entry.Length -and $entry[$i + 1] -eq '*') {
            $isFolders = $i + 2 -lt $entry.Length -and $entry[$i + 2] -eq '/'
            [void]$regex.Append($(if ($isFolders) { '(?:.*/)?' } else { '.*' }))
            $i += $(if ($isFolders) { 2 } else { 1 })
        } elseif ($c -eq '*') { [void]$regex.Append('[^/]*') }
        elseif ($c -eq '?') { [void]$regex.Append('[^/]') }
        else { [void]$regex.Append([Regex]::Escape([string]$c)) }
    }
    [void]$regex.Append('$')
    return [Regex]::IsMatch($Path, $regex.ToString(), 'IgnoreCase, CultureInvariant')
}

# The fresh claims: @{ Owner; Written; Entries }.
function Read-Claims([string]$Root) {
    $claims = @()
    $folder = Join-Path $Root 'Temp/EditClaims'
    if (-not (Test-Path -LiteralPath $folder)) { return $claims }
    $lifetime = [double]::Parse((Get-Setting $Root 'EditClaimLifetimeMinutes' '20'), [Globalization.CultureInfo]::InvariantCulture)
    $now = [DateTime]::UtcNow
    foreach ($file in Get-ChildItem -LiteralPath $folder -Filter '*.claim' -File) {
        if (($now - $file.LastWriteTimeUtc).TotalMinutes -gt $lifetime) { continue }
        try { $lines = [IO.File]::ReadAllLines($file.FullName) } catch { continue }
        $entries = @($lines | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
        $claims += [pscustomobject]@{ Owner = $file.BaseName; Written = $file.LastWriteTime; Entries = $entries }
    }
    return $claims
}

# Each path another owner's fresh claim covers, as "path (owner, claim written HH:mm)".
function Find-Taken([string]$Root, [string[]]$ProjectPaths, [string]$Self) {
    $taken = @()
    $claims = Read-Claims $Root
    foreach ($path in $ProjectPaths) {
        if (-not $path) { continue }
        # A claim file itself is never guarded: each session writes its own.
        if ($path -like 'Temp/EditClaims/*') { continue }
        foreach ($claim in $claims) {
            if ($Self -and $claim.Owner -ieq $Self) { continue }
            foreach ($entry in $claim.Entries) {
                if (Test-EntryMatches $entry $path) {
                    $taken += [pscustomobject]@{ Path = $path; Owner = $claim.Owner; Written = $claim.Written.ToString('HH:mm') }
                    break
                }
            }
        }
    }
    return $taken
}

function Add-Event([string]$Root, [string]$Kind, [string]$Who, [string]$Detail) {
    try {
        $folder = Join-Path $Root 'Logs/AgentCoordination'
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $entry = [ordered]@{ Time = [DateTime]::UtcNow.ToString('o'); Kind = $Kind; Owner = [string]$Who; Detail = [string]$Detail }
        $line = ($entry | ConvertTo-Json -Compress) + "`n"
        $stream = [IO.File]::Open((Join-Path $folder 'Events.jsonl'), [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        try { $bytes = [Text.Encoding]::UTF8.GetBytes($line); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    } catch { }
}

function Get-Reason($Taken, [string]$Self, [string]$What) {
    $list = ($Taken | ForEach-Object { "$($_.Path) ($($_.Owner), claim written $($_.Written))" }) -join '; '
    $owners = @($Taken | ForEach-Object { $_.Owner } | Select-Object -Unique)
    $reason = "Agent Coordination: $What claimed by another session that is editing it: $list. Don't edit it: wait until its claim (Temp/EditClaims/<owner>.claim) is gone, message that session (unity-recovery.ps1 send -Owner <you> -To `"$($owners[0])`" -Text ...), or ask the user."
    if (-not $Self) {
        $reason += " If that claim is yours, rewrite or touch your claim file from your shell (touch `"Temp/EditClaims/<your owner>.claim`"), so the guard learns which session you are, then try again."
    }
    return $reason
}

# ---- hook ----------------------------------------------------------------------------------------------------------

# The session's id, in whichever field the tool uses.
function Get-SessionId($Call) {
    foreach ($name in 'session_id', 'sessionId', 'conversation_id', 'conversationId') {
        $value = $Call.$name
        if ($value) { return [string]$value }
    }
    return $null
}

function Get-SessionFile([string]$Root, [string]$Id) {
    $safe = $Id
    foreach ($c in [IO.Path]::GetInvalidFileNameChars()) { $safe = $safe.Replace([string]$c, '-') }
    return Join-Path $Root "Temp/EditClaims/Sessions/$safe.owner"
}

# Every string under an argument object whose name says it's a path.
function Get-ArgumentPaths($Arguments) {
    $paths = @()
    if ($null -eq $Arguments) { return $paths }
    foreach ($property in $Arguments.PSObject.Properties) {
        $name = $property.Name
        $value = $property.Value
        if ($name -match '^(?i)(file_?path|path|notebook_?path|target_?file|absolute_?path|filename|file|source_?path|destination_?path|new_?path|old_?path)$') {
            if ($value -is [string]) { $paths += $value }
            elseif ($value -is [array]) { $paths += @($value | Where-Object { $_ -is [string] }) }
        } elseif ($name -match '^(?i)(edits|files|changes)$' -and $value -is [array]) {
            foreach ($item in $value) { if ($item -isnot [string]) { $paths += Get-ArgumentPaths $item } }
        }
    }
    return $paths
}

# Files an apply_patch (Codex) changes, from its headers.
function Get-PatchPaths([string]$Patch) {
    $paths = @()
    foreach ($match in [Regex]::Matches($Patch, '(?m)^\*\*\* (?:Update File|Add File|Delete File|Move to): (.+?)\s*$')) {
        $paths += $match.Groups[1].Value
    }
    return $paths
}

# A shell command without the text it feeds to programs (heredocs, here-strings), which is data, not commands.
function Remove-InlineText([string]$Line) {
    $line = [Regex]::Replace($Line, '<<-?\s*([''"]?)(\w+)\1[^\n]*\n[\s\S]*?\n\s*\2\s*(?=\n|$)', '')
    return [Regex]::Replace($line, '@([''"])\r?\n[\s\S]*?\r?\n\1@', '')
}

# Files a shell command writes to, as far as can be told: redirections, tee, Set-Content / Out-File / Add-Content,
# sed -i, and rm / mv / cp / Remove-Item / Move-Item targets. Names with placeholders or variables in them can't be told,
# so they're left out.
function Get-ShellWrites([string]$Line) {
    $paths = @()
    $Line = Remove-InlineText $Line
    $token = '(?:"([^"]+)"|''([^'']+)''|([^\s"''|;&<>()]+))'
    $patterns = @(
        "(?:^|\s)\d?>>?\s*$token",
        "\btee\b(?:\s+-a)?\s+$token",
        "\b(?:Set-Content|Out-File|Add-Content|New-Item|Remove-Item|Move-Item|Copy-Item)\b(?:\s+-(?:LiteralPath|Path|FilePath|Destination|Force|Encoding\s+\S+|NoNewline|Recurse|Value\s+\S+))*\s+$token",
        "\bsed\s+-i\S*(?:\s+-e)?\s+(?:'[^']*'|`"[^`"]*`"|\S+)\s+$token",
        "\b(?:rm|mv|cp)\b(?:\s+-\S+)*\s+$token(?:\s+$token)?"
    )
    foreach ($pattern in $patterns) {
        foreach ($match in [Regex]::Matches($Line, $pattern)) {
            for ($g = 1; $g -lt $match.Groups.Count; $g++) {
                $value = $match.Groups[$g].Value
                if ($value -and $value -notmatch '^(/dev/null|\$null|NUL|&\d)$' -and $value -notmatch '[<>{}$*?`]') { $paths += $value }
            }
        }
    }
    return $paths
}

# The owner whose claim this call writes, when it writes exactly one: a Write to Temp/EditClaims/<owner>.claim, or a
# shell command that writes or touches it. Reading someone else's claim never counts.
function Get-ClaimWriter([string[]]$WrittenPaths, [string]$Command) {
    $owners = @()
    foreach ($path in $WrittenPaths) {
        if ($path -match '(?i)EditClaims[/\\]([^/\\*?]+)\.claim$') { $owners += $Matches[1] }
    }
    $commandLine = if ($Command) { Remove-InlineText $Command } else { '' }
    if ($commandLine -match '(?i)(>|\btee\b|\btouch\b|Set-Content|Out-File|Add-Content|New-Item|WriteAll(Text|Lines)|\(Get-Item[^)]*\)\.LastWriteTime)') {
        foreach ($match in [Regex]::Matches($commandLine, '(?i)EditClaims[/\\]([^/\\*?"''\r\n]+?)\.claim')) { $owners += $match.Groups[1].Value }
    }
    # A placeholder (<owner>, $OWNER, {owner}) names nobody.
    $owners = @($owners | Where-Object { $_ -notmatch '[<>{}$`]' } | Select-Object -Unique)
    if ($owners.Count -eq 1) { return $owners[0] }
    return $null
}

# The AI making a hook call: the one the hook's registration names (-Agent), or else one told from the call itself
# (.claude/settings.local.json is run by several AIs). Named says which of the two it was.
function Get-HookAgent($Call, [ref]$Named) {
    $Named.Value = [bool]$Agent
    if ($Agent) { return $Agent }
    if ($Call.cursor_version) { return 'Cursor' }
    if ([string]$Call.transcript_path -match '[\\/]\.claude[\\/]') { return 'Claude' }
    return $null
}

# Records which AI is behind a session in Logs/AgentCoordination/Agents/<owner>.json (read by the Editor, see
# AgentRecords.cs), outside Temp so it outlives a restart. An AI the session named itself is never replaced by one told
# from the call, and an unchanged record is rewritten at most hourly.
function Save-Agent([string]$Root, [string]$Who, [string]$AI, [bool]$IsNamed) {
    if (-not $Who -or -not $AI) { return }
    $safe = $Who
    foreach ($c in [IO.Path]::GetInvalidFileNameChars()) { $safe = $safe.Replace([string]$c, '-') }
    $folder = Join-Path $Root 'Logs/AgentCoordination/Agents'
    $path = Join-Path $folder "$safe.json"
    $now = [DateTime]::UtcNow.Ticks
    if (Test-Path -LiteralPath $path) {
        try {
            $known = [IO.File]::ReadAllText($path) | ConvertFrom-Json
            if ($known.Owner -eq $Who) {
                if (-not $IsNamed -and -not $known.IsDetected) { return }
                if ($known.Agent -eq $AI -and [bool]$known.IsDetected -eq (-not $IsNamed) -and ($now - [long]$known.NamedUtcTicks) -lt [TimeSpan]::TicksPerHour) { return }
            }
        } catch { }
    }
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $json = [ordered]@{ Owner = $Who; Agent = $AI; NamedUtcTicks = $now; IsDetected = (-not $IsNamed) } | ConvertTo-Json
    $temporary = "$path.$PID.tmp"
    [IO.File]::WriteAllText($temporary, $json)
    Move-Item -LiteralPath $temporary -Destination $path -Force
}

function Exit-Deny([string]$Reason, [bool]$IsJsonDecision) {
    if ($IsJsonDecision) {
        # Antigravity reads a decision on stdout and lets any non-zero exit through.
        [Console]::Out.Write((@{ decision = 'deny'; reason = $Reason } | ConvertTo-Json -Compress))
        exit 0
    }
    [Console]::Error.Write($Reason)
    exit 2
}

function Invoke-Hook {
    [Console]::InputEncoding = [Text.Encoding]::UTF8
    $raw = [Console]::In.ReadToEnd().TrimStart([char]0xFEFF)
    if (-not $raw.Trim()) { exit 0 }
    $call = $raw | ConvertFrom-Json
    $workingFolder = if ($call.cwd) { [string]$call.cwd } else { (Get-Location).Path }
    $root = if ($Project) { $Project } else { Find-Project $workingFolder }

    # The tool and its arguments, in each tool's shape.
    $isJsonDecision = $null -ne $call.toolCall
    if ($isJsonDecision) { $tool = [string]$call.toolCall.name; $arguments = $call.toolCall.args }
    else { $tool = [string]$call.tool_name; $arguments = $call.tool_input }
    if ($arguments -is [string]) { try { $arguments = $arguments | ConvertFrom-Json } catch { $arguments = [pscustomobject]@{ command = $arguments } } }

    $command = $null
    if ($arguments) {
        foreach ($name in 'command', 'cmd', 'CommandLine', 'script', 'patch', 'input') {
            $value = $arguments.$name
            if ($value -is [string] -and $value) { $command = $value; break }
            if ($value -is [array]) { $command = ($value | ForEach-Object { [string]$_ }) -join ' '; break }
        }
    }

    $written = @()
    if ($command -and ($tool -match '(?i)apply_patch' -or $command -match '(?m)^\*\*\* Begin Patch')) { $written += Get-PatchPaths $command }
    elseif ($command) { $written += Get-ShellWrites $command }
    if ($tool -match '(?i)write|edit|replace|create|patch|delete|insert|notebook|move|rename|update|str_replace') {
        $written += Get-ArgumentPaths $arguments
    }

    # Who this session is: told outright, or learnt from the claim it writes.
    $sessionId = Get-SessionId $call
    $self = $Owner
    $writer = Get-ClaimWriter $written $command
    if ($sessionId) {
        $sessionFile = Get-SessionFile $root $sessionId
        if ($writer) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $sessionFile) | Out-Null
            [IO.File]::WriteAllText($sessionFile, $writer)
        }
        if (-not $self -and (Test-Path -LiteralPath $sessionFile)) { $self = ([IO.File]::ReadAllText($sessionFile)).Trim() }
    }
    if (-not $self -and $writer) { $self = $writer }
    try {
        $isNamed = $false
        Save-Agent $root $self (Get-HookAgent $call ([ref]$isNamed)) $isNamed
    } catch { }

    $projectPaths = @($written | ForEach-Object { ConvertTo-ProjectPath $_ $root $workingFolder } | Where-Object { $_ })
    if ($projectPaths.Count -eq 0) { exit 0 }
    $taken = @(Find-Taken $root $projectPaths $self)
    if ($taken.Count -eq 0) { exit 0 }

    $who = if ($self) { $self } else { "an unnamed session ($tool)" }
    Add-Event $root 'guard.refused' $who ((($taken | ForEach-Object { "$($_.Path) is $($_.Owner)'s" }) -join '; '))
    Exit-Deny (Get-Reason $taken $self 'this edit touches files') $isJsonDecision
}

# ---- check and precommit -------------------------------------------------------------------------------------------

function Invoke-Check {
    $root = if ($Project) { $Project } else { Find-Project '' }
    $list = @($Paths | ForEach-Object { $_ -split ',' } | Where-Object { $_.Trim() })
    $projectPaths = @($list | ForEach-Object { ConvertTo-ProjectPath $_ $root $root } | Where-Object { $_ })
    $taken = @(Find-Taken $root $projectPaths $Owner)
    if ($taken.Count -eq 0) { Write-Output 'free'; exit 0 }
    Write-Output 'claimed'
    Write-Output (Get-Reason $taken $Owner 'these files are')
    exit 3
}

function Invoke-Precommit {
    $root = if ($Project) { $Project } else { Find-Project '' }
    $top = (git rev-parse --show-toplevel 2>$null)
    if (-not $top) { exit 0 }
    $staged = @(git -c core.quotepath=off diff --cached --name-only --diff-filter=ACDMRT 2>$null)
    $projectPaths = @($staged | ForEach-Object { ConvertTo-ProjectPath (Join-Path $top $_) $root $top } | Where-Object { $_ })
    $taken = @(Find-Taken $root $projectPaths $Owner)
    if ($taken.Count -eq 0) { exit 0 }
    Add-Event $root 'guard.refused' $(if ($Owner) { $Owner } else { 'a commit' }) ("commit of " + (($taken | ForEach-Object { "$($_.Path) ($($_.Owner))" }) -join '; '))
    [Console]::Error.WriteLine("Agent Coordination: this commit has files another session is still editing:")
    $taken | ForEach-Object { [Console]::Error.WriteLine("  $($_.Path)  ($($_.Owner), claim written $($_.Written))") }
    [Console]::Error.WriteLine("Unstage them, or wait until that claim (Temp/EditClaims/<owner>.claim) is gone. If the claim is yours, delete it (your change is done) or set AGENT_COORDINATION_OWNER to your owner name. A person sure of it can commit with --no-verify.")
    exit 1
}

try {
    switch ($Command) {
        'hook' { Invoke-Hook }
        'check' { Invoke-Check }
        'precommit' { Invoke-Precommit }
    }
} catch {
    # A fault of the guard's own never blocks anyone's work (some tools refuse on any non-zero exit).
    if ($Command -eq 'check') { Write-Output "error: $($_.Exception.Message)"; exit 0 }
    exit 0
}
