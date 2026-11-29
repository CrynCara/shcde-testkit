<#
.SYNOPSIS
  Keeps the Stronghold Crusader DE window in the foreground and takes periodic screenshots.

.DESCRIPTION
  The game pauses when it loses focus, so unattended test runs need the window
  in front. This script checks every -PollSeconds, restores/refocuses the window
  when needed, saves a screenshot of the game client area every
  -IntervalMinutes into -OutDir (PNG, max 1920 px wide), and stops after
  -MaxMinutes or once the game process/window has been gone continuously for
  -GraceSeconds (default 15; short window-less moments, e.g. while loading, are tolerated).

  It never starts the game and never sends input to it.

  Exit codes: 0 finished (time limit reached or game ended), 1 game not running
  at start, 2 invalid parameters.

.EXAMPLE
  .\keep-running.ps1 -MaxMinutes 30 -IntervalMinutes 2 -OutDir .\shots
#>
param(
    [int]$MaxMinutes = 60,
    [double]$IntervalMinutes = 2,
    [int]$PollSeconds = 3,
    [string]$OutDir = (Join-Path (Get-Location).Path 'keep-running-shots'),
    [string]$ProcessName = 'Stronghold Crusader Definitive Edition',
    [int]$GraceSeconds = 15
)

$ErrorActionPreference = 'Stop'
function Write-Err([string]$Message) { [Console]::Error.WriteLine($Message) }

if ($MaxMinutes -lt 1 -or $IntervalMinutes -le 0 -or $PollSeconds -lt 1 -or $GraceSeconds -lt 0) {
    Write-Err 'keep-running: MaxMinutes must be >= 1, IntervalMinutes > 0, PollSeconds >= 1, GraceSeconds >= 0.'
    exit 2
}
# Resolve against the PowerShell location (System.Drawing would use [Environment]::CurrentDirectory).
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)

if (-not ('ShcTestkit.KeepWin32' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Runtime.InteropServices;
namespace ShcTestkit {
  [StructLayout(LayoutKind.Sequential)] public struct KRECT { public int Left, Top, Right, Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct KPOINT { public int X, Y; }
  public static class KeepWin32 {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out KRECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref KPOINT p);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int v);
  }
}
"@
}
Add-Type -AssemblyName System.Drawing

# DPI awareness must be set before any measurement. 2 = per-monitor aware.
try { [void][ShcTestkit.KeepWin32]::SetProcessDpiAwareness(2) } catch { }
[void][ShcTestkit.KeepWin32]::SetProcessDPIAware()

function Get-GameProcess {
    Get-Process | Where-Object { $_.ProcessName -like $ProcessName -and $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
}

function Save-ClientShot([IntPtr]$Hwnd, [string]$File) {
    $r = New-Object ShcTestkit.KRECT
    [void][ShcTestkit.KeepWin32]::GetClientRect($Hwnd, [ref]$r)
    $pt = New-Object ShcTestkit.KPOINT
    [void][ShcTestkit.KeepWin32]::ClientToScreen($Hwnd, [ref]$pt)
    $cw = $r.Right - $r.Left; $ch = $r.Bottom - $r.Top
    if ($cw -le 0 -or $ch -le 0) { return $false }
    $w = [Math]::Min($cw, 1920); $h = [int][Math]::Round($ch * $w / $cw)
    $bmp = $null; $g = $null; $scaled = $null
    try {
        $bmp = New-Object System.Drawing.Bitmap $cw, $ch
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($pt.X, $pt.Y, 0, 0, $bmp.Size)
        $scaled = New-Object System.Drawing.Bitmap $bmp, $w, $h
        $scaled.Save($File, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        if ($g) { $g.Dispose() }; if ($bmp) { $bmp.Dispose() }; if ($scaled) { $scaled.Dispose() }
    }
    return $true
}

if (-not (Get-GameProcess)) {
    Write-Err "keep-running: no running game window found (process name pattern '$ProcessName'). Start the game yourself first; this tool never launches it."
    exit 1
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$start = Get-Date
$end = $start.AddMinutes($MaxMinutes)
$next = $start   # first screenshot right away
$count = 0
$goneSince = $null
$reason = 'time limit reached'

while ((Get-Date) -lt $end) {
    $p = Get-GameProcess
    if (-not $p) {
        # process or window gone: only treat as "game ended" after a continuous grace period
        if (-not $goneSince) { $goneSince = Get-Date }
        if (((Get-Date) - $goneSince).TotalSeconds -ge $GraceSeconds) { $reason = 'game ended'; break }
        Start-Sleep -Seconds 1
        continue
    }
    $goneSince = $null
    $h = $p.MainWindowHandle
    if ([ShcTestkit.KeepWin32]::IsIconic($h)) { [void][ShcTestkit.KeepWin32]::ShowWindow($h, 9) }
    if ([ShcTestkit.KeepWin32]::GetForegroundWindow() -ne $h) { [void][ShcTestkit.KeepWin32]::SetForegroundWindow($h) }

    if ((Get-Date) -ge $next) {
        Start-Sleep -Milliseconds 300
        $count++
        $file = Join-Path $OutDir ('shot_{0:D3}.png' -f $count)
        try {
            if (Save-ClientShot $h $file) { Write-Output "shot: $file" } else { $count-- }
        } catch {
            $count--
            Write-Err "keep-running: screenshot failed: $($_.Exception.Message)"
        }
        $next = (Get-Date).AddMinutes($IntervalMinutes)
    }
    Start-Sleep -Seconds $PollSeconds
}

Write-Output ("done: {0}, {1} screenshot(s) in {2}" -f $reason, $count, $OutDir)
exit 0
