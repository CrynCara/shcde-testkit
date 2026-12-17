<#
.SYNOPSIS
  Plays one multiplayer match between two game copies on this PC and reports whether they stayed in sync.

.DESCRIPTION
  Needs the built plugin mods/LocalNet and two booked instances (game-booking.ps1 / game-instance.ps1). Steps:
    1. compares plugins and patchers of both copies by checksum (different builds are refused)
    2. moves every plugin folder that is not in -Keep aside to <copy>\_localnet_aside (-AllPlugins: keeps them all)
    3. installs LocalNetTest.dll into both copies
    4. starts both through game-start.ps1 with the roles host and guest (variable SHCDE_LOCALNET), own settings per copy
    5. waits until both report FINISHED, one game exits, or -TimeoutMinutes is over
    6. always: ends both games (game-stop.ps1, only these two folders), takes the plugin out again, puts the folders back
    7. merges both logs by time, compares the state lines with equal ticks, writes summary.json
  Before it starts and before it changes anything in a copy it calls instance-check.ps1 (if present next to the
  copies); a copy that is no longer booked is left alone.

  Exit codes: 0 both sides finished, no resync, no difference and no lost order in the main run, counter-check detected;
  1 the run finished with another result; 2 invalid usage or preparation failed; 3 the match did not finish.

.EXAMPLE
  .\local-net-pair.ps1 -HostDir D:\SHC_Instances\K7 -GuestDir D:\SHC_Instances\K9 `
      -OutDir D:\runs\1 -Map "2v2 KI-Turnier Fertility.map" -Ai 0
#>
param(
    [Parameter(Mandatory = $true)][string]$HostDir,
    [Parameter(Mandatory = $true)][string]$GuestDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Map = '', [string]$Ai = '', [int]$Ticks = 24000, [int]$Speed = 90, [int]$LatencyMs = 0, [int]$PeaceMinutes = -1, [int]$Port = 29171,
    [switch]$NoCounterCheck, [int]$CounterCheckTicks = 2000,
    [string[]]$Keep = @('000shcdese', 'APIShared_Serp', 'TestStumm', 'TestkitMute'), [switch]$AllPlugins,
    [string]$ExpectedBuild = '', [int]$TimeoutMinutes = 30,
    [string]$PluginDir = ''
)
$ErrorActionPreference = 'Stop'
$ExeName = 'Stronghold Crusader Definitive Edition.exe'
$copies = @(
    [pscustomobject]@{ Role = 'host'; Dir = $HostDir.TrimEnd('\', '/') },
    [pscustomobject]@{ Role = 'guest'; Dir = $GuestDir.TrimEnd('\', '/') }
)
function Stop-WithError([string]$Text, [int]$Code) { [Console]::Error.WriteLine("local-net-pair: $Text"); exit $Code }

# Is this copy still ours? Also extends the booking.
function Test-Booking([string]$Dir) {
    $check = Join-Path (Split-Path -Parent $Dir) 'instance-check.ps1'
    if (-not (Test-Path -LiteralPath $check)) { return $true }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $check -Name (Split-Path -Leaf $Dir) | Out-Null
    return $LASTEXITCODE -eq 0
}
function Test-Running([string]$Dir) {
    $exe = Join-Path $Dir $ExeName
    foreach ($p in Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($ExeName)) -ErrorAction SilentlyContinue) {
        $path = $null; try { $path = $p.Path } catch { }
        if ($path -eq $exe) { return $true }
    }
    return $false
}
function Read-Shared([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    $fs = New-Object IO.FileStream($Path, 'Open', 'Read', 'ReadWrite, Delete')
    try { $sr = New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8); return $sr.ReadToEnd() } finally { $fs.Dispose() }
}
function Get-Checksums([string]$Dir) {
    $table = @{}
    foreach ($part in 'BepInEx\plugins', 'BepInEx\patchers', 'BepInEx\core') {
        $root = Join-Path $Dir $part
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($f in Get-ChildItem -LiteralPath $root -Recurse -File -Filter *.dll) {
            $table[$f.FullName.Substring($Dir.Length + 1)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
        }
    }
    return $table
}

# ---- checks ----
# Not a parameter default: Windows PowerShell leaves $PSScriptRoot empty there when started with -File.
if (-not $PluginDir) { $PluginDir = Join-Path $PSScriptRoot '..\..\build\LocalNetTest\bin\Release\net481' }
if ($copies[0].Dir -eq $copies[1].Dir) { Stop-WithError 'host and guest must be two different copies.' 2 }
$start = Join-Path $PSScriptRoot 'game-start.ps1'; $stop = Join-Path $PSScriptRoot 'game-stop.ps1'
foreach ($f in $start, $stop, (Join-Path $PluginDir 'LocalNetTest.dll')) { if (-not (Test-Path -LiteralPath $f)) { Stop-WithError "missing: $f" 2 } }
foreach ($c in $copies) {
    if (-not (Test-Path -LiteralPath (Join-Path $c.Dir 'instance.json'))) { Stop-WithError "$($c.Dir) is not a game copy (no instance.json)." 2 }
    if (Test-Running $c.Dir) { Stop-WithError "a game is already running in $($c.Dir)." 2 }
    if (-not (Test-Booking $c.Dir)) { Stop-WithError "$($c.Dir) is not booked for you." 2 }
    if (Test-Path -LiteralPath (Join-Path $c.Dir '_localnet_aside')) { Stop-WithError "$($c.Dir)\_localnet_aside is left over from an earlier run; put its folders back into BepInEx\plugins first." 2 }
}
if (Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue) { Stop-WithError "port $Port is in use; choose another one with -Port." 2 }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$finished = $false; $reason = ''
$oldVariable = $env:SHCDE_LOCALNET
try {
    # ---- same set of plugins in both copies ----
    foreach ($c in $copies) {
        $plugins = Join-Path $c.Dir 'BepInEx\plugins'
        if (-not $AllPlugins) {
            $aside = Join-Path $c.Dir '_localnet_aside'
            New-Item -ItemType Directory -Path $aside | Out-Null
            Get-ChildItem -LiteralPath $plugins | Where-Object { $_.Name -notin $Keep } | ForEach-Object { Move-Item -LiteralPath $_.FullName -Destination $aside }
        }
        $own = Join-Path $plugins 'LocalNetTest'
        New-Item -ItemType Directory -Force -Path $own | Out-Null
        Copy-Item -LiteralPath (Join-Path $PluginDir 'LocalNetTest.dll'), (Join-Path $PluginDir 'info.json') -Destination $own -Force
    }
    $a = Get-Checksums $copies[0].Dir; $b = Get-Checksums $copies[1].Dir
    $different = @(@($a.Keys) + @($b.Keys) | Sort-Object -Unique | Where-Object { $a[$_] -ne $b[$_] })
    if ($different.Count -gt 0) { throw "the copies do not have the same files: $($different -join ', ')" }
    "same $($a.Count) DLLs in both copies"

    # ---- start ----
    foreach ($c in $copies) {
        $env:SHCDE_LOCALNET = "role=$($c.Role);port=$Port;ticks=$Ticks;speed=$Speed;latency=$LatencyMs;peace=$PeaceMinutes;map=$Map;ai=$Ai;desync=$(if ($NoCounterCheck) { 0 } else { 1 });desyncticks=$CounterCheckTicks"
        $startArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $start, '-GameDir', $c.Dir, '-Windowed', '-Width', '1024', '-Height', '600', '-IsolateSettings', '-WaitForLog')
        if ($ExpectedBuild) { $startArgs += @('-ExpectedBuild', $ExpectedBuild) }
        & powershell.exe @startArgs
        if ($LASTEXITCODE -ne 0) { throw "start of $($c.Role) failed (exit code $LASTEXITCODE)" }
    }

    # ---- wait ----
    $end = (Get-Date).AddMinutes($TimeoutMinutes)
    while ($true) {
        Start-Sleep -Seconds 3
        $done = 0
        foreach ($c in $copies) {
            $text = Read-Shared (Join-Path $c.Dir 'BepInEx\LogOutput.log')
            if ($text -match '\[LocalNet\] \S+ \w+ FINISHED') { $done++ }
            elseif ($text -match 'LOBBY_LAUNCH_BLOCKED .*?operation=\w+: (?!Warte auf|Waiting for)([^;\r\n]+)') { $reason = "a mod blocks the multiplayer start in $($c.Role): $($Matches[1])" }
            elseif ($text -match '\[LocalNet\] inactive') { $reason = "plugin inactive in $($c.Role)" }
            elseif (-not (Test-Running $c.Dir)) { $reason = "the $($c.Role) game ended" }
        }
        if ($done -eq 2) { $finished = $true; break }
        if ($reason) { break }
        if ((Get-Date) -gt $end) { $reason = "timeout after $TimeoutMinutes minutes"; break }
    }
} catch { $reason = $_.Exception.Message }
finally {
    $env:SHCDE_LOCALNET = $oldVariable
    foreach ($c in $copies) {
        if (-not (Test-Booking $c.Dir)) { [Console]::Error.WriteLine("local-net-pair: $($c.Dir) is not booked for you any more, left as it is."); continue }
        if (Test-Running $c.Dir) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $stop -GameDir $c.Dir -TimeoutSeconds 20 -Force | Out-Null }
        # A killed game can take a while to disappear, and until then its files are locked.
        for ($i = 0; $i -lt 60 -and (Test-Running $c.Dir); $i++) { Start-Sleep -Seconds 1 }
        if (Test-Running $c.Dir) { [Console]::Error.WriteLine("local-net-pair: the game in $($c.Dir) could not be ended, plugins not put back."); continue }
        $log = Join-Path $c.Dir 'BepInEx\LogOutput.log'
        if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination (Join-Path $OutDir "$($c.Role).log") -Force }
        $plugins = Join-Path $c.Dir 'BepInEx\plugins'; $own = Join-Path $plugins 'LocalNetTest'; $aside = Join-Path $c.Dir '_localnet_aside'
        if (Test-Path -LiteralPath $own) { Remove-Item -LiteralPath $own -Recurse -Force }
        if (Test-Path -LiteralPath $aside) {
            Get-ChildItem -LiteralPath $aside | ForEach-Object { Move-Item -LiteralPath $_.FullName -Destination $plugins }
            Remove-Item -LiteralPath $aside
        }
    }
}

# ---- evaluation ----
$lines = @{ host = @(); guest = @() }
foreach ($c in $copies) {
    $file = Join-Path $OutDir "$($c.Role).log"
    if (Test-Path -LiteralPath $file) { $lines[$c.Role] = @([IO.File]::ReadAllLines($file) | Where-Object { $_ -match '\[LocalNet\] (.*)$' } | ForEach-Object { $_ -replace '^.*?\[LocalNet\] ', '' }) }
}
$n = 0   # the running number keeps the order of lines with the same time
$all = @(@($lines.host) + @($lines.guest) | ForEach-Object { [pscustomobject]@{ Time = $_.Substring(0, [Math]::Min(12, $_.Length)); N = $n++; Text = $_ } } | Sort-Object Time, N | ForEach-Object { $_.Text })
[IO.File]::WriteAllLines((Join-Path $OutDir 'merged.log'), [string[]]$all)

function Get-States($From) {
    $t = @{}
    foreach ($l in $From) { if ($l -match ' STATE tick=(\d+) (.*)$') { $t[[int]$Matches[1]] = $Matches[2] } }
    return $t
}
$hs = Get-States $lines.host; $gs = Get-States $lines.guest
$common = @($hs.Keys | Where-Object { $gs.ContainsKey($_) } | Sort-Object)
$main = @($common | Where-Object { $_ -le $Ticks })
$diffMain = @($main | Where-Object { $hs[$_] -ne $gs[$_] })
$diffLater = @($common | Where-Object { $_ -gt $Ticks -and $hs[$_] -ne $gs[$_] })
function Get-Number($From, [string]$Pattern) { foreach ($l in $From) { if ($l -match $Pattern) { return [int]$Matches[1] } }; return $null }
function Get-Count($From, [string]$Pattern) { return @($From | Where-Object { $_ -match $Pattern }).Count }
# Every player order is a chore: what one side sent in the main run, the other must have received.
$orderChores = [ordered]@{ '28' = 'build'; '34' = 'tax'; '38' = 'trade'; '31' = 'recruit'; '16' = 'formGroup'; '17' = 'move'; '36' = 'groupOrder' }
function Get-Chores($From, [string]$Direction) {
    $t = @{}
    foreach ($l in $From) { if ($l -match "CHORES main .*$Direction=\{([^}]*)\}") { foreach ($e in $Matches[1] -split ',') { $k, $v = $e -split ':'; $t[$k] = [int]$v }; break } }
    return $t
}
$hostSent = Get-Chores $lines.host 'sent'; $hostGot = Get-Chores $lines.host 'received'; $guestSent = Get-Chores $lines.guest 'sent'; $guestGot = Get-Chores $lines.guest 'received'
$orders = [ordered]@{}; $lost = 0
foreach ($k in $orderChores.Keys) {
    $orders[$orderChores[$k]] = "host $([int]$hostSent[$k]) -> guest $([int]$guestGot[$k]), guest $([int]$guestSent[$k]) -> host $([int]$hostGot[$k])"
    if ([int]$hostSent[$k] -ne [int]$guestGot[$k] -or [int]$guestSent[$k] -ne [int]$hostGot[$k]) { $lost++ }
}
$summary = [ordered]@{
    finished = $finished; reason = $reason; map = $Map; ticks = $Ticks; speed = $Speed; latencyMs = $LatencyMs
    comparedStates = $main.Count; firstTick = $(if ($main) { $main[0] }); lastTick = $(if ($main) { $main[-1] })
    differentStates = $diffMain.Count; firstDifferentTick = $(if ($diffMain) { $diffMain[0] })
    resyncsHost = Get-Number $lines.host 'RESULT main .*resyncs=(\d+)'; resyncsGuest = Get-Number $lines.guest 'RESULT main .*resyncs=(\d+)'
    orders = $orders; ordersGiven = Get-Count $all ' ORDER '; ordersSkipped = Get-Count $all ' ORDER_SKIPPED '
    counterCheckInjectedAt = Get-Number $lines.guest 'DIVERGE tick=(\d+)'
    counterCheckResyncsHost = Get-Number $lines.host 'RESULT counterCheck .*resyncs=(\d+)'; counterCheckResyncsGuest = Get-Number $lines.guest 'RESULT counterCheck .*resyncs=(\d+)'
    counterCheckDifferentTicks = $diffLater; lastCommonStateEqual = $(if ($common) { $hs[$common[-1]] -eq $gs[$common[-1]] })
    errors = @(@($lines.host) + @($lines.guest) | Where-Object { $_ -match ' ERROR ' })
}
$json = $summary | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText((Join-Path $OutDir 'summary.json'), $json)
$json
if (-not $finished) { exit 3 }
$clean = $main.Count -gt 0 -and $lost -eq 0 -and $diffMain.Count -eq 0 -and $summary.resyncsHost -eq 0 -and $summary.resyncsGuest -eq 0
$counter = $NoCounterCheck -or ($summary.counterCheckResyncsHost -gt 0 -and $summary.counterCheckResyncsGuest -gt 0)
if ($clean -and $counter) { exit 0 } else { exit 1 }
