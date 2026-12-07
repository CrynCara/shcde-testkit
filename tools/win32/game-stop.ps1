<#
.SYNOPSIS
  Ends the running Stronghold Crusader DE: graceful close first, kill only with -Force.

.DESCRIPTION
  With -GameDir only the game started from that folder is ended (use this when several instances run, see
  game-instance.ps1). Without -GameDir and more than one matching process the tool refuses (exit 1) unless
  -All is given, so ending one test run never closes other games by accident.

  Finds the game process by its exact name (default 'Stronghold Crusader Definitive Edition', case-insensitive;
  wildcards only when you pass them in -ProcessName), lists the matched process name(s) and PID(s), calls
  CloseMainWindow() (the same as the window's close button) and waits up to -TimeoutSeconds for the process to
  exit. A graceful exit lets mods write their end-of-run output (for example the Observer's mission_end). With
  -Force a game that did not exit in time is killed (Stop-Process); BepInEx logs and observer files may then be
  incomplete. In a running mission the game may first show its own quit confirmation; that is not answered by
  this tool.

  If the process cannot be inspected or closed (for example it runs elevated and this shell does not), a clear
  message is printed and the exit code is 1.

  Exit codes: 0 no game running (nothing to do) or game ended, 1 game still running (no -Force) or could
  not be ended / inspected, 2 invalid usage.

.EXAMPLE
  .\game-stop.ps1
.EXAMPLE
  .\game-stop.ps1 -TimeoutSeconds 30 -Force
.EXAMPLE
  .\game-stop.ps1 -GameDir F:\SHC_Instances\K2 -Force
#>
param(
    [string]$ProcessName = 'Stronghold Crusader Definitive Edition',
    [int]$TimeoutSeconds = 60,
    [switch]$Force,
    [string]$GameDir,
    [switch]$All
)

$ErrorActionPreference = 'Stop'
function Write-Err([string]$Message) { [Console]::Error.WriteLine($Message) }

if ($TimeoutSeconds -lt 1) { Write-Err 'game-stop: -TimeoutSeconds must be >= 1.'; exit 2 }

$elevatedHint = 'If the game runs elevated (as administrator), run this tool from an elevated PowerShell too.'

$procs = @(Get-Process | Where-Object { $_.ProcessName -like $ProcessName })
if ($GameDir) {
    $dir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($GameDir).TrimEnd('\', '/') + '\'
    $mine = @()
    foreach ($p in $procs) {
        $pp = $null
        try { $pp = $p.Path } catch { }
        if (-not $pp) {
            $gone = $false
            try { $p.Refresh(); $gone = $p.HasExited } catch { $gone = $true }   # a process that is exiting has no path
            if ($gone) { continue }
            Write-Err "game-stop: cannot read the path of PID $($p.Id). $elevatedHint"; exit 1
        }
        if ($pp.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase)) { $mine += $p }
    }
    $procs = $mine
}
if ($procs.Count -eq 0) {
    Write-Output "no game process found (name '$ProcessName'$(if ($GameDir) { ", folder '$GameDir'" })); nothing to do."
    exit 0
}
if ($procs.Count -gt 1 -and -not $GameDir -and -not $All) {
    Write-Err ("game-stop: $($procs.Count) game processes are running (" + (($procs | ForEach-Object { "PID $($_.Id)" }) -join ', ') + "). Use -GameDir to end one of them, or -All to end all.")
    exit 1
}

Write-Output ('matched: ' + (($procs | ForEach-Object { "'$($_.ProcessName)' (PID $($_.Id))" }) -join ', '))

foreach ($p in $procs) {
    Write-Output "closing: PID $($p.Id)"
    try { [void]$p.CloseMainWindow() } catch {
        Write-Err "game-stop: could not close PID $($p.Id): $($_.Exception.Message). $elevatedHint"
        exit 1
    }
}

# Returns the processes that are still running; exits with a readable error when a process cannot be inspected.
function Get-StillRunning($List) {
    $left = @()
    foreach ($p in $List) {
        try { if (-not $p.HasExited) { $left += $p } } catch {
            Write-Err "game-stop: cannot check whether PID $($p.Id) has exited: $($_.Exception.Message). $elevatedHint"
            exit 1
        }
    }
    return , $left
}

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ((Get-Date) -lt $deadline) {
    if ((Get-StillRunning $procs).Count -eq 0) { Write-Output 'game ended (graceful close).'; exit 0 }
    Start-Sleep -Milliseconds 500
}

$left = Get-StillRunning $procs
if ($left.Count -eq 0) { Write-Output 'game ended (graceful close).'; exit 0 }
if (-not $Force) {
    Write-Err "game-stop: the game is still running after $TimeoutSeconds s; use -Force to kill it."
    exit 1
}
foreach ($p in $left) {
    try { Stop-Process -Id $p.Id -Force } catch {
        Write-Err "game-stop: could not kill PID $($p.Id): $($_.Exception.Message). $elevatedHint"
        exit 1
    }
}
Write-Output 'WARNING: the game was killed. BepInEx logs and observer files may be incomplete.'
exit 0
