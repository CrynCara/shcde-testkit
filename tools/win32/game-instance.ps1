<#
.SYNOPSIS
  Creates an isolated copy ("instance") of Stronghold Crusader DE so several games can run at the same time.

.DESCRIPTION
  -Action New copies -SourceDir to <InstancesRoot>\<Name> and makes the copy independent of the original:
    1. boot.config: the line "single-instance=" is removed. With it, Unity refuses every second start
       ("Another instance is already running"). The original folder keeps the line.
    2. Product name: in <Data>\globalgamemanagers and <Data>\app.info the product name
       "Stronghold Crusader Definitive Edition" is replaced by a name of the same length ending in "_<Name>"
       (for example "Stronghold Crusader Definitive Edit_K1"). Unity derives the registry key
       (HKCU\Software\Firefly Studios\<product>) and the data folder (AppData\LocalLow\Firefly Studios\<product>:
       saves, settings, Script Extender CustomLords/ExtendedLords) from it, so each instance keeps its own.
    3. With -CopyUserData the original's registry key and LocalLow folder are copied to the instance's
       (without Player*.log and Vuplex.WebView), so the instance starts with the same settings and lords.
    4. With -WindowPatcher the given BepInEx preloader patcher (InstanceWindow.dll) is copied to
       BepInEx\patchers. Unity also names the window after the product; UU-ImGUI (Script Extender) looks the
       window up by the original title and fails without it (D3D11 error, no ImGui overlay).
    5. instance.json records name, product name, source folder and time. game-start.ps1 uses it to run its
       Steam manifest checks against the source folder.
  Files that are locked while the source game runs (session locks, Harmony cache) are skipped; they are
  recreated at start. LogOutput.log is not copied.

  -Action List prints the instances under -InstancesRoot.

  The source folder, its registry key and its LocalLow folder are only read. Nothing is ever deleted.

  Exit codes: 0 ok, 1 failed (nothing or a partial instance was created; see the message), 2 invalid usage.

.EXAMPLE
  .\game-instance.ps1 -Action New -SourceDir "C:\...\Stronghold Crusader Definitive Edition" -InstancesRoot F:\SHC_Instances -Name K2 -CopyUserData -WindowPatcher .\InstanceWindow.dll
.EXAMPLE
  .\game-instance.ps1 -Action List -InstancesRoot F:\SHC_Instances
.EXAMPLE
  .\game-instance.ps1 -SelfTest
#>
param(
    [ValidateSet('New', 'List')][string]$Action = 'List',
    [string]$SourceDir,
    [string]$InstancesRoot,
    [string]$Name,
    [switch]$CopyUserData,
    [string]$WindowPatcher,
    [string[]]$DisableConfig = @(),
    [string]$Company = 'Firefly Studios',
    [string]$Product = 'Stronghold Crusader Definitive Edition',
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
function Write-Err([string]$Message) { [Console]::Error.WriteLine($Message) }

# ---- pure logic, covered by -SelfTest ----

# Same-length product name ending in "_<Name>"; $null when the name does not fit.
function Get-InstanceProduct([string]$Product, [string]$Name) {
    if ($Name -notmatch '^[A-Za-z0-9]{1,8}$') { return $null }
    $keep = $Product.Length - $Name.Length - 1
    if ($keep -lt 8) { return $null }
    return $Product.Substring(0, $keep) + '_' + $Name
}

# boot.config lines without "single-instance=..."
function Remove-SingleInstance([string[]]$Lines) {
    return @($Lines | Where-Object { $_ -notmatch '^\s*single-instance\s*=' })
}

# Replaces exactly one occurrence of $Old by $New (same length) in $Bytes; returns the count found.
function Set-BytesOnce([byte[]]$Bytes, [byte[]]$Old, [byte[]]$New) {
    if ($Old.Length -ne $New.Length) { throw 'old and new must have the same length' }
    # Latin-1 maps every byte to one char, so string search is a fast exact byte search
    $l1 = [Text.Encoding]::GetEncoding(28591)
    $hay = $l1.GetString($Bytes); $needle = $l1.GetString($Old)
    $hits = New-Object System.Collections.ArrayList
    $i = $hay.IndexOf($needle, [StringComparison]::Ordinal)
    while ($i -ge 0) { [void]$hits.Add($i); $i = $hay.IndexOf($needle, $i + 1, [StringComparison]::Ordinal) }
    if ($hits.Count -eq 1) { [Array]::Copy($New, 0, $Bytes, $hits[0], $New.Length) }
    return $hits.Count
}

# Enabled = false in a BepInEx config text (all sections).
function Disable-ConfigText([string]$Text) {
    return [regex]::Replace($Text, '(?m)^(\s*Enabled\s*=).*$', '$1 false')
}

if ($SelfTest) {
    $script:fail = 0
    function Check([string]$Label, [bool]$Cond) { if ($Cond) { "ok   $Label" } else { "FAIL $Label"; $script:fail++ } }
    $p = 'Stronghold Crusader Definitive Edition'
    Check 'product: K1' ((Get-InstanceProduct $p 'K1') -eq 'Stronghold Crusader Definitive Edit_K1')
    Check 'product: same length' ((Get-InstanceProduct $p 'Test42').Length -eq $p.Length)
    Check 'product: invalid name' ($null -eq (Get-InstanceProduct $p 'K 1'))
    Check 'product: too long name' ($null -eq (Get-InstanceProduct $p 'ABCDEFGHI'))
    $bc = Remove-SingleInstance @('wait-for-native-debugger=0', 'single-instance=', 'gc-max-time-slice=3')
    Check 'boot.config: line removed' ($bc.Count -eq 2 -and ($bc -join '|') -notmatch 'single')
    $enc = [Text.Encoding]::ASCII
    $b = $enc.GetBytes("xxFirefly`nStronghold Crusader Definitive Editionyy")
    Check 'bytes: one hit replaced' ((Set-BytesOnce $b $enc.GetBytes($p) $enc.GetBytes((Get-InstanceProduct $p 'K1'))) -eq 1 -and $enc.GetString($b) -match 'Edit_K1yy$')
    $b2 = $enc.GetBytes("$p $p")
    Check 'bytes: two hits refused, unchanged' ((Set-BytesOnce $b2 $enc.GetBytes($p) $enc.GetBytes((Get-InstanceProduct $p 'K1'))) -eq 2 -and $enc.GetString($b2) -eq "$p $p")
    Check 'config: disabled' ((Disable-ConfigText "[General]`nEnabled = true`nSteps = a`n") -match 'Enabled = false' )
    if ($script:fail -gt 0) { Write-Err "$($script:fail) self-test(s) failed"; exit 1 }
    'self-test passed'; exit 0
}

if (-not $InstancesRoot) { Write-Err 'game-instance: -InstancesRoot is required.'; exit 2 }
$InstancesRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstancesRoot).TrimEnd('\', '/')

if ($Action -eq 'List') {
    if (-not (Test-Path -LiteralPath $InstancesRoot)) { "no instances (folder missing: $InstancesRoot)"; exit 0 }
    $found = 0
    foreach ($d in Get-ChildItem -LiteralPath $InstancesRoot -Directory) {
        $j = Join-Path $d.FullName 'instance.json'
        if (Test-Path -LiteralPath $j) {
            $info = Get-Content -LiteralPath $j -Raw | ConvertFrom-Json
            $exe = Join-Path $d.FullName 'Stronghold Crusader Definitive Edition.exe'
            $run = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $exe } catch { $false } })
            "{0,-8} {1} {2}" -f $info.name, $(if ($run.Count) { "running (PID $($run[0].Id))" } else { 'stopped' }), $d.FullName
            $found++
        }
    }
    if ($found -eq 0) { "no instances in $InstancesRoot" }
    exit 0
}

# ---- New ----
if (-not $SourceDir -or -not $Name) { Write-Err 'game-instance: -SourceDir and -Name are required for -Action New.'; exit 2 }
$SourceDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SourceDir).TrimEnd('\', '/')
$newProduct = Get-InstanceProduct $Product $Name
if (-not $newProduct) { Write-Err "game-instance: -Name must be 1-8 letters/digits: '$Name'."; exit 2 }
$target = Join-Path $InstancesRoot $Name
$dataName = "$Product`_Data"
if (-not (Test-Path -LiteralPath (Join-Path $SourceDir $dataName))) { Write-Err "game-instance: '$dataName' not found in $SourceDir."; exit 1 }
if (Test-Path -LiteralPath (Join-Path $SourceDir 'instance.json')) { Write-Err 'game-instance: the source is itself an instance; use the original game folder.'; exit 1 }
$limitFile = Join-Path $InstancesRoot 'instances-limit.txt'   # optional: a number, the most instances allowed here
if (Test-Path -LiteralPath $limitFile -PathType Leaf) {
    $limit = 0
    if ([int]::TryParse(([string](Get-Content -LiteralPath $limitFile -TotalCount 1)).Trim(), [ref]$limit)) {
        $have = @(Get-ChildItem -LiteralPath $InstancesRoot -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'instance.json') }).Count
        if ($have -ge $limit) { Write-Err "game-instance: $have of at most $limit instances exist in $InstancesRoot ($limitFile). Use a free one."; exit 1 }
    }
}
if (Test-Path -LiteralPath $target) { Write-Err "game-instance: $target already exists. This tool never overwrites or deletes; pick another name or remove it yourself."; exit 1 }
if ($WindowPatcher -and -not (Test-Path -LiteralPath $WindowPatcher -PathType Leaf)) { Write-Err "game-instance: -WindowPatcher not found: $WindowPatcher"; exit 1 }

Write-Output "copying $SourceDir -> $target"
& robocopy.exe $SourceDir $target /E /J /MT:16 /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XF LogOutput.log session.lock harmony_interop_cache.dat | Out-Null
if ($LASTEXITCODE -ge 16) { Write-Err "game-instance: robocopy failed (code $LASTEXITCODE)."; exit 1 }
# codes 8..15: some files were not copied (usually files locked by the running source game)
if ($LASTEXITCODE -ge 8) { Write-Output "warning: robocopy code $LASTEXITCODE (some locked files skipped)" }

$data = Join-Path $target $dataName
$bootPath = Join-Path $data 'boot.config'
if (Test-Path -LiteralPath $bootPath) {
    $lines = Remove-SingleInstance ([IO.File]::ReadAllLines($bootPath))
    [IO.File]::WriteAllLines($bootPath, $lines, (New-Object Text.UTF8Encoding $false))
    Write-Output 'boot.config: single-instance removed'
}
$enc = [Text.Encoding]::UTF8
foreach ($f in 'globalgamemanagers', 'app.info') {
    $path = Join-Path $data $f
    $bytes = [IO.File]::ReadAllBytes($path)
    $n = Set-BytesOnce $bytes $enc.GetBytes($Product) $enc.GetBytes($newProduct)
    if ($n -ne 1) { Write-Err "game-instance: '$Product' found $n times in $f (expected 1); instance left incomplete at $target."; exit 1 }
    [IO.File]::WriteAllBytes($path, $bytes)
    Write-Output "$f`: product name -> $newProduct"
}
if ($WindowPatcher) {
    $pd = Join-Path $target 'BepInEx\patchers'
    New-Item -ItemType Directory -Force -Path $pd | Out-Null
    Copy-Item -LiteralPath $WindowPatcher -Destination $pd
    Write-Output "window patcher installed: $(Split-Path -Leaf $WindowPatcher)"
}
foreach ($pattern in @($DisableConfig | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
    foreach ($cfg in Get-ChildItem -Path (Join-Path $target 'BepInEx\config') -Filter $pattern -ErrorAction SilentlyContinue) {
        [IO.File]::WriteAllText($cfg.FullName, (Disable-ConfigText ([IO.File]::ReadAllText($cfg.FullName))), (New-Object Text.UTF8Encoding $false))
        Write-Output "disabled: $($cfg.Name)"
    }
}
if ($CopyUserData) {
    $ll = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AppData\LocalLow'
    $src = Join-Path $ll "$Company\$Product"; $dst = Join-Path $ll "$Company\$newProduct"
    if (Test-Path -LiteralPath $dst) { Write-Output "LocalLow folder exists, left as is: $dst" }
    elseif (Test-Path -LiteralPath $src) {
        & robocopy.exe $src $dst /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XD Vuplex.WebView /XF Player.log Player-prev.log | Out-Null
        if ($LASTEXITCODE -ge 8) { Write-Err "game-instance: copying LocalLow failed (code $LASTEXITCODE)."; exit 1 }
        Write-Output "LocalLow copied -> $dst"
    }
    $srcKey = "HKCU\Software\$Company\$Product"; $dstKey = "HKCU\Software\$Company\$newProduct"
    if (Test-Path "Registry::$dstKey") { Write-Output "registry key exists, left as is: $dstKey" }
    elseif (Test-Path "Registry::$srcKey") {
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("game-instance-" + [Guid]::NewGuid() + '.reg')
        $r = Start-Process -FilePath reg.exe -ArgumentList @('export', "`"$srcKey`"", "`"$tmp`"", '/y') -Wait -NoNewWindow -PassThru
        if ($r.ExitCode -ne 0) { Write-Err "game-instance: reg export failed (code $($r.ExitCode))."; exit 1 }
        $t = [IO.File]::ReadAllText($tmp).Replace("[$srcKey".Replace('HKCU', 'HKEY_CURRENT_USER'), "[$dstKey".Replace('HKCU', 'HKEY_CURRENT_USER'))
        [IO.File]::WriteAllText($tmp, $t, [Text.Encoding]::Unicode)
        $r = Start-Process -FilePath reg.exe -ArgumentList @('import', "`"$tmp`"") -Wait -NoNewWindow -PassThru -RedirectStandardError ([IO.Path]::GetTempFileName())
        if ($r.ExitCode -ne 0) { Write-Err "game-instance: reg import failed (code $($r.ExitCode))."; exit 1 }
        Remove-Item -LiteralPath $tmp
        Write-Output "registry copied -> $dstKey"
    }
}
$info = [ordered]@{ name = $Name; product = $newProduct; source = $SourceDir; created = (Get-Date).ToString('s') }
[IO.File]::WriteAllText((Join-Path $target 'instance.json'), ($info | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
Write-Output "instance ready: $target"
exit 0
