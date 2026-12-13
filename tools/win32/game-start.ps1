<#
.SYNOPSIS
  Starts Stronghold Crusader DE directly from its exe, without Steam, so Steam cannot apply an update.

.DESCRIPTION
  Runs safety checks first and starts nothing unless all pass (each failure: exit 1, message on stderr):
    - the game is not already running from this folder (games running from other folders, for example
      instances made with game-instance.ps1, are allowed and listed)
    - the game exe (-ExeName, exact name) exists in -GameDir
    - the manifest describes this folder: its installdir equals the name of -GameDir (a copied game folder, for
      example a second "- modded" folder, is not described by the manifest and is refused). The manifest is
      taken from the steamapps folder of the Steam library containing -GameDir (override: -SteamAppsDir).
    - steam_appid.txt exists in -GameDir and contains the AppId. Without it the game hands over to Steam
      (RestartAppIfNecessary) and Steam may update it. This tool never creates that file; you create it yourself.
    - steamapps\appmanifest_<AppId>.acf is readable, StateFlags is 4 (fully installed, no update pending)
    - TargetBuildID is 0 or equal to buildid (no queued update)
    - with -ExpectedBuild: buildid equals it

  Instances (a folder with instance.json, made by game-instance.ps1) are copies: the Steam manifest checks are
  run against the instance's source folder instead, and the copy itself must still contain steam_appid.txt.
  If the folder that holds the instances contains instance-check.ps1, it is called with -Name <folder name>
  first (for example to enforce a booking list); any exit code other than 0 refuses the start.

  Then the exe is started with Start-Process (working directory = -GameDir, arguments from -GameArgs; -Windowed
  adds "-screen-fullscreen 0 -screen-width <Width> -screen-height <Height>") and the PID is printed.
  This tool never calls steam.exe and never uses steam:// URLs.

  With -IsolateSettings (instances only) the game gets its own APIShared personal settings: the environment
  variable SHCDE_APISHARED_SETTINGS_ROOT is set to <instance>\_profile\APIShared for the started process, so
  settings.msgpack and Presets of every mod GUID live there instead of Documents\SHCDE\APIShared, which is shared by
  all copies of one Windows user. Needs an APIShared build that reads the variable; older builds ignore it. The
  folder is kept between starts. Without the switch the start is unchanged (the variable is passed on as inherited).

  With -WaitForLog it waits until BepInEx\LogOutput.log contains a match for the regex -ReadyPattern in content
  written after the launch: the log's length and first bytes are recorded before the start, and only a
  truncated/recreated file or content appended after the recorded length counts (the game truncates the log at
  start). On timeout the game is left running.

  Exit codes: 0 started (and ready, with -WaitForLog) or dry run passed, 1 a safety check failed / start failed /
  timeout waiting for the log, 2 invalid usage.

.EXAMPLE
  .\game-start.ps1 -GameDir "D:\Games\Stronghold Crusader Definitive Edition" -ExpectedBuild 24816905 -DryRun
.EXAMPLE
  .\game-start.ps1 -GameDir "D:\Games\Stronghold Crusader Definitive Edition" -ExpectedBuild 24816905 -WaitForLog
.EXAMPLE
  .\game-start.ps1 -GameDir F:\SHC_Instances\K1 -IsolateSettings -WaitForLog
.EXAMPLE
  .\game-start.ps1 -SelfTest
#>
param(
    [string]$GameDir,
    [string]$ExeName = 'Stronghold Crusader Definitive Edition.exe',
    [string]$ExpectedBuild,
    [string]$SteamAppsDir,
    [string]$AppId = '3024040',
    [switch]$WaitForLog,
    [string]$ReadyPattern = 'Chainloader startup complete',
    [int]$TimeoutSeconds = 180,
    [switch]$DryRun,
    [string]$ProcessName = 'Stronghold Crusader Definitive Edition',
    [string[]]$GameArgs = @(),
    [switch]$Windowed,
    [int]$Width = 1280,
    [int]$Height = 720,
    [switch]$IsolateSettings,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
function Write-Err([string]$Message) { [Console]::Error.WriteLine($Message) }

# ---- pure logic (no file system, no processes), covered by -SelfTest ----

# Returns a hashtable of the top-level "Key" "Value" pairs of a Steam .acf text (nested blocks are skipped).
function ConvertFrom-AcfTopLevel([string]$Text) {
    $result = @{}
    $depth = 0
    foreach ($line in ($Text -split "`r?`n")) {
        $t = $line.Trim()
        if ($t -eq '{') { $depth++; continue }
        if ($t -eq '}') { $depth--; continue }
        # the file root is "AppState" { ... }: its direct children are at depth 1
        if ($depth -eq 1 -and $t -match '^"([^"]+)"\s+"([^"]*)"$') { $result[$Matches[1]] = $Matches[2] }
    }
    return $result
}

# Default steamapps folder: two levels above the game folder; $null when GameDir has no such ancestors (e.g. a drive root).
function Get-DefaultSteamAppsDir([string]$GameDir) {
    try {
        $parent = Split-Path -Parent $GameDir
        if (-not $parent) { return $null }
        $grand = Split-Path -Parent $parent
        if (-not $grand) { return $null }
        return $grand
    } catch { return $null }   # e.g. 'C:' (drive without a path)
}

# Returns the list of problems (empty = ok) found in the parsed manifest.
# $GameDirName (optional): leaf name of the game folder; must equal the manifest's installdir.
function Get-AcfProblems($Acf, [string]$AppId, [string]$ExpectedBuild, [string]$GameDirName) {
    $p = New-Object System.Collections.ArrayList
    $required = @('StateFlags', 'buildid', 'TargetBuildID')
    if ($GameDirName) { $required += 'installdir' }
    foreach ($k in $required) {
        if (-not $Acf.ContainsKey($k)) { [void]$p.Add("appmanifest_$AppId.acf has no '$k' entry (unreadable or unexpected format).") }
    }
    if ($p.Count -gt 0) { return , $p }
    if ($Acf['StateFlags'] -ne '4') {
        [void]$p.Add("StateFlags is $($Acf['StateFlags']), not 4: the game is not fully installed or an update is pending. Starting it could trigger or break on an update.")
    }
    if ($Acf['TargetBuildID'] -ne '0' -and $Acf['TargetBuildID'] -ne $Acf['buildid']) {
        [void]$p.Add("TargetBuildID is $($Acf['TargetBuildID']) but buildid is $($Acf['buildid']): Steam has an update queued.")
    }
    if ($ExpectedBuild -and $Acf['buildid'] -ne $ExpectedBuild) {
        [void]$p.Add("buildid is $($Acf['buildid']) but -ExpectedBuild is $ExpectedBuild.")
    }
    if ($GameDirName -and $Acf['installdir'] -ne $GameDirName) {
        [void]$p.Add("the manifest describes the folder '$($Acf['installdir'])', not '$GameDirName': it does not describe this game folder (a copied folder?). Its build and update state say nothing about this copy.")
    }
    return , $p
}

# APIShared personal settings folder of an instance (-IsolateSettings).
$SettingsRootVariable = 'SHCDE_APISHARED_SETTINGS_ROOT'
function Get-InstanceSettingsRoot([string]$GameDir) { return (Join-Path (Join-Path $GameDir '_profile') 'APIShared') }

# Returns $true when the string is a valid regular expression.
function Test-Regex([string]$Pattern) {
    try { [void](New-Object System.Text.RegularExpressions.Regex $Pattern); return $true } catch { return $false }
}

# Returns the text of the log that counts as written after the launch, or '' when nothing new.
# $Before: @{ Exists; Length; Head (first bytes, up to 64) } recorded before the start; $Bytes: current file content.
function Get-NewLogText($Before, [byte[]]$Bytes) {
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { return '' }
    $enc = [System.Text.Encoding]::UTF8
    if (-not $Before.Exists -or $Bytes.Length -lt $Before.Length) { return $enc.GetString($Bytes) }   # new or truncated file
    $n = [Math]::Min($Before.Head.Length, $Bytes.Length)
    for ($i = 0; $i -lt $n; $i++) {
        if ($Bytes[$i] -ne $Before.Head[$i]) { return $enc.GetString($Bytes) }   # rewritten (truncated and regrown)
    }
    if ($Bytes.Length -eq $Before.Length) { return '' }
    return $enc.GetString($Bytes, $Before.Length, $Bytes.Length - $Before.Length)   # appended content only
}

if ($SelfTest) {
    $script:fail = 0
    function Check([string]$Label, [bool]$Cond) {
        if ($Cond) { Write-Output "ok   $Label" } else { Write-Output "FAIL $Label"; $script:fail++ }
    }
    function New-Acf([string]$Flags, [string]$Build, [string]$Target) {
        $t = "`t"
        $lines = @(
            '"AppState"', '{',
            "$t`"appid`"$t$t`"3024040`"",
            "$t`"installdir`"$t$t`"Stronghold Crusader Definitive Edition`"",
            "$t`"StateFlags`"$t$t`"$Flags`"",
            "$t`"buildid`"$t$t`"$Build`"",
            "$t`"TargetBuildID`"$t$t`"$Target`"",
            "$t`"InstalledDepots`"", "$t{",
            "$t$t`"3024041`"", "$t$t{",
            "$t$t$t`"manifest`"$t$t`"111`"",
            "$t$t$t`"size`"$t$t`"222`"",
            "$t$t}", "$t}",
            "$t`"UserConfig`"", "$t{",
            "$t$t`"language`"$t$t`"german`"",
            "$t}", '}'
        )
        return ($lines -join "`n")
    }
    $acf = ConvertFrom-AcfTopLevel (New-Acf '4' '24816905' '0')
    Check 'parse: top-level keys' ($acf['buildid'] -eq '24816905' -and $acf['StateFlags'] -eq '4' -and $acf['appid'] -eq '3024040')
    Check 'parse: nested keys are not top-level' (-not $acf.ContainsKey('manifest') -and -not $acf.ContainsKey('language'))
    Check 'parse: CRLF text' ((ConvertFrom-AcfTopLevel ((New-Acf '4' '7' '0') -replace "`n", "`r`n"))['buildid'] -eq '7')
    Check 'ok case: no problems' ((Get-AcfProblems $acf '3024040' '24816905').Count -eq 0)
    Check 'ok case without -ExpectedBuild' ((Get-AcfProblems $acf '3024040' '').Count -eq 0)
    $p = Get-AcfProblems (ConvertFrom-AcfTopLevel (New-Acf '6' '24816905' '0')) '3024040' ''
    Check 'StateFlags 6 rejected' ($p.Count -eq 1 -and $p[0] -match 'StateFlags is 6')
    $p = Get-AcfProblems (ConvertFrom-AcfTopLevel (New-Acf '4' '24816905' '25000000')) '3024040' ''
    Check 'TargetBuildID newer rejected' ($p.Count -eq 1 -and $p[0] -match 'update queued')
    $p = Get-AcfProblems (ConvertFrom-AcfTopLevel (New-Acf '4' '24816905' '24816905')) '3024040' ''
    Check 'TargetBuildID equal to buildid ok' ($p.Count -eq 0)
    $p = Get-AcfProblems $acf '3024040' '19596844'
    Check 'buildid mismatch rejected' ($p.Count -eq 1 -and $p[0] -match 'ExpectedBuild')
    $partial = ConvertFrom-AcfTopLevel ("`"AppState`"`n{`n`t`"buildid`"`t`t`"1`"`n}")
    $p = Get-AcfProblems $partial '3024040' ''
    Check 'missing keys rejected' ($p.Count -eq 2 -and $p[0] -match "no 'StateFlags'")
    $p = Get-AcfProblems (ConvertFrom-AcfTopLevel 'garbage') '3024040' ''
    Check 'garbage text rejected' ($p.Count -eq 3)
    # installdir vs game folder name
    $dn = 'Stronghold Crusader Definitive Edition'
    Check 'installdir matches folder name (case-insensitive)' ((Get-AcfProblems $acf '3024040' '' 'stronghold crusader definitive edition').Count -eq 0)
    $p = Get-AcfProblems $acf '3024040' '' "$dn - modded"
    Check 'copied folder (installdir mismatch) rejected' ($p.Count -eq 1 -and $p[0] -match 'does not describe this game folder')
    $p = Get-AcfProblems $partial '3024040' '' $dn
    Check 'missing installdir rejected when folder name given' (($p -join '|') -match "no 'installdir'")
    # default steamapps dir
    Check 'steamapps dir: normal path' ((Get-DefaultSteamAppsDir 'C:\Steam\steamapps\common\Game') -eq 'C:\Steam\steamapps')
    Check 'steamapps dir: drive root -> null' ($null -eq (Get-DefaultSteamAppsDir 'C:\'))
    Check 'steamapps dir: bare drive (C:) -> null' ($null -eq (Get-DefaultSteamAppsDir 'C:'))
    Check 'steamapps dir: too shallow -> null' ($null -eq (Get-DefaultSteamAppsDir 'C:\Game'))
    # regex validation
    Check 'settings root: below the instance' ((Get-InstanceSettingsRoot 'F:\SHC_Instances\K3') -eq 'F:\SHC_Instances\K3\_profile\APIShared')
    Check 'regex: valid' (Test-Regex 'Chainloader startup complete')
    Check 'regex: invalid rejected' (-not (Test-Regex 'abc(['))
    # new log text
    $enc = [System.Text.Encoding]::UTF8
    $old = $enc.GetBytes("old line Chainloader startup complete`n")
    $before = @{ Exists = $true; Length = $old.Length; Head = $old[0..([Math]::Min(63, $old.Length - 1))] }
    Check 'log: unchanged file -> nothing new' ((Get-NewLogText $before $old) -eq '')
    Check 'log: appended content only' ((Get-NewLogText $before ($old + $enc.GetBytes('new'))) -eq 'new')
    Check 'log: truncated file -> whole content' ((Get-NewLogText $before $enc.GetBytes('abc')) -eq 'abc')
    Check 'log: empty file -> nothing' ((Get-NewLogText $before (New-Object byte[] 0)) -eq '')
    $regrown = $enc.GetBytes("fresh start with a much longer first line than the old log had, ready`n")
    Check 'log: truncated and regrown beyond old length -> whole content' ((Get-NewLogText $before $regrown) -match '^fresh start')
    Check 'log: no log before -> whole content' ((Get-NewLogText @{ Exists = $false; Length = 0; Head = @() } $old) -match 'old line')
    if ($script:fail -gt 0) { Write-Err "$($script:fail) self-test(s) failed"; exit 1 }
    Write-Output 'self-test passed'
    exit 0
}

# ---- parameters ----
if (-not $GameDir) { Write-Err 'game-start: -GameDir is required.'; exit 2 }
if ($TimeoutSeconds -lt 1) { Write-Err 'game-start: -TimeoutSeconds must be >= 1.'; exit 2 }
if ($AppId -notmatch '^\d+$') { Write-Err 'game-start: -AppId must be numeric.'; exit 2 }
$GameDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($GameDir).TrimEnd('\', '/')
if (-not (Test-Regex $ReadyPattern)) { Write-Err "game-start: -ReadyPattern is not a valid regular expression: $ReadyPattern"; exit 2 }
if ($ExeName -match '[\\/*?]') { Write-Err 'game-start: -ExeName must be a plain file name (no path, no wildcards).'; exit 2 }
if (-not $SteamAppsDir) {
    $SteamAppsDir = Get-DefaultSteamAppsDir $GameDir
    if (-not $SteamAppsDir) {
        Write-Err "game-start: cannot derive the steamapps folder from -GameDir '$GameDir' (expected <library>\steamapps\common\<game>); pass the game folder itself or use -SteamAppsDir."
        exit 2
    }
}
$SteamAppsDir =$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SteamAppsDir)

# ---- safety checks ----
if (-not (Test-Path -LiteralPath $GameDir -PathType Container)) { Write-Err "game-start: game folder not found: $GameDir"; exit 1 }
$exePath = Join-Path $GameDir $ExeName
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) { Write-Err "game-start: game exe '$ExeName' not found in $GameDir (use -ExeName if it is named differently)."; exit 1 }
$exe = Get-Item -LiteralPath $exePath
$running = @(Get-Process | Where-Object { $_.ProcessName -like $ProcessName })
$here = @(); $elsewhere = @()
foreach ($r in $running) {
    $rp = $null
    try { $rp = $r.Path } catch { }
    if (-not $rp) {
        $gone = $false
        try { $r.Refresh(); $gone = $r.HasExited } catch { $gone = $true }   # a process that is exiting has no path
        if ($gone) { continue }
        Write-Err "game-start: cannot read the path of the running game process PID $($r.Id) (elevated?). Not starting."
        exit 1
    }
    if ($rp -eq $exe.FullName) { $here += $r } else { $elsewhere += $r }
}
if ($here.Count -gt 0) {
    Write-Err "game-start: the game is already running from this folder (PID $($here[0].Id)). Not starting a second instance."
    exit 1
}
foreach ($r in $elsewhere) { Write-Output "note: another game is running from a different folder (PID $($r.Id)): $($r.Path)" }

# An instance (game-instance.ps1) is checked against the manifest of its source folder.
$manifestDir = $GameDir
$instanceFile = Join-Path $GameDir 'instance.json'
$isInstance = Test-Path -LiteralPath $instanceFile -PathType Leaf
# Only copies get their own settings folder: the original game folder is never written to.
if ($IsolateSettings -and -not $isInstance) {
    Write-Err "game-start: -IsolateSettings needs an instance (a folder with instance.json from game-instance.ps1): $GameDir"
    exit 1
}
if ($isInstance) {
    try { $instance = Get-Content -LiteralPath $instanceFile -Raw | ConvertFrom-Json } catch {
        Write-Err "game-start: instance.json is unreadable: $($_.Exception.Message)"; exit 1
    }
    if (-not $instance.source) { Write-Err 'game-start: instance.json has no source folder.'; exit 1 }
    $manifestDir = [string]$instance.source
    Write-Output "instance '$($instance.name)' (product '$($instance.product)'), source: $manifestDir"
    $instanceCheck = Join-Path (Split-Path -Parent $GameDir) 'instance-check.ps1'
    if (Test-Path -LiteralPath $instanceCheck -PathType Leaf) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $instanceCheck -Name (Split-Path -Leaf $GameDir)
        if ($LASTEXITCODE -ne 0) { Write-Err "game-start: refused by $instanceCheck (exit code $LASTEXITCODE)."; exit 1 }
    }
    if (-not $PSBoundParameters.ContainsKey('SteamAppsDir')) {
        $SteamAppsDir = Get-DefaultSteamAppsDir $manifestDir
        if (-not $SteamAppsDir) { Write-Err "game-start: cannot derive the steamapps folder from the instance source '$manifestDir'; use -SteamAppsDir."; exit 2 }
    }
}

$appIdFile = Join-Path $GameDir 'steam_appid.txt'
$appIdOk = $false
if (Test-Path -LiteralPath $appIdFile -PathType Leaf) {
    $raw = [string](Get-Content -LiteralPath $appIdFile -Raw -ErrorAction SilentlyContinue)
    $appIdOk = $raw.Trim() -eq $AppId
}
if (-not $appIdOk) {
    Write-Err ("game-start: steam_appid.txt is missing in the game folder or does not contain $AppId ($appIdFile).`n" +
        "Without it the game hands the start over to Steam (RestartAppIfNecessary), and Steam may apply an update.`n" +
        "This tool never creates the file. Create it yourself (a text file with just the AppId, $AppId), then run again.")
    exit 1
}

$acfPath = Join-Path $SteamAppsDir "appmanifest_$AppId.acf"
if (-not (Test-Path -LiteralPath $acfPath -PathType Leaf)) {
    Write-Err "game-start: manifest not found: $acfPath (use -SteamAppsDir if the steamapps folder is elsewhere)."
    exit 1
}
try { $acfText = Get-Content -LiteralPath $acfPath -Raw } catch {
    Write-Err "game-start: manifest unreadable: $acfPath ($($_.Exception.Message))"; exit 1
}
$acf = ConvertFrom-AcfTopLevel $acfText
$problems = Get-AcfProblems $acf $AppId $ExpectedBuild (Split-Path -Leaf $manifestDir)
if ($problems.Count -gt 0) {
    foreach ($m in $problems) { Write-Err "game-start: $m" }
    exit 1
}

Write-Output ("checks passed: build {0}, StateFlags 4, no update queued, steam_appid.txt ok" -f $acf['buildid'])
$settingsRoot = $null
if ($IsolateSettings) {
    $settingsRoot = Get-InstanceSettingsRoot $GameDir
    Write-Output "settings: APIShared personal settings in $settingsRoot ($SettingsRootVariable)"
}
if ($DryRun) {
    Write-Output ("dry run: would start '{0}' with working directory '{1}'" -f $exe.FullName, $GameDir)
    exit 0
}

# ---- start ----
# Record the log state before the launch: the game truncates the log at start.
$log = Join-Path $GameDir 'BepInEx\LogOutput.log'
$before = @{ Exists = $false; Length = 0; Head = @() }
if (Test-Path -LiteralPath $log -PathType Leaf) {
    try {
        $b = [System.IO.File]::ReadAllBytes($log)
        $before = @{ Exists = $true; Length = $b.Length; Head = @($b | Select-Object -First 64) }
    } catch { Write-Err "game-start: cannot read the existing log before the start ($($_.Exception.Message)); not starting."; exit 1 }
}
$startTime = Get-Date
# The game inherits this process's environment. Restore it afterwards in case the script runs in a caller's session.
$previousRoot = [Environment]::GetEnvironmentVariable($SettingsRootVariable, 'Process')
try {
    if ($settingsRoot) { [Environment]::SetEnvironmentVariable($SettingsRootVariable, $settingsRoot, 'Process') }
    $argList = @($GameArgs)
    if ($Windowed) { $argList += @('-screen-fullscreen', '0', '-screen-width', "$Width", '-screen-height', "$Height") }
    if ($argList.Count -gt 0) { $proc = Start-Process -FilePath $exe.FullName -WorkingDirectory $GameDir -ArgumentList $argList -PassThru }
    else { $proc = Start-Process -FilePath $exe.FullName -WorkingDirectory $GameDir -PassThru }
} catch {
    Write-Err "game-start: could not start the game: $($_.Exception.Message)"
    exit 1
} finally {
    if ($settingsRoot) { [Environment]::SetEnvironmentVariable($SettingsRootVariable, $previousRoot, 'Process') }
}
Write-Output "started: PID $($proc.Id) ($($exe.Name))"
if (-not $WaitForLog) { exit 0 }

# ---- wait for the log (only a new/truncated file or content appended after the recorded length counts) ----
$deadline = $startTime.AddSeconds($TimeoutSeconds)
while ((Get-Date) -lt $deadline) {
    if ($proc.HasExited) {
        Write-Err "game-start: the game exited (exit code $($proc.ExitCode)) before the log showed '$ReadyPattern'."
        exit 1
    }
    if (Test-Path -LiteralPath $log -PathType Leaf) {
        $fs = $null
        try {
            $fs = New-Object System.IO.FileStream($log, 'Open', 'Read', 'ReadWrite')
            $bytes = New-Object byte[] $fs.Length
            $got = 0
            while ($got -lt $bytes.Length) { $n = $fs.Read($bytes, $got, $bytes.Length - $got); if ($n -le 0) { break }; $got += $n }
            if ($got -lt $bytes.Length) { [Array]::Resize([ref]$bytes, $got) }
            $text = Get-NewLogText $before $bytes
            if ($text -match $ReadyPattern) { Write-Output "ready: log matches '$ReadyPattern'"; exit 0 }
        } catch { } finally {
            if ($fs) { $fs.Dispose() }
        }
    }
    Start-Sleep -Seconds 2
}
Write-Err "game-start: timeout after $TimeoutSeconds s waiting for '$ReadyPattern' in $log. The game (PID $($proc.Id)) is still running."
exit 1
