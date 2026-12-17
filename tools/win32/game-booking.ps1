<#
.SYNOPSIS
  Booking list for game instances, so several testers (people, scripts or agent sessions) share a fixed set of
  instances without getting in each other's way.

.DESCRIPTION
  Works on the instances made by game-instance.ps1 (folders with instance.json) under -InstancesRoot.
  One file per booked instance lives in <InstancesRoot>\_booking\; BOOKINGS.txt in -InstancesRoot shows the state.

  -Action List     prints all instances: booked (by whom, since when, purpose, game running), free, or UNCLEAR
                   (game running but nobody booked it).
  -Action Take     books -Count free instances (or the one named by -Name) for -Owner. Instances this owner had last
                   are preferred. An instance that someone else had before is refreshed from its source folder first
                   (see "Refresh"), so no test leftovers of the previous owner act on the new test.
  -Action Release  frees the owner's instances (all, or the one named by -Name). Refused while its game still runs.
  -Action Check    for instance-check.ps1 / game-start.ps1: exit 0 only if -Name is booked by this owner; it also
                   renews the booking ("last used" = now).

  10-minute rule: a booking whose game is not running and that was not used (Take/Check) for -ExpireMinutes
  (default 10) counts as free again. Forgotten bookings so free themselves; a tester who pauses on purpose calls
  -Action Check again. While its game runs, a booking never expires.

  Memory check on Take: free RAM must be at least -MinFreeGB + -ReserveGB for every further instance taken now and
  for every booked instance whose game is not running yet (it will start soon). Otherwise exit 4; wait instead of
  forcing it.

  Owner: -Owner is the display name. -Session (default: the environment variable CLAUDE_CODE_HOST_SESSION_ID, if set)
  identifies the owner more strictly; bookings made with a session require that session for Check and Release.

  Refresh (on Take of an instance last used by someone else, unless -NoRefresh): BepInEx\plugins, config, patchers and
  core are mirrored from the instance's source folder (instance.json "source"; the window patcher is kept), the
  Script Extender folders CustomLords/ExtendedLords from the source's LocalLow folder to the instance's, then every
  config file matching -DisableConfig gets "Enabled = true" switched to "Enabled = false" (test automation off).
  -ExcludePattern names files/folders never touched by the refresh (robocopy /XF and /XD wildcards).

  Start the game only through game-start.ps1: put an instance-check.ps1 next to the instances that calls
  game-booking.ps1 -Action Check with the caller's identity (example below), then an instance that is not booked by you refuses to
  start. End it only with game-stop.ps1 -GameDir (never by process name: that closes everyone's games).

  Exit codes: 0 ok, 2 wrong call / list locked, 3 not enough free instances, 4 not enough memory,
  5 booked by someone else, 6 not booked, 7 game still running, 8 refresh failed or is still required.

.EXAMPLE
  .\game-booking.ps1 -InstancesRoot F:\SHC_Instances -Action Take -Owner "AI attack test" -Purpose "rusher"
  .\game-start.ps1 -GameDir F:\SHC_Instances\K1 -ExpectedBuild 24816905 -Windowed -WaitForLog
  .\game-stop.ps1 -GameDir F:\SHC_Instances\K1
  .\game-booking.ps1 -InstancesRoot F:\SHC_Instances -Action Release -Owner "AI attack test"

  instance-check.ps1 in F:\SHC_Instances (called by game-start.ps1 before every start of an instance):
    param([string]$Name)
    & "<path to>\game-booking.ps1" -InstancesRoot $PSScriptRoot -Action Check -Name $Name `
         -Owner $env:SHCDE_TESTKIT_BOOKING_OWNER
    exit $LASTEXITCODE
#>
param(
    [ValidateSet('List', 'Take', 'Release', 'Check')][string]$Action = 'List',
    [string]$InstancesRoot,
    [string]$Owner,
    [string]$Purpose = '',
    [string]$Name,
    [int]$Count = 1,
    [switch]$NoRefresh,
    [int]$MinFreeGB = 8,
    [int]$ReserveGB = 5,
    [int]$ExpireMinutes = 10,
    [string[]]$DisableConfig = @(),
    [string[]]$ExcludePattern = @(),
    [string]$ExeName = 'Stronghold Crusader Definitive Edition.exe',
    [string]$ProcessName = 'Stronghold Crusader Definitive Edition',
    [string]$Session = $(if ($env:CLAUDE_CODE_HOST_SESSION_ID) { $env:CLAUDE_CODE_HOST_SESSION_ID } else { '' })
)
$ErrorActionPreference = 'Stop'
if (-not $InstancesRoot) { [Console]::Error.WriteLine('game-booking: -InstancesRoot is required.'); exit 2 }
$Root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstancesRoot).TrimEnd('\', '/')
$Dir = Join-Path $Root '_booking'
$LocalLow = Join-Path $env:USERPROFILE 'AppData\LocalLow\Firefly Studios'
$Utf8 = New-Object System.Text.UTF8Encoding($false)
$script:code = 0

function Fail([string]$t, [int]$c) { [Console]::Error.WriteLine("game-booking: $t"); $script:code = $c }
function Instances {
    Get-ChildItem -LiteralPath $Root -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'instance.json') } |
        Sort-Object { $n = $_.Name -replace '\D', ''; if ($n) { [int]$n } else { 0 } }, Name | ForEach-Object { $_.Name }
}
function ReadJson([string]$n, [string]$ext = 'json') { $f = Join-Path $Dir "$n.$ext"; if (Test-Path -LiteralPath $f) { try { [IO.File]::ReadAllText($f, $Utf8) | ConvertFrom-Json } catch { $null } } }
function WriteJson([string]$n, $o, [string]$ext = 'json') { [IO.File]::WriteAllText((Join-Path $Dir "$n.$ext"), ($o | ConvertTo-Json), $Utf8) }
$script:paths = $null
function Running([string]$n) {
    if ($null -eq $script:paths) { $script:paths = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Path } catch { } }) }
    return $script:paths -contains (Join-Path (Join-Path $Root $n) $ExeName)
}
function Expired($b, [string]$n) { return -not (Running $n) -and ((Get-Date) - [datetime]$b.lastUsed).TotalMinutes -gt $ExpireMinutes }
function Free([string]$n) { if (Running $n) { return $false }; $b = ReadJson $n; return ($null -eq $b) -or $b.refreshPending -or (Expired $b $n) }
function FreeRamGB { return (Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB }
function Mine($b) { if ($b.session) { return $b.session -eq $Session }; return $Owner -and ($b.owner -eq $Owner) }
function Overview {
    $z = @("Game instances, $(Get-Date -Format 'yyyy-MM-dd HH:mm') - free memory: $([math]::Round((FreeRamGB), 1)) GB - unused bookings expire after $ExpireMinutes min", '')
    foreach ($n in Instances) {
        $b = ReadJson $n; $r = Running $n
        if ($b -and $b.refreshPending) { $z += "$n  REFRESH REQUIRED (last attempt: $($b.owner))" }
        elseif ($b -and -not (Expired $b $n)) { $z += "$n  BOOKED  $($b.owner)  since $(([datetime]$b.since).ToString('MM-dd HH:mm'))$(if ($r) { '  [game running]' })  $($b.purpose)" }
        elseif ($r) { $z += "$n  UNCLEAR  game running, but nobody booked it" }
        else { $v = ReadJson $n 'last'; $z += "$n  free$(if ($v) { "    (last: $($v.owner))" })" }
    }
    return $z
}
function Mirror([string]$from, [string]$to, [string[]]$xf) {
    $a = @($from, $to, '/MIR', '/J', '/R:2', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    $x = @($xf) + @($ExcludePattern) | Where-Object { $_ }
    if ($x.Count) { $a += '/XF'; $a += $x }
    if ($ExcludePattern.Count) { $a += '/XD'; $a += $ExcludePattern }
    & robocopy.exe @a | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy $from reports $LASTEXITCODE" }
}
# Bring an instance back to the state of its source folder, so the previous owner's test leftovers do not act.
function Refresh([string]$n) {
    $k = Join-Path $Root $n
    if (Running $n) { throw "$n is running" }
    $info = [IO.File]::ReadAllText((Join-Path $k 'instance.json'), $Utf8) | ConvertFrom-Json
    if (-not $info.source -or -not (Test-Path -LiteralPath $info.source)) { throw "source folder of $n not found" }
    foreach ($t in 'plugins', 'config', 'patchers', 'core') {
        $s = Join-Path $info.source "BepInEx\$t"
        if (Test-Path -LiteralPath $s) { Mirror $s (Join-Path $k "BepInEx\$t") @('Testkit.InstanceWindow.*') }
    }
    $srcProduct = Split-Path -Leaf $info.source
    foreach ($t in 'CustomLords', 'ExtendedLords') {
        $s = Join-Path $LocalLow "$srcProduct\$t"
        if ($info.product -and (Test-Path -LiteralPath $s)) { Mirror $s (Join-Path $LocalLow "$($info.product)\$t") @() }
    }
    # instance-own APIShared settings (game-start.ps1 -IsolateSettings) belong to the previous owner
    $settings = Join-Path $k '_profile\APIShared'
    if (Test-Path -LiteralPath $settings) { Remove-Item -LiteralPath $settings -Recurse -Force }
    $cfg = Join-Path $k 'BepInEx\config'
    foreach ($m in $DisableConfig) {
        foreach ($f in Get-ChildItem -LiteralPath $cfg -Filter $m -ErrorAction SilentlyContinue) {
            $t = [IO.File]::ReadAllText($f.FullName, $Utf8)
            [IO.File]::WriteAllText($f.FullName, ($t -replace '(?m)^Enabled = true', 'Enabled = false'), $Utf8)
        }
    }
    $global:LASTEXITCODE = 0
}

if (-not (Test-Path -LiteralPath $Root)) { Fail "folder missing: $Root" 2; exit 2 }
if (-not (Test-Path -LiteralPath $Dir)) { New-Item -ItemType Directory -Path $Dir | Out-Null }
if ($Name -and (Instances) -notcontains $Name) { Fail "no instance '$Name'. There are: $((Instances) -join ', ')" 2; exit 2 }
$mutex = New-Object System.Threading.Mutex($false, 'Global\SHCDE_Testkit_Booking')
$have = $false
try {
    try { $have = $mutex.WaitOne(60000) } catch [System.Threading.AbandonedMutexException] { $have = $true }
    if (-not $have) { Fail 'the list is locked, try again in a moment.' 2; exit 2 }
    $now = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss')
    switch ($Action) {
        'Take' {
            if (-not $Owner) { Fail '-Owner is missing.' 2; break }
            $cand = if ($Name) { @($Name) } else { @(Instances) }
            # instances this owner had last first (no refresh needed)
            $pick = @($cand | Where-Object { Free $_ } | Sort-Object { $v = ReadJson $_ 'last'; if ($v -and (Mine $v)) { 0 } else { 1 } }, { $d = $_ -replace '\D', ''; if ($d) { [int]$d } else { 0 } }, { $_ })
            if ($pick.Count -lt $Count) { Fail "only $($pick.Count) of $Count instances free. Wait; do not make another instance." 3; break }
            $idle = @(Instances | Where-Object { $b = ReadJson $_; $b -and -not $b.refreshPending -and -not (Running $_) -and -not (Expired $b $_) }).Count
            $need = $MinFreeGB + $ReserveGB * ($Count - 1) + $ReserveGB * $idle
            if ((FreeRamGB) -lt $need) { Fail ("not enough memory: {0:N1} GB free, {1} GB needed ({2} booked instances without a running game counted)." -f (FreeRamGB), $need, $idle) 4; break }
            foreach ($n in $pick[0..($Count - 1)]) {
                $v = ReadJson $n 'last'; $old = ReadJson $n; if ($old) { $v = $old }
                $dirty = $v -and $v.refreshPending
                $needsRefresh = $dirty -or (-not $NoRefresh -and -not ($v -and (Mine $v)))
                $booking = [ordered]@{ instance = $n; owner = $Owner; session = $Session; purpose = $Purpose; since = $now; lastUsed = $now }
                if ($needsRefresh) {
                    # Persist the pending state before mirroring. The booking lock prevents another Take
                    # from using the instance until the refresh finishes or this process exits.
                    $booking.refreshPending = $true
                    WriteJson $n $booking
                    try { Refresh $n }
                    catch { Fail "${n}: refresh failed ($($_.Exception.Message))" 8; continue }
                    $booking.Remove('refreshPending')
                    $booking.lastUsed = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss')
                    WriteJson $n $booking
                    "$n booked and refreshed from its source: $Root\$n"
                } else {
                    WriteJson $n $booking
                    "$n booked, content unchanged: $Root\$n"
                }
            }
        }
        'Release' {
            $target = if ($Name) { @($Name) } else { @(Instances | Where-Object { $b = ReadJson $_; $b -and (Mine $b) }) }
            foreach ($n in $target) {
                $b = ReadJson $n
                if (-not $b) { "$n was not booked."; continue }
                if (-not (Mine $b)) { Fail "$n is booked by '$($b.owner)'." 5; continue }
                if (Running $n) { Fail "a game still runs in $n. First: game-stop.ps1 -GameDir $Root\$n" 7; continue }
                WriteJson $n $b 'last'
                Remove-Item -LiteralPath (Join-Path $Dir "$n.json")
                "$n is free again."
            }
        }
        'Check' {
            if (-not $Name) { Fail '-Name is missing.' 2; break }
            if (-not ($Owner -or $Session)) { Fail 'Check requires -Owner or -Session.' 2; break }
            $b = ReadJson $Name
            if ($b -and $b.refreshPending) { Fail "$Name must be refreshed before it can start. Retry Take." 8; break }
            if (-not $b -or (Expired $b $Name)) { Fail "$Name is not booked. First: game-booking.ps1 -Action Take -Owner <name> -Name $Name" 6; break }
            if (-not (Mine $b)) { Fail "$Name is booked by '$($b.owner)'. Take a free one." 5; break }
            $b.lastUsed = $now; WriteJson $Name $b
        }
    }
    [IO.File]::WriteAllText((Join-Path $Root 'BOOKINGS.txt'), ((Overview) -join "`r`n") + "`r`n", $Utf8)
} finally { if ($have) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
if ($Action -eq 'List') { Overview }
exit $script:code
