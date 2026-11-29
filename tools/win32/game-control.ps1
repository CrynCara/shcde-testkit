<#
.SYNOPSIS
  Sends mouse/keyboard actions to the Stronghold Crusader DE window and takes screenshots.

.DESCRIPTION
  Finds the running game window, brings it to the foreground, then runs a
  semicolon-separated list of actions. All actions are validated before anything
  is sent to the game.

  Actions:
    click:x,y              left click
    drag:x1,y1,x2,y2       left button drag
    rdrag:x1,y1,x2,y2      right button drag
    wheel:x,y,n            mouse wheel at x,y; n > 0 scrolls up, n < 0 down (notches)
    key:NAME[,holdMs]      key press (ENTER ESC BACK TAB SPACE LEFT UP RIGHT DOWN
                           DELETE HOME END PAGEUP PAGEDOWN SHIFT CTRL ALT F1-F12, A-Z, 0-9)
    text:abc               types printable ASCII (no ';' - it separates actions)
    wait:ms                pause
    shot[:file.png]        screenshot of the game client area (default: -Out)

  Coordinate rule: if ALL values of an action contain a decimal point and lie
  within 0..1 (e.g. click:0.5,0.5), they are fractions of the game window client
  area. Otherwise they must be non-negative integers and are absolute pixels in
  the client area (0,0 = top-left of the game picture, physical pixels).
  Mixing both forms in one action is an error.

  Exit codes: 0 ok, 1 game not running / runtime failure, 2 invalid usage
  (unknown action, malformed or out-of-range coordinates).

.EXAMPLE
  .\game-control.ps1 -Actions "click:0.5,0.5;wait:500;key:ESC;shot" -Out menu.png
.EXAMPLE
  .\game-control.ps1 -SelfTest
#>
param(
    [string]$Actions = 'shot',
    [string]$Out = (Join-Path (Get-Location).Path 'game.png'),
    [string]$ProcessName = 'Stronghold Crusader Definitive Edition',
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'

function Write-Err([string]$Message) { [Console]::Error.WriteLine($Message) }

# ---- pure parsing (no Win32), covered by -SelfTest ----

$script:KeyMap = @{
    ENTER = 0x0D; ESC = 0x1B; BACK = 0x08; TAB = 0x09; SPACE = 0x20
    LEFT = 0x25; UP = 0x26; RIGHT = 0x27; DOWN = 0x28
    DELETE = 0x2E; HOME = 0x24; END = 0x23; PAGEUP = 0x21; PAGEDOWN = 0x22
    SHIFT = 0x10; CTRL = 0x11; ALT = 0x12
}
1..12 | ForEach-Object { $script:KeyMap["F$_"] = 0x6F + $_ }
$script:ExtendedKeys = @(0x25, 0x26, 0x27, 0x28, 0x2E, 0x24, 0x23, 0x21, 0x22)

# Returns @{ Relative = bool; Values = double[] }. Throws on malformed input.
function ConvertTo-GcCoords([string]$Text, [int]$Count) {
    $parts = @($Text.Split(','))
    if ($parts.Count -ne $Count) { throw "expected $Count comma-separated values, got '$Text'" }
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $allRelative = $true; $anyDecimal = $false
    $vals = New-Object 'double[]' $Count
    for ($i = 0; $i -lt $Count; $i++) {
        $p = $parts[$i].Trim()
        if ($p -notmatch '^\d+(\.\d+)?$') { throw "malformed coordinate '$p' in '$Text'" }
        $hasDot = $p.Contains('.')
        if ($hasDot) { $anyDecimal = $true }
        $v = [double]::Parse($p, $inv)
        if (-not $hasDot -or $v -gt 1.0) { $allRelative = $false }
        $vals[$i] = $v
    }
    if ($anyDecimal -and -not $allRelative) {
        throw "mixed or out-of-range coordinates in '$Text' (relative values need a decimal point and 0..1 for every value; absolute values must be integers)"
    }
    return @{ Relative = $allRelative; Values = $vals }
}

# Parses the whole action string into a list of hashtables. Throws on any error.
function ConvertTo-GcActions([string]$Spec) {
    $result = New-Object System.Collections.ArrayList
    foreach ($raw in $Spec.Split(';')) {
        $a = $raw.Trim()
        if ($a -eq '') { continue }
        $kv = $a.Split(':', 2)
        $name = $kv[0].Trim().ToLowerInvariant()
        $arg = if ($kv.Count -gt 1) { $kv[1] } else { '' }
        try {
            switch ($name) {
                'click' { $o = @{ Name = $name; Coords = (ConvertTo-GcCoords $arg 2) } }
                'drag'  { $o = @{ Name = $name; Coords = (ConvertTo-GcCoords $arg 4) } }
                'rdrag' { $o = @{ Name = $name; Coords = (ConvertTo-GcCoords $arg 4) } }
                'wheel' {
                    $p = @($arg.Split(','))
                    if ($p.Count -ne 3) { throw "wheel needs x,y,n" }
                    if ($p[2].Trim() -notmatch '^-?\d+$') { throw "wheel notches must be an integer, got '$($p[2])'" }
                    $o = @{ Name = $name; Coords = (ConvertTo-GcCoords ($p[0] + ',' + $p[1]) 2); Notches = [int]$p[2].Trim() }
                }
                'key' {
                    $p = @($arg.Split(','))
                    $k = $p[0].Trim().ToUpperInvariant()
                    $hold = 50
                    if ($p.Count -gt 2) { throw "key takes NAME[,holdMs]" }
                    if ($p.Count -eq 2) {
                        if ($p[1].Trim() -notmatch '^\d+$') { throw "holdMs must be a non-negative integer" }
                        $hold = [int]$p[1].Trim()
                    }
                    if ($script:KeyMap.ContainsKey($k)) { $vk = [int]$script:KeyMap[$k] }
                    elseif ($k -match '^[A-Z0-9]$') { $vk = [int][char]$k }
                    else { throw "unknown key '$k'" }
                    $o = @{ Name = $name; Vk = $vk; Hold = $hold }
                }
                'text' {
                    if ($arg -eq '') { throw "text needs a value" }
                    if ($arg -notmatch '^[\x20-\x7E]+$') { throw "text supports printable ASCII only" }
                    $o = @{ Name = $name; Text = $arg }
                }
                'wait' {
                    if ($arg.Trim() -notmatch '^\d+$') { throw "wait needs milliseconds (integer)" }
                    $o = @{ Name = $name; Ms = [int]$arg.Trim() }
                }
                'shot' { $o = @{ Name = $name; File = $arg.Trim() } }
                default { throw "unknown action '$name'" }
            }
        } catch {
            throw "action '$a': $($_.Exception.Message)"
        }
        [void]$result.Add($o)
    }
    if ($result.Count -eq 0) { throw "no actions given" }
    return , $result
}

# Maps parsed coordinates to absolute client pixels (relative: rounded fraction of the client area).
function Resolve-GcPoint($Coords, [int]$Offset, [int]$Width, [int]$Height) {
    $v = $Coords.Values
    $x = $v[$Offset]; $y = $v[$Offset + 1]
    if ($Coords.Relative) {
        $px = [int][Math]::Round($x * ($Width - 1)); $py = [int][Math]::Round($y * ($Height - 1))
    } else {
        $px = [int]$x; $py = [int]$y
        if ($px -ge $Width -or $py -ge $Height) { throw "point $px,$py is outside the client area ${Width}x${Height}" }
    }
    return @{ X = $px; Y = $py }
}

# Resolves a path against the PowerShell location (not [Environment]::CurrentDirectory).
function Resolve-GcPath([string]$Path) {
    return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
}

# Returns $null if VkKeyScan result is typable with plain/Shift, otherwise a reason string.
function Test-GcScan([int]$Scan) {
    if ($Scan -eq -1) { return 'cannot be typed on the current keyboard layout' }
    if ((($Scan -shr 8) -band 6) -ne 0) { return 'needs Ctrl/Alt (AltGr) on the current keyboard layout, which is not supported' }
    return $null
}

# Assigns an output file to every shot action: named files and -Out (with _2, _3, ... for later unnamed shots).
function Set-GcShotPaths($Plan, [string]$OutPath) {
    $n = 0
    foreach ($a in $Plan) {
        if ($a.Name -ne 'shot') { continue }
        if ($a.File) { $a.Path = Resolve-GcPath $a.File }
        else {
            $n++
            if ($n -eq 1) { $a.Path = $OutPath }
            else {
                $dir = [System.IO.Path]::GetDirectoryName($OutPath)
                $name = '{0}_{1}{2}' -f [System.IO.Path]::GetFileNameWithoutExtension($OutPath), $n, [System.IO.Path]::GetExtension($OutPath)
                $a.Path = Join-Path $dir $name
            }
        }
    }
}

if ($SelfTest) {
    $script:fail = 0
    function Check([string]$Label, [bool]$Cond) {
        if ($Cond) { Write-Output "ok   $Label" } else { Write-Output "FAIL $Label"; $script:fail++ }
    }
    function Throws([scriptblock]$Block) { try { & $Block | Out-Null; return $false } catch { return $true } }
    $c = ConvertTo-GcCoords '0.5,0.5' 2
    Check 'relative 0.5,0.5' ($c.Relative -and $c.Values[0] -eq 0.5)
    $c = ConvertTo-GcCoords '1.0,0.0' 2
    Check 'relative 1.0,0.0' $c.Relative
    $c = ConvertTo-GcCoords '100,200' 2
    Check 'absolute 100,200' (-not $c.Relative -and $c.Values[1] -eq 200)
    $c = ConvertTo-GcCoords '1,1' 2
    Check 'integer 1,1 is absolute' (-not $c.Relative)
    Check 'mixed 0.5,300 rejected' (Throws { ConvertTo-GcCoords '0.5,300' 2 })
    Check 'decimal >1 rejected 1.5,0.5' (Throws { ConvertTo-GcCoords '1.5,0.5' 2 })
    Check 'negative rejected' (Throws { ConvertTo-GcCoords '-1,5' 2 })
    Check 'wrong count rejected' (Throws { ConvertTo-GcCoords '1,2,3' 2 })
    Check 'garbage rejected' (Throws { ConvertTo-GcCoords 'a,b' 2 })
    $p = Resolve-GcPoint (ConvertTo-GcCoords '0.5,0.5' 2) 0 1001 501
    Check 'resolve relative -> 500,250' ($p.X -eq 500 -and $p.Y -eq 250)
    $p = Resolve-GcPoint (ConvertTo-GcCoords '10,20' 2) 0 1920 1080
    Check 'resolve absolute' ($p.X -eq 10 -and $p.Y -eq 20)
    Check 'absolute out of range rejected' (Throws { Resolve-GcPoint (ConvertTo-GcCoords '5000,5' 2) 0 1920 1080 })
    $l = ConvertTo-GcActions 'click:0.5,0.5; wait:100;key:esc;text:ab_1;wheel:0.5,0.5,-3;drag:1,2,3,4;rdrag:0.1,0.1,0.9,0.9;shot'
    Check 'full action list parses (8 actions)' ($l.Count -eq 8)
    Check 'unknown action rejected' (Throws { ConvertTo-GcActions 'jump:1,2' })
    Check 'unknown key rejected' (Throws { ConvertTo-GcActions 'key:BOGUS' })
    Check 'malformed click rejected' (Throws { ConvertTo-GcActions 'click:abc' })
    Check 'empty rejected' (Throws { ConvertTo-GcActions ' ; ' })
    Check 'scan plain/shift ok' (($null -eq (Test-GcScan 0x0041)) -and ($null -eq (Test-GcScan 0x0141)))
    Check 'scan AltGr (ctrl+alt = 6) rejected' ($null -ne (Test-GcScan 0x0651))
    Check 'scan alt only (4) rejected' ($null -ne (Test-GcScan 0x0441))
    Check 'scan -1 rejected' ($null -ne (Test-GcScan -1))
    $abs = Resolve-GcPath 'menu.png'
    Check 'relative path resolves to PS location' ($abs -eq (Join-Path (Get-Location).Path 'menu.png'))
    $pl = ConvertTo-GcActions 'shot;shot;shot:x.png;shot'
    Set-GcShotPaths $pl (Resolve-GcPath 'menu.png')
    $names = @($pl | ForEach-Object { Split-Path -Leaf $_.Path })
    Check 'shot paths menu,menu_2,x,menu_3' (($names -join ',') -eq 'menu.png,menu_2.png,x.png,menu_3.png')
    if ($script:fail -gt 0) { Write-Err "$($script:fail) self-test(s) failed"; exit 1 }
    Write-Output 'self-test passed'
    exit 0
}

# ---- parse first: invalid input must never touch the game ----
try {
    $plan = ConvertTo-GcActions $Actions
    $Out = Resolve-GcPath $Out
    Set-GcShotPaths $plan $Out   # all output paths are fixed before any input is sent
} catch { Write-Err "game-control: $($_.Exception.Message)"; exit 2 }

# ---- Win32 ----
if (-not ('ShcTestkit.Win32' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Runtime.InteropServices;
namespace ShcTestkit {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  public static class Win32 {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte sc, uint f, UIntPtr e);
    [DllImport("user32.dll")] public static extern short VkKeyScan(char ch);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int v);
  }
}
"@
}
Add-Type -AssemblyName System.Drawing

# DPI awareness must be set before any measurement. 2 = per-monitor aware.
try { [void][ShcTestkit.Win32]::SetProcessDpiAwareness(2) } catch { }
[void][ShcTestkit.Win32]::SetProcessDPIAware()

# Validate typed characters against the current layout before any input is sent.
foreach ($a in $plan) {
    if ($a.Name -ne 'text') { continue }
    foreach ($ch in $a.Text.ToCharArray()) {
        $why = Test-GcScan ([int][ShcTestkit.Win32]::VkKeyScan($ch))
        if ($why) { Write-Err "game-control: character '$ch' in text action $why."; exit 2 }
    }
}

$proc = Get-Process | Where-Object { $_.ProcessName -like $ProcessName -and $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
if (-not $proc) {
    Write-Err "game-control: no running game window found (process name pattern '$ProcessName'). Start the game yourself first; this tool never launches it."
    exit 1
}
$hwnd = $proc.MainWindowHandle

function Get-ClientBox {
    $r = New-Object ShcTestkit.RECT
    [void][ShcTestkit.Win32]::GetClientRect($hwnd, [ref]$r)
    $pt = New-Object ShcTestkit.POINT
    [void][ShcTestkit.Win32]::ClientToScreen($hwnd, [ref]$pt)
    return @{ Left = $pt.X; Top = $pt.Y; Width = $r.Right - $r.Left; Height = $r.Bottom - $r.Top }
}

if ([ShcTestkit.Win32]::IsIconic($hwnd)) { [void][ShcTestkit.Win32]::ShowWindow($hwnd, 9) }
[void][ShcTestkit.Win32]::SetForegroundWindow($hwnd)
Start-Sleep -Milliseconds 1000

$box = Get-ClientBox
if ($box.Width -le 0 -or $box.Height -le 0) {
    Write-Err "game-control: game window has an empty client area (minimized or not ready)."
    exit 1
}

# Resolve every point against the current client area before sending anything.
try {
    foreach ($a in $plan) {
        if ($a.Coords) {
            $a.P1 = Resolve-GcPoint $a.Coords 0 $box.Width $box.Height
            if ($a.Coords.Values.Count -eq 4) { $a.P2 = Resolve-GcPoint $a.Coords 2 $box.Width $box.Height }
        }
    }
} catch { Write-Err "game-control: $($_.Exception.Message)"; exit 2 }

function Move-Cursor($P) { [void][ShcTestkit.Win32]::SetCursorPos($box.Left + $P.X, $box.Top + $P.Y) }
function Send-Mouse([uint32]$Flags, [uint32]$Data = 0) { [ShcTestkit.Win32]::mouse_event($Flags, 0, 0, $Data, [UIntPtr]::Zero) }
function Send-Key([byte]$Vk, [bool]$Down) {
    $f = 0
    if ($script:ExtendedKeys -contains [int]$Vk) { $f = $f -bor 1 }
    if (-not $Down) { $f = $f -bor 2 }
    [ShcTestkit.Win32]::keybd_event($Vk, 0, [uint32]$f, [UIntPtr]::Zero)
}

function Invoke-Drag($A, [uint32]$Down, [uint32]$Up, [int]$Steps) {
    Move-Cursor $A.P1; Start-Sleep -Milliseconds 150
    Send-Mouse $Down; Start-Sleep -Milliseconds 150
    for ($s = 1; $s -le $Steps; $s++) {
        $x = $A.P1.X + ($A.P2.X - $A.P1.X) * $s / $Steps
        $y = $A.P1.Y + ($A.P2.Y - $A.P1.Y) * $s / $Steps
        Move-Cursor @{ X = [int]$x; Y = [int]$y }; Start-Sleep -Milliseconds 60
    }
    Start-Sleep -Milliseconds 150
    Send-Mouse $Up; Start-Sleep -Milliseconds 400
}

# Captures the client area, scales to at most 1920 px width (aspect kept), saves PNG.
function Save-Shot([string]$File) {
    $b = Get-ClientBox
    $w = [Math]::Min($b.Width, 1920); $h = [int][Math]::Round($b.Height * $w / $b.Width)
    $dir = Split-Path -Parent $File
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
    $bmp = $null; $g = $null; $scaled = $null
    try {
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
        $scaled = New-Object System.Drawing.Bitmap $bmp, $w, $h
        $scaled.Save($File, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        if ($g) { $g.Dispose() }; if ($bmp) { $bmp.Dispose() }; if ($scaled) { $scaled.Dispose() }
    }
    Write-Output ("shot: {0} ({1}x{2}, client area {3}x{4})" -f $File, $w, $h, $b.Width, $b.Height)
}

try {
    foreach ($a in $plan) {
        switch ($a.Name) {
            'click' {
                Move-Cursor $a.P1; Start-Sleep -Milliseconds 150
                Send-Mouse 2; Start-Sleep -Milliseconds 60; Send-Mouse 4; Start-Sleep -Milliseconds 400
            }
            'drag'  { Invoke-Drag $a 2 4 10 }
            'rdrag' { Invoke-Drag $a 8 16 15 }
            'wheel' {
                Move-Cursor $a.P1; Start-Sleep -Milliseconds 100
                $n = $a.Notches
                $d = if ($n -ge 0) { [uint32]120 } else { [uint32]([int64]4294967296 - 120) }
                for ($i = 0; $i -lt [Math]::Abs($n); $i++) { Send-Mouse 0x0800 $d; Start-Sleep -Milliseconds 60 }
            }
            'key' {
                Send-Key ([byte]$a.Vk) $true; Start-Sleep -Milliseconds $a.Hold
                Send-Key ([byte]$a.Vk) $false; Start-Sleep -Milliseconds 200
            }
            'text' {
                foreach ($ch in $a.Text.ToCharArray()) {
                    $scan = [ShcTestkit.Win32]::VkKeyScan($ch)
                    $vk = [byte]($scan -band 0xFF); $shift = (($scan -shr 8) -band 1) -eq 1
                    if ($shift) { Send-Key 0x10 $true }
                    Send-Key $vk $true; Send-Key $vk $false
                    if ($shift) { Send-Key 0x10 $false }
                    Start-Sleep -Milliseconds 80
                }
            }
            'wait' { Start-Sleep -Milliseconds $a.Ms }
            'shot' {
                Save-Shot $a.Path
            }
        }
    }
} catch {
    Write-Err "game-control: $($_.Exception.Message)"
    exit 1
}
exit 0
