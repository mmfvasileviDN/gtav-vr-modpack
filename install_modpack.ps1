$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "   УСТАНОВЩИК GTA V VR MODPACK v4.0 + 2 СОХРАНЕНИЯ (100% и СЮЖЕТ) " -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan

# Determine GTAVXR root folder (supports running from GTAVXR\ModPack\install_modpack.ps1 or GTAVXR\install_modpack.ps1)
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (Test-Path (Join-Path $scriptDir "GTAVXR.exe")) {
    $gtavxrRoot = $scriptDir
    $modPackDir = Join-Path $scriptDir "ModPack"
} elseif (Test-Path (Join-Path (Split-Path -Parent $scriptDir) "GTAVXR.exe")) {
    $gtavxrRoot = Split-Path -Parent $scriptDir
    $modPackDir = $scriptDir
} else {
    throw "Не найден файл GTAVXR.exe! Распакуйте оба архива (1_GTAVXR и 2_ModPack) в одну папку и запустите УСТАНОВИТЬ_МОД.bat."
}

$pkgDir     = Join-Path $modPackDir "Packages"
$shaderDir  = Join-Path $modPackDir "Shaders"
$extraDir   = Join-Path $modPackDir "ExtraAssets"
$profSrcDir = Join-Path $modPackDir "Profiles"
$suiteDir   = Join-Path $gtavxrRoot "Suite"

# Auto-unpack or auto-download ModPack + DLSS from GitHub Release v4.0 if ModPack\Packages is not unpacked yet!
$releaseBaseUrl = "https://github.com/mmfvasileviDN/gtav-vr-modpack/releases/download/v4.0"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem

$dlssTargetDir = Join-Path $gtavxrRoot "dlss"
if (-not (Test-Path (Join-Path $dlssTargetDir "nvngx_dlss.dll"))) {
    $dlssZip = Join-Path $gtavxrRoot "1b_DLSS_Plugin.zip"
    if (-not (Test-Path $dlssZip)) {
        Write-Host "  Скачивание плагина NVIDIA DLSS с GitHub Releases..." -ForegroundColor Cyan
        & curl.exe -L --fail -o $dlssZip "$releaseBaseUrl/1b_DLSS_Plugin.zip"
    }
    if (Test-Path $dlssZip) {
        New-Item -ItemType Directory -Force -Path $dlssTargetDir | Out-Null
        [System.IO.Compression.ZipFile]::ExtractToDirectory($dlssZip, $dlssTargetDir)
    }
}

if (-not (Test-Path $pkgDir)) {
    $fullZip = Join-Path $gtavxrRoot "2_Tarkov_Arsenal_VR_ModPack_v4_2Saves.zip"
    if (-not (Test-Path $fullZip)) {
        Write-Host "  Подготовка частей модпака (ModPack_v4.part1..part8)..." -ForegroundColor Cyan
        for ($pNum = 1; $pNum -le 8; $pNum++) {
            $partFile = Join-Path $gtavxrRoot "ModPack_v4.part$pNum"
            if (-not (Test-Path $partFile)) {
                Write-Host ("    Скачивание ModPack_v4.part{0} с GitHub Releases..." -f $pNum) -ForegroundColor Yellow
                & curl.exe -L --fail -o $partFile "$releaseBaseUrl/ModPack_v4.part$pNum"
                if ($LASTEXITCODE -ne 0 -or -not (Test-Path $partFile)) {
                    throw "Не удалось найти или скачать ModPack_v4.part$pNum! Положите все части ModPack_v4.part1..8 в папку $gtavxrRoot или проверьте интернет."
                }
            }
        }
        Write-Host "  Сборка единого архива 2_Tarkov_Arsenal_VR_ModPack_v4_2Saves.zip из частей..." -ForegroundColor Cyan
        $outFs = [System.IO.File]::Create($fullZip)
        try {
            for ($pNum = 1; $pNum -le 8; $pNum++) {
                $partFile = Join-Path $gtavxrRoot "ModPack_v4.part$pNum"
                $inFs = [System.IO.File]::OpenRead($partFile)
                try { $inFs.CopyTo($outFs) } finally { $inFs.Close() }
            }
        } finally {
            $outFs.Close()
        }
    }
    Write-Host "  Распаковка Модпака v4.0 и 2 сохранений..." -ForegroundColor Cyan
    $zipArc = [System.IO.Compression.ZipFile]::OpenRead($fullZip)
    try {
        foreach ($entry in $zipArc.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }
            $destFile = Join-Path $gtavxrRoot ($entry.FullName.Replace('/', '\'))
            $destParent = Split-Path -Parent $destFile
            if (-not (Test-Path $destParent)) { New-Item -ItemType Directory -Force -Path $destParent | Out-Null }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destFile, $true)
        }
    } finally {
        $zipArc.Dispose()
    }
}

if (-not (Test-Path $pkgDir)) {
    throw "Не найдена папка ModPack\Packages по пути: $pkgDir"
}

# 0. Stop running GTAVXR / GTA5 processes cleanly
Get-Process GTAVXR, GTAVXR_SourceBaseline, GTA5 -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600

New-Item -ItemType Directory -Force -Path $suiteDir | Out-Null
$settingsPath = Join-Path $suiteDir "settings.json"
$gameDir = $null

if (Test-Path $settingsPath) {
    try {
        $curCfg = Get-Content $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($curCfg.game_dir -and (Test-Path (Join-Path $curCfg.game_dir "GTA5.exe"))) {
            $gameDir = $curCfg.game_dir
        }
    } catch {}
}

# Auto-detect GTA5.exe or ask user via FolderBrowserDialog if GTAVXR.exe wasn't run yet!
if (-not $gameDir) {
    $commonSubPaths = @(
        "Games\GTAV",
        "Games\Grand Theft Auto V",
        "Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V",
        "SteamLibrary\steamapps\common\Grand Theft Auto V",
        "Program Files\Epic Games\GTAV",
        "Program Files\Rockstar Games\Grand Theft Auto V"
    )
    foreach ($drv in ([IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -eq 'Fixed' })) {
        foreach ($sub in $commonSubPaths) {
            $cand = Join-Path $drv.RootDirectory.FullName $sub
            if (Test-Path (Join-Path $cand "GTA5.exe")) {
                $gameDir = $cand
                break
            }
        }
        if ($gameDir) { break }
    }
}

if (-not $gameDir) {
    Add-Type -AssemblyName System.Windows.Forms
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = "Выберите папку с установленной GTA V (где находится файл GTA5.exe)"
    $dlg.ShowNewFolderButton = $false
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $gameDir = $dlg.SelectedPath
    }
}

if (-not $gameDir -or -not (Test-Path (Join-Path $gameDir "GTA5.exe")) -or -not (Test-Path (Join-Path $gameDir "update\update.rpf"))) {
    throw "Папка GTA V не выбрана или в ней нет GTA5.exe и update\update.rpf! Укажите корректную папку с GTA V."
}
Write-Host ("  [OK] Найдена папка GTA V: {0}" -f $gameDir) -ForegroundColor Green

# Ensure Suite\settings.json has valid paths for THIS user's PC!
$docsGta = Join-Path ([Environment]::GetFolderPath("MyDocuments")) "Rockstar Games\GTA V"
New-Item -ItemType Directory -Force -Path $docsGta | Out-Null
$dlssDir = Join-Path $gtavxrRoot "dlss"
$steamXrJson = $null
foreach ($drv in ([IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -eq 'Fixed' })) {
    foreach ($svSub in @("Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json", "Steam\steamapps\common\SteamVR\steamxr_win64.json")) {
        $svCand = Join-Path $drv.RootDirectory.FullName $svSub
        if (Test-Path $svCand) { $steamXrJson = $svCand; break }
    }
    if ($steamXrJson) { break }
}

$settingsObj = [ordered]@{
    schema           = "gtavxr-suite2-settings-v1"
    language         = "en"
    game_dir         = $gameDir
    user_data_dir    = $docsGta
    openxr_manifest  = $steamXrJson
    openxr_runtime   = "auto"
    dlss_dir         = $(if (Test-Path $dlssDir) { $dlssDir } else { $null })
    ofxr_tray        = $null
    dev_mode         = $false
    dev_repo         = $null
    selected_profile = "7fa582d1cd264846"
    steamvr_menu_key = $null
    first_run_done   = $true
}
[IO.File]::WriteAllText($settingsPath, ($settingsObj | ConvertTo-Json -Depth 5), $utf8NoBom)

# Load GTAVXR Suite assemblies directly from GTAVXR.exe
$asm     = [Reflection.Assembly]::LoadFrom((Join-Path $gtavxrRoot "GTAVXR.exe"))
$envType = $asm.GetType("GtavxrSuite.Env")
$envObj  = $envType.GetMethod("Product", [Reflection.BindingFlags]"Public,NonPublic,Static").Invoke($null, @($suiteDir))
$bfCtor  = [Reflection.BindingFlags]"Public,NonPublic,Instance"

# Ensure embedded runtime gtavxr-1-0-5 is extracted if missing
if (-not (Test-Path (Join-Path $suiteDir "versions\gtavxr-1-0-5.json"))) {
    $embType = $asm.GetType("GtavxrSuite.EmbeddedRuntime")
    if ($embType) {
        $instM = $embType.GetMethod("InstallIfNeeded", [Reflection.BindingFlags]"Public,NonPublic,Static")
        if ($instM) { [void]$instM.Invoke($null, @($envObj)) }
    }
}

$lib     = $asm.GetType("GtavxrSuite.Library").GetConstructors($bfCtor)[0].Invoke(@($envObj))
$blobs   = $asm.GetType("GtavxrSuite.Blobs").GetConstructors($bfCtor)[0].Invoke(@($envObj))
$cs      = $asm.GetType("GtavxrSuite.ContentSources").GetConstructors($bfCtor)[0].Invoke(@($envObj))
$sm      = $asm.GetType("GtavxrSuite.ScriptMods").GetConstructors($bfCtor)[0].Invoke(@($envObj))
$gl      = $asm.GetType("GtavxrSuite.GameLayer").GetConstructors($bfCtor)[0].Invoke(@($envObj))
$keys    = $asm.GetType("GtavxrSuite.Content.GtaKeys")::Load($gameDir)
$rpfType = $asm.GetType("GtavxrSuite.Content.RpfArchive")
$updRpf  = $rpfType::Open((Join-Path $gameDir "update\update.rpf"), $keys)

$saveMod        = $lib.GetType().GetMethod("SaveMod",     [Reflection.BindingFlags]"Public,NonPublic,Instance")
$saveProfile    = $lib.GetType().GetMethod("SaveProfile", [Reflection.BindingFlags]"Public,NonPublic,Instance")
$putFile        = $blobs.GetType().GetMethod("PutFile",   [Reflection.BindingFlags]"Public,NonPublic,Instance")
$pathOf         = $blobs.GetType().GetMethod("PathOf",    [Reflection.BindingFlags]"Public,NonPublic,Instance")
$impOiv         = $cs.GetType().GetMethod("Import",       [Reflection.BindingFlags]"Public,NonPublic,Instance")
$buildMethod    = $cs.GetType().GetMethod("Build",        [Reflection.BindingFlags]"Public,NonPublic,Instance")
$impScript      = $sm.GetType().GetMethod("Import",       [Reflection.BindingFlags]"Public,NonPublic,Instance")
$folderOfMethod = $asm.GetType("GtavxrSuite.Content.ContentBuilder").GetMethod("FolderOf", [Reflection.BindingFlags]"Public,NonPublic,Static")
$snapMethod     = $asm.GetType("GtavxrSuite.UserTree").GetMethod("Snapshot", [Reflection.BindingFlags]"Public,NonPublic,Static", $null, @([string]), $null)

# 1. Remove any old mods in Suite\mods for a 100% clean install
foreach ($m in @($lib.Mods())) {
    [void]$lib.DeleteMod($m.id)
}

# 2. Install BOTH Profiles (Save #1: 100% Max Money & Max Guns; Save #2: Clean Story Start 1.6%)!
$destProfRoot = Join-Path $suiteDir "profiles"
New-Item -ItemType Directory -Force -Path $destProfRoot | Out-Null
foreach ($profId in @("7fa582d1cd264846", "b3fb727498b04037")) {
    $srcP = Join-Path $profSrcDir $profId
    $dstP = Join-Path $destProfRoot $profId
    if (Test-Path $srcP) {
        if (Test-Path $dstP) { Remove-Item $dstP -Recurse -Force }
        Copy-Item $srcP $dstP -Recurse -Force
    }
}
# Ensure latest save SGTA50001 in 100% profile keeps the freshest LastWriteTime
$latestSave100 = Join-Path $destProfRoot "7fa582d1cd264846\user\Default\SGTA50001"
if (Test-Path $latestSave100) {
    (Get-Item $latestSave100).LastWriteTimeUtc = [DateTime]::UtcNow
}
Write-Host "  [OK] Установлены оба сохранения (1: VR 100% + Все Пушки; 2: VR Сюжет с начала 1.6%)" -ForegroundColor Green

# 3. Import Script Mods & OIV Packages
Write-Host "  Импорт скриптовых и контентных модов..." -ForegroundColor Yellow
$cvrManifest = ($impScript.Invoke($sm, @((Join-Path $pkgDir "CustomVrControls.zip")))).psobject.BaseObject
$cvrManifest.name = "CustomVrControls (RU Menu + Save Game + VR Tracers + Max Loadout)"
$saveMod.Invoke($lib, @($cvrManifest))

$sixManifest = ($impScript.Invoke($sm, @((Join-Path $pkgDir "SixStarsVI_VR.zip")))).psobject.BaseObject
$sixManifest.name = "SixStarsVI VR (6 & 7 Wanted Stars Military Response)"
$saveMod.Invoke($lib, @($sixManifest))

$srcMods = [Activator]::CreateInstance([Type]::GetType("System.Collections.Generic.List``1").MakeGenericType($asm.GetType("GtavxrSuite.ModManifest")))
foreach ($oivName in @(
    "VR_Army_5Star_WarResponse_v1.oiv",
    "VR_Native_Tracers_v1.oiv",
    "VR_Tarkov_Arsenal_Clean_v1.oiv",
    "VR_3D_Collimator_Sights_v1.oiv"
)) {
    $oivFull = Join-Path $pkgDir $oivName
    $imp = $impOiv.Invoke($cs, @($oivFull, $null))
    $mObj = $imp[0].psobject.BaseObject
    $srcMods.Add($mObj)
    Write-Host ("    + Импортирован пакет: {0}" -f $oivName)
}

# 4. Configure both profiles & build unified content layer
$ver = $lib.GetType().GetMethod("Version", [Reflection.BindingFlags]"Public,NonPublic,Instance").Invoke($lib, @("gtavxr-1-0-5"))
$builtMod = $null
foreach ($pItem in @($lib.Profiles())) {
    $p = $pItem.psobject.BaseObject
    $newMods = New-Object 'System.Collections.Generic.List[string]'
    $newMods.Add($cvrManifest.id)
    $newMods.Add($sixManifest.id)
    foreach ($smItem in $srcMods) { $newMods.Add($smItem.id) }
    $p.mods = $newMods

    $uDir = Join-Path $destProfRoot "$($p.id)\user"
    if (Test-Path $uDir) {
        $p.user = $snapMethod.Invoke($null, @($uDir))
    }
    $saveProfile.Invoke($lib, @($p))
    $builtMod = ($buildMethod.Invoke($cs, @($p, $ver, $srcMods, $null))).psobject.BaseObject
}

function XmlToBytes([xml]$doc) {
    $ms = New-Object System.IO.MemoryStream
    $ws = New-Object System.Xml.XmlWriterSettings
    $ws.Encoding = $utf8NoBom; $ws.Indent = $true; $ws.IndentChars = "  "
    $w = [System.Xml.XmlWriter]::Create($ms, $ws)
    $doc.Save($w); $w.Flush(); $w.Close()
    return $ms.ToArray()
}

function Patch-BulletWeaponsInDoc([xml]$doc) {
    $cnt = 0
    foreach ($w in $doc.SelectNodes("//Item[DamageType='BULLET']")) {
        $wName = [string]$w.Name
        if ($wName -match '^WEAPON_' -and $wName -notmatch 'STUNGUN|TRANQUILIZER|FLAREGUN|RAYPISTOL|RAYCARBINE|RAYMINIGUN') {
            if ($w.Fx -and $w.Fx.TracerFx -ne $null) {
                $w.Fx.TracerFx = "bullet_tracer"
                if ($w.Fx.TracerFxChanceSP) { $w.Fx.TracerFxChanceSP.value = "1.000000" }
                if ($w.Fx.TracerFxChanceMP) { $w.Fx.TracerFxChanceMP.value = "1.000000" }
            }
            $grp = [string]$w.Group
            $newRange = "850.000000"; $foMin = "250.000000"; $foMax = "850.000000"; $foMod = "0.750000"
            if ($grp -match "SNIPER") {
                $newRange = "1500.000000"; $foMin = "600.000000"; $foMax = "1500.000000"; $foMod = "0.920000"
            } elseif ($grp -match "SHOTGUN") {
                $newRange = "115.000000"; $foMin = "30.000000"; $foMax = "115.000000"; $foMod = "0.550000"
            } elseif ($grp -match "PISTOL|SMG") {
                $newRange = "450.000000"; $foMin = "120.000000"; $foMax = "450.000000"; $foMod = "0.650000"
            }
            $wrEl = $w.SelectSingleNode("WeaponRange")
            if ($wrEl) { $wrEl.SetAttribute("value", $newRange) }
            $fMinEl = $w.SelectSingleNode("DamageFallOffRangeMin")
            if ($fMinEl) { $fMinEl.SetAttribute("value", $foMin) }
            $fMaxEl = $w.SelectSingleNode("DamageFallOffRangeMax")
            if ($fMaxEl) { $fMaxEl.SetAttribute("value", $foMax) }
            $fModEl = $w.SelectSingleNode("DamageFallOffModifier")
            if ($fModEl -and [double]$fModEl.GetAttribute("value") -lt 0.75) { $fModEl.SetAttribute("value", $foMod) }
            $cnt++
        }
    }
    return $cnt
}

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

public static class Rpf7ModPackBuilder {
    private class Node {
        public string Name; public bool IsDir; public bool IsResource;
        public uint SysFlags; public uint GfxFlags; public byte[] Data;
        public List<Node> Children = new List<Node>();
        public int NameOffset; public int TocIndex; public int FirstChildTocIndex; public int DataBlockOffset;
    }
    public static void BuildOpenRpf(string outPath, Dictionary<string, byte[]> files) {
        Node root = new Node { Name = "", IsDir = true };
        foreach (var kv in files) {
            string[] parts = kv.Key.Replace('\\', '/').Trim('/').Split('/');
            Node cur = root;
            for (int i = 0; i < parts.Length; i++) {
                if (i == parts.Length - 1) {
                    byte[] d = kv.Value;
                    bool isRsc7 = (d.Length >= 16 && BitConverter.ToUInt32(d, 0) == 0x37435352u);
                    cur.Children.Add(new Node {
                        Name = parts[i], IsDir = false, IsResource = isRsc7,
                        SysFlags = isRsc7 ? BitConverter.ToUInt32(d, 8) : 0u,
                        GfxFlags = isRsc7 ? BitConverter.ToUInt32(d, 12) : 0u,
                        Data = d
                    });
                } else {
                    Node next = cur.Children.Find(c => c.IsDir && string.Equals(c.Name, parts[i], StringComparison.OrdinalIgnoreCase));
                    if (next == null) { next = new Node { Name = parts[i], IsDir = true }; cur.Children.Add(next); }
                    cur = next;
                }
            }
        }
        List<Node> toc = new List<Node>(); Queue<Node> q = new Queue<Node>();
        root.TocIndex = 0; toc.Add(root); q.Enqueue(root);
        while (q.Count > 0) {
            Node dir = q.Dequeue();
            dir.Children.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            dir.FirstChildTocIndex = toc.Count;
            foreach (var ch in dir.Children) { ch.TocIndex = toc.Count; toc.Add(ch); if (ch.IsDir) q.Enqueue(ch); }
        }
        MemoryStream ns = new MemoryStream();
        foreach (var n in toc) {
            n.NameOffset = (int)ns.Position;
            byte[] nb = Encoding.ASCII.GetBytes(n.Name ?? "");
            ns.Write(nb, 0, nb.Length); ns.WriteByte(0);
        }
        while (ns.Length % 16 != 0) ns.WriteByte(0);
        byte[] nameBytes = ns.ToArray();
        int curPos = ((16 + toc.Count * 16 + nameBytes.Length + 511) / 512) * 512;
        if (curPos < 2048) curPos = 2048;
        foreach (var n in toc) {
            if (!n.IsDir) {
                n.DataBlockOffset = curPos / 512;
                int padded = ((n.Data.Length + 511) / 512) * 512;
                curPos += (padded == 0 ? 512 : padded);
            }
        }
        using (FileStream fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
        using (BinaryWriter bw = new BinaryWriter(fs)) {
            bw.Write((uint)0x52504637u); bw.Write((uint)toc.Count); bw.Write((uint)nameBytes.Length); bw.Write((uint)0x4E45504Fu);
            foreach (var n in toc) {
                if (n.IsDir) {
                    bw.Write((uint)(n.NameOffset & 0xFFFF)); bw.Write((uint)0x7FFFFF00u);
                    bw.Write((uint)n.FirstChildTocIndex); bw.Write((uint)n.Children.Count);
                } else if (n.IsResource) {
                    uint sz = (uint)n.Data.Length;
                    bw.Write((uint)(n.NameOffset & 0xFFFF) | ((sz & 0xFFFFu) << 16));
                    bw.Write(0x80000000u | ((uint)(n.DataBlockOffset & 0x7FFFFF) << 8) | ((sz >> 16) & 0xFFu));
                    bw.Write(n.SysFlags); bw.Write(n.GfxFlags);
                } else {
                    bw.Write((uint)(n.NameOffset & 0xFFFF)); bw.Write((uint)((n.DataBlockOffset & 0x7FFFFF) << 8));
                    bw.Write((uint)n.Data.Length); bw.Write(0u);
                }
            }
            bw.Write(nameBytes);
            foreach (var n in toc) {
                if (!n.IsDir) {
                    long tp = (long)n.DataBlockOffset * 512L;
                    while (fs.Position < tp) fs.WriteByte(0);
                    fs.Write(n.Data, 0, n.Data.Length);
                }
            }
            while (fs.Position < curPos) fs.WriteByte(0);
        }
    }
}
"@

# 5. Inject Long-Range Ballistics, 3D Collimator & Tracer Shaders, and RDR2 ptfx*.rpf!
Write-Host "  Сборка дальнобойной баллистики, 3D-шейдеров прицелов и трассеров..." -ForegroundColor Yellow
$stageDir = Join-Path $suiteDir "scratch\modpack_stage"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

$retailWepBytes = $updRpf.Extract($updRpf.Find("common/data/ai/weapons.meta"))
$baseWepDoc = [xml]([Text.Encoding]::UTF8.GetString($retailWepBytes).TrimStart([char]0xFEFF))
foreach ($am in $baseWepDoc.SelectNodes("//Item[@type='CAmmoInfo']")) {
    if ($am.Name -match '^AMMO_(PISTOL|SMG|RIFLE|MG|SNIPER|SHOTGUN)_(TRACER|INCENDIARY|EXPLOSIVE|HOLLOWPOINT|ARMORPIERCING|FMJ)$') {
        $am.AmmoFlags = "InfiniteAmmo"
        foreach ($tag in @("AmmoMax","AmmoMax50","AmmoMax100","AmmoMaxMP","AmmoMax50MP","AmmoMax100MP")) {
            $el = $am.SelectSingleNode($tag)
            if ($el) { $el.SetAttribute("value", "9999") }
        }
    }
}
[void](Patch-BulletWeaponsInDoc $baseWepDoc)
$patchedBaseWepFile = Join-Path $stageDir "common_weapons.meta"
[IO.File]::WriteAllBytes($patchedBaseWepFile, (XmlToBytes $baseWepDoc))
$refPatchedBaseWep = ($putFile.Invoke($blobs, @($patchedBaseWepFile, "gtavxr_content/suite/common/data/ai/weapons.meta"))).psobject.BaseObject
$patchedBaseWepLen = (Get-Item $patchedBaseWepFile).Length

$oldManRef = $builtMod.files | Where-Object { $_.path -eq "gtavxr_content/suite/manifest.txt" }
$oldManBlobPath = $pathOf.Invoke($blobs, @($oldManRef.sha256))
$manLines = @([IO.File]::ReadAllLines($oldManBlobPath, [Text.Encoding]::UTF8))

$canonMountKey = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
$canonMountDir = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($ln in $manLines) {
    if ($ln -match '^M\t([^\t]+)\t([^\t]+)$') {
        $canonMountKey[$Matches[1]] = $Matches[1]
        $canonMountDir[$Matches[1]] = $Matches[2]
    }
}
if (-not $canonMountKey.ContainsKey("common:/")) {
    $canonMountKey["common:/"] = "common:/"; $canonMountDir["common:/"] = "common"
}

$extraRefs = New-Object 'System.Collections.Generic.List[object]'
$extraManifestMounts = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
$extraManifestFileMap = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)

foreach ($dlcDir in (Get-ChildItem (Join-Path $gameDir "update\x64\dlcpacks") -Directory)) {
    $pack = $dlcDir.Name
    if ($pack -match '_g9ec$' -and $pack -ne "mp2024_02_g9ec") { continue }
    $rpfDisk = Join-Path $dlcDir.FullName "dlc.rpf"
    if (-not (Test-Path $rpfDisk)) { continue }
    $r = $rpfType::Open($rpfDisk, $keys)
    foreach ($e in $r.Files()) {
        if ($e.Path -match '^common/data/ai/weapon.*\.meta$' -and $e.Path -notmatch 'weaponcomponents|weaponanimations|vehicleweapons|weaponarchetypes') {
            $tuEntry = $updRpf.Find("dlc_patch/$pack/$($e.Path)")
            $rawBytes = if ($tuEntry) { $updRpf.Extract($tuEntry) } else { $r.Extract($e) }
            $txt = ([Text.Encoding]::UTF8.GetString($rawBytes)).TrimStart([char]0xFEFF)
            if ($txt -match '<DamageType>BULLET</DamageType>') {
                $dDoc = [xml]$txt
                foreach ($am in $dDoc.SelectNodes("//Item[@type='CAmmoInfo']")) {
                    if ($am.Name -match 'TRACER|INCENDIARY|EXPLOSIVE|HOLLOWPOINT|ARMORPIERCING|FMJ') {
                        $am.AmmoFlags = "InfiniteAmmo"
                        foreach ($tag in @("AmmoMax","AmmoMax50","AmmoMax100","AmmoMaxMP","AmmoMax50MP","AmmoMax100MP")) {
                            $el = $am.SelectSingleNode($tag)
                            if ($el) { $el.SetAttribute("value", "9999") }
                        }
                    }
                }
                if ((Patch-BulletWeaponsInDoc $dDoc) -gt 0) {
                    $s2Entry = $updRpf.Find("dlc_patch/$pack/setup2.xml")
                    $s2Bytes = if ($s2Entry) { $updRpf.Extract($s2Entry) } else { $r.Extract($r.Find("setup2.xml")) }
                    $s2Str = ([Text.Encoding]::UTF8.GetString($s2Bytes)).TrimStart([char]0xFEFF)
                    if ($s2Str -match '<deviceName>([^<]+)</deviceName>') {
                        $devName = $Matches[1].Trim()
                        $rawMount = "${devName}:/"
                        $mountDev = if ($canonMountKey.ContainsKey($rawMount)) { $canonMountKey[$rawMount] } else { $rawMount }
                        $folderNm = if ($canonMountDir.ContainsKey($rawMount)) { $canonMountDir[$rawMount] } else { [string]$folderOfMethod.Invoke($null, @($mountDev)) }
                        $relPath = $e.Path
                        $suiteRel = "gtavxr_content/suite/$folderNm/$relPath"
                        $localOut = Join-Path $stageDir "$($pack)_$(Split-Path $relPath -Leaf)"
                        [IO.File]::WriteAllBytes($localOut, (XmlToBytes $dDoc))
                        $fLen = (Get-Item $localOut).Length
                        $fRef = ($putFile.Invoke($blobs, @($localOut, $suiteRel))).psobject.BaseObject
                        $extraRefs.Add($fRef)
                        if (-not $canonMountKey.ContainsKey($mountDev)) { $extraManifestMounts[$mountDev] = $folderNm }
                        $extraManifestFileMap["$mountDev|$relPath"] = "F`t$mountDev`t$relPath`t$fLen`t0"
                    }
                }
            }
        }
    }
}

$rdr2CoreBytes = [IO.File]::ReadAllBytes((Join-Path $extraDir "core.ypt"))
$extraManifestMounts["platform:/"] = "platform"
foreach ($ptfxNm in @("ptfx.rpf", "ptfx_hi.rpf", "ptfx_lo.rpf")) {
    $origSub = $updRpf.OpenNested($updRpf.Find("x64/patch/data/effects/$ptfxNm"))
    $ptfxFiles = New-Object 'System.Collections.Generic.Dictionary[string,byte[]]'
    foreach ($pf in $origSub.Files()) {
        $ptfxFiles[$pf.Path] = if ($pf.Path -ieq "core.ypt") { $rdr2CoreBytes } else { $origSub.Extract($pf) }
    }
    $ptfxFiles["core.ypt"] = $rdr2CoreBytes
    $localPtfx = Join-Path $stageDir $ptfxNm
    [Rpf7ModPackBuilder]::BuildOpenRpf($localPtfx, $ptfxFiles)
    $ptfxLen = (Get-Item $localPtfx).Length
    $refPtfx = ($putFile.Invoke($blobs, @($localPtfx, "gtavxr_content/suite/platform/patch/data/effects/$ptfxNm"))).psobject.BaseObject
    $extraRefs.Add($refPtfx)
    $extraManifestFileMap["platform:/|patch/data/effects/$ptfxNm"] = "F`tplatform:/`tpatch/data/effects/$ptfxNm`t$ptfxLen`t0"
}

$fxc40Src = Join-Path $shaderDir "weapon_emissivestrong_alpha_win32_40.fxc"
$fxc40Len = (Get-Item $fxc40Src).Length
$refFxc40 = ($putFile.Invoke($blobs, @($fxc40Src, "gtavxr_content/suite/common/shaders/win32_40/weapon_emissivestrong_alpha.fxc"))).psobject.BaseObject
$extraManifestFileMap["common:/|shaders/win32_40/weapon_emissivestrong_alpha.fxc"] = "F`tcommon:/`tshaders/win32_40/weapon_emissivestrong_alpha.fxc`t$fxc40Len`t0"

$fxcFinalSrc = Join-Path $shaderDir "weapon_emissivestrong_alpha.fxc"
$fxcFinalLen = (Get-Item $fxcFinalSrc).Length
$refFxcFinal = ($putFile.Invoke($blobs, @($fxcFinalSrc, "gtavxr_content/suite/common/shaders/win32_40_final/weapon_emissivestrong_alpha.fxc"))).psobject.BaseObject
$extraManifestFileMap["common:/|shaders/win32_40_final/weapon_emissivestrong_alpha.fxc"] = "F`tcommon:/`tshaders/win32_40_final/weapon_emissivestrong_alpha.fxc`t$fxcFinalLen`t0"
$extraManifestFileMap["common:/|data/ai/weapons.meta"] = "F`tcommon:/`tdata/ai/weapons.meta`t$patchedBaseWepLen`t0"

$finalMounts = New-Object 'System.Collections.Generic.List[string]'
$seenMounts  = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($ln in $manLines) {
    if ($ln -match '^M\t([^\t]+)\t([^\t]+)$') { if ($seenMounts.Add($Matches[1])) { $finalMounts.Add($ln) } }
}
if ($seenMounts.Add("common:/")) { $finalMounts.Add("M`tcommon:/`tcommon") }
foreach ($kv in $extraManifestMounts.GetEnumerator()) {
    if ($seenMounts.Add($kv.Key)) { $finalMounts.Add("M`t$($kv.Key)`t$($kv.Value)") }
}

$finalFiles = New-Object 'System.Collections.Generic.List[string]'
$seenFiles  = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($ln in $manLines) {
    if ($ln -match '^F\t([^\t]+)\t([^\t]+)\t') {
        $fKey = "$($Matches[1])|$($Matches[2])"
        if ($extraManifestFileMap.ContainsKey($fKey)) {
            if ($seenFiles.Add($fKey)) { $finalFiles.Add($extraManifestFileMap[$fKey]) }
        } else {
            if ($seenFiles.Add($fKey)) { $finalFiles.Add($ln) }
        }
    }
}
foreach ($kv in $extraManifestFileMap.GetEnumerator()) {
    if ($seenFiles.Add($kv.Key)) { $finalFiles.Add($kv.Value) }
}

$outManLines = New-Object 'System.Collections.Generic.List[string]'
$outManLines.Add("GTAVXR_CONTENT 1")
foreach ($mLn in $finalMounts) { $outManLines.Add($mLn) }
foreach ($fLn in $finalFiles)  { $outManLines.Add($fLn) }

$newManTmp = Join-Path $stageDir "manifest.txt"
[IO.File]::WriteAllText($newManTmp, (($outManLines -join "`r`n") + "`r`n"), $utf8NoBom)
$refNewMan = ($putFile.Invoke($blobs, @($newManTmp, "gtavxr_content/suite/manifest.txt"))).psobject.BaseObject

$replaceMap = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
$replaceMap["gtavxr_content/suite/common/data/ai/weapons.meta"] = $refPatchedBaseWep
$replaceMap["gtavxr_content/suite/manifest.txt"] = $refNewMan
$replaceMap["gtavxr_content/suite/common/shaders/win32_40/weapon_emissivestrong_alpha.fxc"] = $refFxc40
$replaceMap["gtavxr_content/suite/common/shaders/win32_40_final/weapon_emissivestrong_alpha.fxc"] = $refFxcFinal
foreach ($er in $extraRefs) { $replaceMap[$er.path] = $er }

$newFiles = [Activator]::CreateInstance([Type]::GetType("System.Collections.Generic.List``1").MakeGenericType($asm.GetType("GtavxrSuite.FileRef")))
$addedPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($f in $builtMod.files) {
    $pStr = [string]$f.path
    if ($replaceMap.ContainsKey($pStr)) {
        if ($addedPaths.Add($pStr)) { $newFiles.Add($replaceMap[$pStr]) }
    } else {
        if ($addedPaths.Add($pStr)) { $newFiles.Add($f.psobject.BaseObject) }
    }
}
foreach ($kv in $replaceMap.GetEnumerator()) {
    if ($addedPaths.Add($kv.Key)) { $newFiles.Add($kv.Value) }
}
$builtMod.files = $newFiles
$saveMod.Invoke($lib, @($builtMod))

# 6. Apply GameLayer to GTA V & Verify 100% integrity!
Write-Host "  Применение слоя GTAVXR и модов к папке GTA V..." -ForegroundColor Yellow
$deployList = [Activator]::CreateInstance([Type]::GetType("System.Collections.Generic.List``1").MakeGenericType($asm.GetType("GtavxrSuite.ModManifest")))
$deployList.Add($cvrManifest)
$deployList.Add($sixManifest)
$deployList.Add($builtMod)
[void]$gl.GetType().GetMethod("Apply", [Reflection.BindingFlags]"Public,NonPublic,Instance").Invoke($gl, @($ver, $deployList, $null, $true, $null))
$verIssues = $gl.GetType().GetMethod("Verify", [Reflection.BindingFlags]"Public,NonPublic,Instance").Invoke($gl, @())
if ($verIssues.Count -ne 0) {
    throw "Ошибка проверки целостности GameLayer.Verify: $($verIssues.Count) несоответствий!"
}
Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "==================================================================" -ForegroundColor Green
Write-Host "  === УСТАНОВКА УСПЕШНО ЗАВЕРШЕНА! (GameLayer.Verify == 0) ===    " -ForegroundColor Green
Write-Host "  Теперь запустите GTAVXR.exe, выберите один из 2 профилей:       " -ForegroundColor Green
Write-Host "    1) VR 100% + Max Money (все пушки, скины, прицелы и деньги)   " -ForegroundColor White
Write-Host "    2) VR Story From Start (чистый сюжет GTA V с самого начала)   " -ForegroundColor White
Write-Host "  и нажмите Play!                                                 " -ForegroundColor Green
Write-Host "==================================================================" -ForegroundColor Green
