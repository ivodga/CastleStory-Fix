# Castle Story Fix - Mod Manager: install and uninstall (standalone package)
#
# Installs BepInEx 5.4.23.3 (if needed) and the Mod Manager into the game folder:
#   BepInEx\plugins\CastleStoryFix\ModManager   (same place as in the Castle Story Fix modpack)
# No game file is modified: BepInEx is loaded through winhttp.dll, placed next to the executable.
# Saved games, settings (BepInEx\config) and other mods are never touched.
#
#   Install.bat    -> install.ps1
#   Uninstall.bat  -> install.ps1 -Uninstall
#   Windows PowerShell 5.1 (Windows 10 and 11). This file must stay UTF-8 with BOM.
param([string]$GameDir = "", [switch]$Uninstall)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path      # ...\CastleStoryFix-ModManager\installer
$pkgRoot = Split-Path -Parent $here                           # ...\CastleStoryFix-ModManager
$scriptPath = $MyInvocation.MyCommand.Path
$exeName = "Castle Story.exe"
$steamAppId = "227860"
$sep = [IO.Path]::DirectorySeparatorChar
$ManagerId = "castlestoryfix.modmanager"
# Marker placed in a duplicate moved to mods-to-install\removed (shared with the MODS menu and the modpack installer).
$DuplicateMark = "_duplicate.txt"

# Unexpected error (file locked by an antivirus, disk full...): clear message, the window stays open.
trap {
    Write-Host ""
    Write-Host ("Error: " + $_.Exception.Message) -ForegroundColor Red
    if ($_.InvocationInfo) { Write-Host ("Line " + $_.InvocationInfo.ScriptLineNumber + ": " + $_.InvocationInfo.Line.Trim()) -ForegroundColor DarkGray }
    Write-Host ""
    Read-Host "Press Enter to close"
    exit 2
}

# ==================================================================== HELPERS
function Say($t, $c = "Gray") { Write-Host $t -ForegroundColor $c }
function Fail($t) { Say ""; Say $t "Red"; Say ""; Read-Host "Press Enter to close"; exit 2 }   # 2: error already shown
function Done($t) { Say $t; Read-Host "Press Enter to close"; exit 0 }
function Ask-YesNo($q) { return ((Read-Host $q) -match "^\s*[oOyY]") }   # Y (or O, French "oui")
# Full path without trailing separator (a drive root, "D:\", keeps its own).
function Norm($p) {
    $f = [IO.Path]::GetFullPath($p)
    if ($f.Length -gt [IO.Path]::GetPathRoot($f).Length) { $f = $f.TrimEnd('\', '/') }
    return $f
}
function WithSep($p) { $n = Norm $p; if ($n.EndsWith("\") -or $n.EndsWith("/")) { return $n } else { return $n + $sep } }
function Under($child, $parent) { return (WithSep $child).StartsWith((WithSep $parent), [StringComparison]::OrdinalIgnoreCase) }
function Rel($path) { return (Norm $path).Substring((Norm $GameDir).Length).TrimStart('\', '/') }
# Version parsed without error ("1.2.3-beta" -> 1.2.3; unreadable -> $null).
function To-Version($s) {
    $v = $null
    if ($s -and [version]::TryParse((([string]$s) -replace '[^0-9.].*$', '').Trim('.'), [ref]$v)) { return $v }
    return $null
}
function Test-Writable($dir) {
    try { $t = Join-Path $dir ".csf_test"; [IO.File]::WriteAllText($t, "x"); Remove-Item -LiteralPath $t -Force; return $true } catch { return $false }
}
function Test-Reparse($path) {
    try { return (([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) } catch { return $false }
}
# Clears read-only on a whole folder, without entering links (junctions, symbolic links).
function Clear-ReadOnlyTree($dir) {
    foreach ($e in [IO.Directory]::GetFileSystemEntries($dir)) {
        $a = [IO.File]::GetAttributes($e)
        if ($a -band [IO.FileAttributes]::ReadOnly) { [IO.File]::SetAttributes($e, ($a -band (-bnot [IO.FileAttributes]::ReadOnly))) }
        if (($a -band [IO.FileAttributes]::Directory) -and -not ($a -band [IO.FileAttributes]::ReparsePoint)) { Clear-ReadOnlyTree $e }
    }
}

# Safety check for deletions and moves: always inside the game folder. Refuses the game folder itself, plugins,
# plugins\CastleStoryFix, config and mods-to-install; BepInEx only with -WholeBepInEx.
function Assert-Removable($full, [switch]$WholeBepInEx) {
    if (-not $GameDir) { throw "Deletion refused (game folder unknown): $full" }
    if (-not (Under $full $GameDir) -or ($full -ieq (Norm $GameDir))) { throw "Deletion refused (outside the game folder): $full" }
    $protected = @($pluginsDir, (Join-Path $pluginsDir "CastleStoryFix"), (Join-Path $bep "config"), $inboxDir)
    if (-not $WholeBepInEx) { $protected += $bep }
    foreach ($p in $protected) {
        if ($p -and ($full -ieq (Norm $p))) { throw "Deletion refused (protected folder): $full" }
    }
}

# Deletes one exact path. A link (junction, symbolic link) is removed alone, without touching its target;
# a folder is deleted without following the links it contains.
function Remove-Path($path, [switch]$WholeBepInEx) {
    if (-not $path) { return }
    $full = Norm $path
    Assert-Removable $full -WholeBepInEx:$WholeBepInEx
    $isLink = Test-Reparse $full
    if (-not (Test-Path -LiteralPath $full)) {
        if ($isLink) { try { [IO.Directory]::Delete($full) } catch { [IO.File]::Delete($full) } }   # broken link
        return
    }
    $isDir = [IO.Directory]::Exists($full)
    if ($isLink) {
        if ($isDir) { [IO.Directory]::Delete($full) } else { [IO.File]::Delete($full) }
        return
    }
    if ($isDir) { Clear-ReadOnlyTree $full; [IO.Directory]::Delete($full, $true) }
    else { [IO.File]::SetAttributes($full, [IO.FileAttributes]::Normal); [IO.File]::Delete($full) }
}

function Read-ManifestField($file, $field) {
    try { return ([IO.File]::ReadAllText($file, [Text.Encoding]::UTF8) | ConvertFrom-Json).$field } catch { return $null }
}

# File copied from a downloaded zip: removes the "from the Internet" mark and read-only.
function Clear-FileFlags($file) {
    try { Unblock-File -LiteralPath $file -ErrorAction SilentlyContinue } catch {}
    try { $i = Get-Item -LiteralPath $file -Force; if ($i.IsReadOnly) { $i.IsReadOnly = $false } } catch {}
}

# ==================================================================== GAME FOLDER
function Test-GameDir($d) { return ($d -and (Test-Path -LiteralPath (Join-Path $d $exeName))) }
# Returns @(folder, origin); origin "package" if found by walking up from the installer folder.
function Find-Game {
    $p = $pkgRoot
    while ($p) {
        if (Test-GameDir $p) { return @((Resolve-Path -LiteralPath $p).Path, "package") }
        $q = Split-Path -Parent $p; if ($q -eq $p) { break }; $p = $q
    }
    $candidates = New-Object System.Collections.Generic.List[string]
    # Steam uninstall key of the game.
    foreach ($k in @("HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App $steamAppId",
                     "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App $steamAppId")) {
        try { $v = (Get-ItemProperty -LiteralPath $k -ErrorAction Stop).InstallLocation; if ($v) { $candidates.Add($v) } } catch {}
    }
    # Steam libraries (Steam folder and libraryfolders.vdf).
    $roots = New-Object System.Collections.Generic.List[string]
    foreach ($k in @("HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam", "HKLM:\SOFTWARE\Valve\Steam")) {
        try {
            $r = Get-ItemProperty -LiteralPath $k -ErrorAction Stop
            foreach ($v in @($r.SteamPath, $r.InstallPath)) { if ($v) { $roots.Add(($v -replace "/", "\")) } }
        } catch {}
    }
    if (${env:ProgramFiles(x86)}) { $roots.Add((Join-Path ${env:ProgramFiles(x86)} "Steam")) }
    if ($env:ProgramFiles) { $roots.Add((Join-Path $env:ProgramFiles "Steam")) }
    foreach ($r in $roots) {
        $libs = New-Object System.Collections.Generic.List[string]
        $libs.Add($r)
        $vdf = Join-Path $r "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf) {
            try {
                # current format: "path" "D:\\SteamLibrary"; old format: "1" "D:\\SteamLibrary"
                $txt = [IO.File]::ReadAllText($vdf, [Text.Encoding]::UTF8)
                foreach ($m in [regex]::Matches($txt, '"(?:path|\d+)"\s+"([A-Za-z]:[^"]+)"')) { $libs.Add(($m.Groups[1].Value -replace "\\\\", "\")) }
            } catch {}
        }
        foreach ($l in $libs) { $candidates.Add((Join-Path $l "steamapps\common\Castle Story")) }
    }
    foreach ($c in $candidates) {
        try { if (Test-GameDir $c) { return @((Resolve-Path -LiteralPath $c).Path, "steam") } } catch {}
    }
    return $null
}
function Ask-Game {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $d = New-Object System.Windows.Forms.FolderBrowserDialog
        $d.Description = "Choose the Castle Story folder (the one that contains '$exeName')"
        $d.ShowNewFolderButton = $false
        $owner = New-Object System.Windows.Forms.Form -Property @{ TopMost = $true }   # window in the foreground
        $ok = $d.ShowDialog($owner) -eq [System.Windows.Forms.DialogResult]::OK
        $owner.Dispose()
        if ($ok -and (Test-GameDir $d.SelectedPath)) { return $d.SelectedPath }
    } catch {}
    return $null
}
# Restarts with administrator rights (protected folder, e.g. Program Files). From a network drive, the package
# is first copied to %TEMP%: the administrator session does not see the user's network drives.
function Restart-Elevated {
    Say "Administrator rights are needed to write to the game folder..." "Yellow"
    $script = $scriptPath
    $onNetwork = $pkgRoot.StartsWith("\\")
    if (-not $onNetwork) {
        try { $onNetwork = ((New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($pkgRoot))).DriveType -eq [IO.DriveType]::Network) } catch {}
    }
    if ($onNetwork) {
        $copy = Join-Path ([IO.Path]::GetTempPath()) ("CastleStoryFix_ModManager_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
        Say "  package on a network drive: copying to $copy" "DarkGray"
        Copy-Item -LiteralPath $pkgRoot -Destination $copy -Recurse -Force
        $script = Join-Path (Join-Path $copy "installer") "install.ps1"
    }
    $gd = $GameDir.TrimEnd('\')
    if ($gd -match '^[A-Za-z]:$') { $gd += '\.' }     # "D:\": no \ right before the closing quote
    $a = "-NoProfile -NoExit -ExecutionPolicy Bypass -File `"$script`" -GameDir `"$gd`""
    if ($Uninstall) { $a += " -Uninstall" }
    $ps = Join-Path $PSHOME "powershell.exe"
    if (-not (Test-Path -LiteralPath $ps)) { $ps = "powershell.exe" }
    try { Start-Process -FilePath $ps -Verb RunAs -ArgumentList $a } catch { Fail "Administrator rights refused. Nothing was changed." }
    Say "Continuing in the new (administrator) window."
    Start-Sleep -Seconds 3
    exit 0
}

# ==================================================================== INSTALLATION
# BepInEx of another major version (e.g. 6) already installed: replacing it may break its mods, so ask.
function Confirm-OtherBepInEx {
    $core = Join-Path $bep "core"
    if (-not (Test-Path -LiteralPath $core)) { return }
    $ver = $null
    $dll = Join-Path $core "BepInEx.dll"
    if (Test-Path -LiteralPath $dll) { try { $ver = To-Version ([Diagnostics.FileVersionInfo]::GetVersionInfo($dll).FileVersion) } catch {} }
    $isV6 = Test-Path -LiteralPath (Join-Path $core "BepInEx.Core.dll")
    if (-not $isV6 -and -not (Test-Path -LiteralPath $dll)) { return }   # core missing or incomplete: nothing to keep
    if (-not $isV6 -and $ver -and $ver.Major -eq 5) { return }
    $what = if ($isV6) { "BepInEx 6" } elseif ($ver) { "BepInEx $ver" } else { "an unknown version of BepInEx" }
    Say ""
    Say "This game already has $what. the Mod Manager uses BepInEx 5.4.23.3:" "Yellow"
    Say "replacing it may stop your other BepInEx mods from working." "Yellow"
    if (-not (Ask-YesNo "Replace it with BepInEx 5.4.23.3? (Y/N)")) { Done "Cancelled, nothing was changed." }
}

# BepInEx\config\BepInEx.cfg: AppendLog = true makes LogOutput.log grow across launches (hundreds of MB).
# Only that line is changed; the rest of the player's BepInEx configuration is kept.
function Disable-LogAppend {
    $cfg = Join-Path (Join-Path $bep "config") "BepInEx.cfg"
    if (-not (Test-Path -LiteralPath $cfg)) { return }
    $t = [IO.File]::ReadAllText($cfg)
    $n = [regex]::Replace($t, '(?m)^(\s*AppendLog\s*=\s*)true(\s*)$', '${1}false${2}')
    if ($n -ne $t) {
        Clear-FileFlags $cfg
        [IO.File]::WriteAllText($cfg, $n, (New-Object Text.UTF8Encoding($false)))
        Say "  BepInEx log reset at each launch (AppendLog = false)"
    }
}

function Install-BepInEx {
    Say ""
    Say "BepInEx 5.4.23.3..." "Cyan"
    foreach ($f in @("winhttp.dll", ".doorstop_version")) {
        Copy-Item -LiteralPath (Join-Path $src $f) -Destination (Join-Path $GameDir $f) -Force
        Clear-FileFlags (Join-Path $GameDir $f)
        $log.Add($f)
    }
    # doorstop_config.ini kept only if it is enabled and loads BepInEx\core\BepInEx.Preloader.dll (Doorstop 4);
    # otherwise (Doorstop 3, another loader, disabled) BepInEx 5 would not start.
    $ini = Join-Path $GameDir "doorstop_config.ini"
    $keepIni = $false
    if (Test-Path -LiteralPath $ini) {
        $t = [IO.File]::ReadAllText($ini)
        $keepIni = ($t -match '(?mi)^\s*target_assembly\s*=\s*"?(\.[\\/])?BepInEx[\\/]core[\\/]BepInEx\.Preloader\.dll"?\s*$') -and
                   -not ($t -match "(?mi)^\s*enabled\s*=\s*false")
    }
    if ($keepIni) { Say "  existing doorstop_config.ini kept" }
    else {
        Copy-Item -LiteralPath (Join-Path $src "doorstop_config.ini") -Destination $ini -Force
        Clear-FileFlags $ini
        $log.Add("doorstop_config.ini")
    }
    # Core. The existing configuration (BepInEx\config) is not touched.
    $core = Join-Path $bep "core"
    New-Item -ItemType Directory -Force -Path $core | Out-Null
    foreach ($f in Get-ChildItem -LiteralPath (Join-Path (Join-Path $src "BepInEx") "core") -File) {
        $to = Join-Path $core $f.Name
        Copy-Item -LiteralPath $f.FullName -Destination $to -Force
        Clear-FileFlags $to
    }
    $log.Add("BepInEx\core\*")
    New-Item -ItemType Directory -Force -Path $pluginsDir | Out-Null
}

# Other copies of the Mod Manager in BepInEx\plugins (same id in manifest.json): they would load twice. Moved (not
# deleted) to mods-to-install\removed\<Folder>_<date>, as the MODS menu does.
function Get-OtherCopies {
    $list = @()
    if (-not (Test-Path -LiteralPath $pluginsDir)) { return $list }
    foreach ($m in Get-ChildItem -LiteralPath $pluginsDir -Recurse -File -Filter "manifest.json" -ErrorAction SilentlyContinue) {
        $dir = Split-Path -Parent $m.FullName
        if ((Norm $dir) -ieq (Norm $managerDir)) { continue }
        if ([string](Read-ManifestField $m.FullName "id") -ieq $ManagerId) { $list += $dir }
    }
    return $list
}

function Move-ToRemoved($path) {
    $full = Norm $path
    Assert-Removable $full
    $removedDir = Join-Path $inboxDir "removed"
    New-Item -ItemType Directory -Force -Path $removedDir | Out-Null
    $to = Join-Path $removedDir ([IO.Path]::GetFileName($full) + "_" + $stamp)
    $i = 2
    while (Test-Path -LiteralPath $to) { $to = Join-Path $removedDir ([IO.Path]::GetFileName($full) + "_" + $stamp + "_" + $i); $i++ }
    Move-Item -LiteralPath $full -Destination $to
    $note = "Moved here by the Mod Manager installer on ${stamp}: another copy of the Mod Manager.`r`nIt is installed in BepInEx\plugins\CastleStoryFix\ModManager.`r`n"
    [IO.File]::WriteAllText((Join-Path $to $DuplicateMark), $note, (New-Object Text.UTF8Encoding $true))
    Say "  other copy moved: $(Rel $full) -> $(Rel $to)" "Yellow"
}

# Clean folder (a file dropped from a new version must not stay behind); a disabled Manager stays disabled.
function Install-Manager {
    Say "Mod Manager..." "Cyan"
    foreach ($d in Get-OtherCopies) { Move-ToRemoved $d }
    $wasOff = (Test-Path -LiteralPath (Join-Path $managerDir "CastleStoryFix.ModManager.dll.disabled")) -and
              -not (Test-Path -LiteralPath (Join-Path $managerDir "CastleStoryFix.ModManager.dll"))
    if (Test-Path -LiteralPath $managerDir) { Remove-Path $managerDir }
    New-Item -ItemType Directory -Force -Path $managerDir | Out-Null
    foreach ($f in Get-ChildItem -LiteralPath $managerSrc -Recurse -File) {
        $to = Join-Path $managerDir ($f.FullName.Substring($managerSrc.Length).TrimStart('\', '/'))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
        if ($wasOff -and $f.Extension -eq ".dll") { $to += ".disabled" }
        Copy-Item -LiteralPath $f.FullName -Destination $to -Force
        Clear-FileFlags $to
    }
    $v = Read-ManifestField (Join-Path $managerSrc "manifest.json") "version"
    Say "  Mod Manager $v$(if ($wasOff) { ' (stays disabled)' })" "Green"
}

# ==================================================================== UNINSTALL
function Invoke-Uninstall {
    Say ""
    Say "1) Remove the Mod Manager (BepInEx, settings and other mods stay)"
    Say "2) Remove the Mod Manager and the whole BepInEx folder (the game goes back to vanilla)"
    Say "3) Cancel"
    $c = ([string](Read-Host "Choice")).Trim()
    if ($c -ne "1" -and $c -ne "2") { Done "Cancelled, nothing was changed." }
    Say ""
    Say "Mods that need the Mod Manager will no longer work without it." "Yellow"
    if ($c -eq "2") {
        Say "The whole BepInEx folder will be deleted: settings (config), mods-to-install and every mod" "Yellow"
        Say "in BepInEx\plugins." "Yellow"
    }
    if (-not (Ask-YesNo "The files will be permanently deleted. Confirm? (Y/N)")) { Done "Cancelled, nothing was changed." }
    if ($c -eq "1") {
        Remove-Path $managerDir
        $csf = Join-Path $pluginsDir "CastleStoryFix"
        if ((Test-Path -LiteralPath $csf) -and -not (Get-ChildItem -LiteralPath $csf -Force)) { [IO.Directory]::Delete($csf) }   # empty
        # mods-to-install: removed if it only contains its README.txt, written by the MODS menu.
        if (Test-Path -LiteralPath $inboxDir) {
            $other = @(Get-ChildItem -LiteralPath $inboxDir -Force | Where-Object { $_.Name -ne "README.txt" })
            if ($other.Count -eq 0) { Remove-Item -LiteralPath $inboxDir -Recurse -Force }
            else { Say "  BepInEx\mods-to-install kept: it contains imported or moved mods" "DarkGray" }
        }
    }
    else {
        foreach ($f in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version")) { Remove-Path (Join-Path $GameDir $f) }
        Remove-Path $bep -WholeBepInEx
    }
    Say ""
    Say "Uninstall complete." "Green"
    Done "(your saved games were not touched)"
}

# ==================================================================== MAIN
try { Clear-Host } catch {}
Say "=============================================" "Yellow"
if ($Uninstall) { Say "   Castle Story Mod Manager - uninstall" "Yellow" } else { Say "   Castle Story Mod Manager - install" "Yellow" }
Say "=============================================" "Yellow"
Say ""

$src = Join-Path $here "bepinex"
$managerSrc = Norm (Join-Path (Join-Path $pkgRoot "mods") "ModManager")
if (-not (Test-Path -LiteralPath (Join-Path $src "winhttp.dll")) -or -not (Test-Path -LiteralPath (Join-Path $managerSrc "manifest.json"))) {
    Fail "Installer files are incomplete: extract the whole zip before running Install.bat."
}
# Package extracted inside a BepInEx folder: BepInEx would load its DLL, and the install could delete it.
$p = $pkgRoot
while ($p) {
    if ((Split-Path -Leaf $p) -ieq "BepInEx") {
        Fail "The package is extracted inside a BepInEx folder:`n  $p`nMove it somewhere else (Desktop, Downloads...), then run it again."
    }
    $q = Split-Path -Parent $p; if ($q -eq $p) { break }; $p = $q
}

# Game folder (passed as a parameter on the administrator restart: no new question)
$found = $null
if (-not $GameDir) { $found = Find-Game }
if ($found) {
    $GameDir = $found[0]
    Say "Game found: $GameDir" "Green"
    if ($found[1] -eq "package") { Say "  (this is the folder that contains the installer)" "DarkGray" }
    if ((Read-Host "Enter = continue, N = choose another folder") -match "^\s*[nN]") { $GameDir = Ask-Game; $found = $null }
}
elseif (-not $GameDir) {
    Say "Castle Story not found in the Steam libraries: choose its folder in the window..." "Yellow"
    $GameDir = Ask-Game
}
if (-not (Test-GameDir $GameDir)) { Fail "Castle Story folder not found. Nothing was changed." }
$GameDir = Norm (Resolve-Path -LiteralPath $GameDir).Path
if (-not $found) { Say "Game: $GameDir" "Green" }

$bep = Join-Path $GameDir "BepInEx"
if (Under $pkgRoot $bep) { Fail "The package is extracted inside the game's BepInEx folder: move it somewhere else, then run it again." }
if (Get-Process -Name "Castle Story" -ErrorAction SilentlyContinue) { Fail "Castle Story is running: close the game, then run this again." }

# Protected folder (e.g. Program Files): restart with administrator rights.
if (-not (Test-Writable $GameDir)) { Restart-Elevated }

$stamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss"
$pluginsDir = Join-Path $bep "plugins"
$managerDir = Join-Path (Join-Path $pluginsDir "CastleStoryFix") "ModManager"
$inboxDir = Join-Path $bep "mods-to-install"

if ($Uninstall) { Invoke-Uninstall }

Confirm-OtherBepInEx
$log = New-Object System.Collections.Generic.List[string]
Install-BepInEx
Disable-LogAppend
Install-Manager

Say ""
Say "Installation complete!" "Green"
Say ""
Say "Start Castle Story from Steam: the MODS button appears in the main menu."
Say "To add a mod: MODS > Add (.zip), or drop it in BepInEx\mods-to-install."
Say ""
Read-Host "Press Enter to close"
