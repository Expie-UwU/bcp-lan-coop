param(
    [string]$GameDir = "",
    [switch]$Package,
    [switch]$Test
)

$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent $MyInvocation.MyCommand.Path

if ([string]::IsNullOrWhiteSpace($GameDir)) {
    if (-not [string]::IsNullOrWhiteSpace($env:BCP_GAME_DIR)) {
        $GameDir = $env:BCP_GAME_DIR
    } else {
        $Candidates = @(
            "D:/SteamLibrary/steamapps/common/Bridge Constructor Portal",
            "C:/Program Files (x86)/Steam/steamapps/common/Bridge Constructor Portal",
            "C:/SteamLibrary/steamapps/common/Bridge Constructor Portal",
            "E:/SteamLibrary/steamapps/common/Bridge Constructor Portal"
        )
        foreach ($c in $Candidates) {
            if (Test-Path (Join-Path $c "Bridge_Constructor_Portal_Data/Managed/Assembly-CSharp.dll")) {
                $GameDir = $c
                break
            }
        }
    }
}

if ([string]::IsNullOrWhiteSpace($GameDir) -or -not (Test-Path $GameDir)) {
    throw "Bridge Constructor Portal directory not found. Pass -GameDir '<path>' or set BCP_GAME_DIR."
}

$BepCore = Join-Path $GameDir "BepInEx/core"
$Corlib = Join-Path $GameDir "BepInEx/unstripped_corlib"
$Managed = Join-Path $GameDir "Bridge_Constructor_Portal_Data/Managed"
$Csc = "C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
if (-not (Test-Path $Csc)) {
    throw "csc.exe not found at $Csc"
}

$OutDir = Join-Path $ProjectDir "bin"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDll = Join-Path $OutDir "BcpLanCoop.dll"

$Sources = @(
    Get-ChildItem -Path (Join-Path $ProjectDir "src") -Filter "*.cs" -Recurse |
        Sort-Object FullName |
        ForEach-Object { $_.FullName }
)
if ($Sources.Count -eq 0) {
    throw "No .cs source files found under $(Join-Path $ProjectDir 'src')"
}

$Refs = @(
    (Join-Path $Corlib "mscorlib.dll"),
    (Join-Path $Corlib "System.dll"),
    (Join-Path $Corlib "System.Core.dll"),
    (Join-Path $BepCore "BepInEx.Core.dll"),
    (Join-Path $BepCore "BepInEx.Unity.Mono.dll"),
    (Join-Path $BepCore "0Harmony.dll"),
    (Join-Path $Managed "Assembly-CSharp.dll"),
    (Join-Path $Managed "Assembly-CSharp-firstpass.dll"),
    (Join-Path $Managed "BridgeBuilderProtocolBuffersModel.dll"),
    (Join-Path $Managed "BridgeConstructorSerializer.dll"),
    (Join-Path $Managed "ClockStone.StandardScripts.dll"),
    (Join-Path $Managed "Clockstone.FileSystem.dll"),
    (Join-Path $Managed "protobuf-net.dll"),
    (Join-Path $Managed "UnityEngine.dll"),
    (Join-Path $Managed "UnityEngine.CoreModule.dll"),
    (Join-Path $Managed "UnityEngine.AudioModule.dll"),
    (Join-Path $Managed "UnityEngine.IMGUIModule.dll"),
    (Join-Path $Managed "UnityEngine.InputLegacyModule.dll"),
    (Join-Path $Managed "UnityEngine.ImageConversionModule.dll"),
    (Join-Path $Managed "UnityEngine.TextRenderingModule.dll"),
    (Join-Path $Managed "UnityEngine.UIModule.dll"),
    (Join-Path $Managed "UnityEngine.UI.dll"),
    (Join-Path $Managed "Unity.TextMeshPro.dll")
)

$ArgsList = @(
    "/nologo",
    "/nostdlib+",
    "/noconfig",
    "/target:library",
    "/platform:anycpu",
    "/optimize+",
    "/debug:pdbonly",
    "/warn:4",
    "/langversion:5",
    "/out:$OutDll"
)

foreach ($r in $Refs) {
    if (-not (Test-Path $r)) {
        throw "Missing reference assembly: $r"
    }
    $ArgsList += "/r:$r"
}

$ArgsList += $Sources

& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

Write-Host "Built $OutDll successfully."

if ($Test) {
    $TestSource = Join-Path $ProjectDir "tests/BcpLanCoop.Tests.cs"
    if (-not (Test-Path $TestSource)) {
        throw "Test source not found: $TestSource"
    }

    $TestExe = Join-Path $OutDir "BcpLanCoop.Tests.exe"
    $TestPdb = Join-Path $OutDir "BcpLanCoop.Tests.pdb"
    $TestArgs = @(
        "/nologo",
        "/nostdlib+",
        "/noconfig",
        "/target:exe",
        "/platform:anycpu",
        "/debug:pdbonly",
        "/warn:4",
        "/langversion:5",
        "/out:$TestExe",
        "/r:$OutDll"
    )
    foreach ($r in $Refs) {
        $TestArgs += "/r:$r"
    }
    $TestArgs += $TestSource

    try {
        & $Csc @TestArgs
        if ($LASTEXITCODE -ne 0) {
            throw "Test compilation failed with exit code $LASTEXITCODE"
        }

        & $TestExe $OutDir $Managed $BepCore
        if ($LASTEXITCODE -ne 0) {
            throw "Tests failed with exit code $LASTEXITCODE"
        }
        Write-Host "All tests passed."
    } finally {
        if (Test-Path $TestExe) { Remove-Item -Force $TestExe -ErrorAction SilentlyContinue }
        if (Test-Path $TestPdb) { Remove-Item -Force $TestPdb -ErrorAction SilentlyContinue }
    }
}

if ($Package) {
    $PluginCsPath = Join-Path $ProjectDir "src/Plugin.cs"
    $PluginCs = Get-Content $PluginCsPath -Raw
    if ($PluginCs -match 'PluginVersion\s*=\s*"([^"]+)"') {
        $Version = $Matches[1]
    } else {
        throw "Failed to parse PluginVersion from $PluginCsPath"
    }

    $DistDir = Join-Path $ProjectDir "dist"
    New-Item -ItemType Directory -Force -Path $DistDir | Out-Null
    $StageDir = Join-Path $DistDir "_stage"
    if (Test-Path $StageDir) {
        Remove-Item -Recurse -Force $StageDir
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $StageDir "BepInEx/plugins") | Out-Null

    foreach ($rootFile in @(".doorstop_version", "doorstop_config.ini", "winhttp.dll")) {
        $srcFile = Join-Path $GameDir $rootFile
        if (-not (Test-Path $srcFile)) {
            throw "Missing BepInEx Doorstop file in game directory: $srcFile"
        }
        Copy-Item $srcFile (Join-Path $StageDir $rootFile)
    }

    Copy-Item -Recurse (Join-Path $GameDir "BepInEx/core") (Join-Path $StageDir "BepInEx/core")
    Copy-Item -Recurse (Join-Path $GameDir "BepInEx/unstripped_corlib") (Join-Path $StageDir "BepInEx/unstripped_corlib")
    Copy-Item $OutDll (Join-Path $StageDir "BepInEx/plugins/BcpLanCoop.dll")
    Copy-Item (Join-Path $ProjectDir "README_COOP.txt") (Join-Path $StageDir "README_COOP.txt")

    $ZipPath = Join-Path $DistDir ("BCP_LAN_Coop_Mod_v" + $Version + ".zip")
    if (Test-Path $ZipPath) {
        Remove-Item -Force $ZipPath
    }
    Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath
    Remove-Item -Recurse -Force $StageDir
    Write-Host "Packaged $ZipPath successfully."
}
