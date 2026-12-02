param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [switch]$FrameworkDependent,
    [switch]$PackageZip
)

$ErrorActionPreference = "Stop"

function Invoke-Checked {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $FilePath $($Arguments -join ' ')"
    }
}

function Find-CMake {
    $cmd = Get-Command cmake.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe",
        "C:\Program Files\Microsoft Visual Studio\18\Professional\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe",
        "C:\Program Files\Microsoft Visual Studio\18\Enterprise\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
    )
    foreach ($p in $candidates) {
        if (Test-Path $p) { return $p }
    }
    throw "cmake.exe not found. Please install CMake or Visual Studio C++ CMake tools."
}

function Find-VsGenerator {
    if (Test-Path "C:\Program Files\Microsoft Visual Studio\18") {
        return "Visual Studio 18 2026"
    }
    if (Test-Path "C:\Program Files\Microsoft Visual Studio\2022") {
        return "Visual Studio 17 2022"
    }
    throw "No supported Visual Studio installation (2026 / 2022) found."
}

$Root = $PSScriptRoot
$NativeSrc = Join-Path $Root "src\native"
$SlnPath = Join-Path $Root "src\dotnet\AnyFontUnity.sln"
$UiCsproj = Join-Path $Root "src\dotnet\AnyFontUnity.UI\AnyFontUnity.UI.csproj"
$DistDir = Join-Path $Root "dist\AnyFontUnity"

$CMake = Find-CMake
$Generator = Find-VsGenerator

Write-Host "=== AnyFontUnity Build Pipeline ($Configuration) ===" -ForegroundColor Cyan
Write-Host "CMake:     $CMake"
Write-Host "Generator: $Generator"

foreach ($arch in @(
    @{ Name = "x64"; VsArch = "x64"; BuildDir = (Join-Path $Root "build\native-x64") },
    @{ Name = "x86"; VsArch = "Win32"; BuildDir = (Join-Path $Root "build\native-x86") }
)) {
    Write-Host "`n--- Building Native ($($arch.Name)) ---" -ForegroundColor Yellow
    Invoke-Checked $CMake @("-S", $NativeSrc, "-B", $arch.BuildDir, "-G", $Generator, "-A", $arch.VsArch)
    Invoke-Checked $CMake @("--build", $arch.BuildDir, "--config", $Configuration, "--parallel")
}

Write-Host "`n--- Building & Testing .NET Solution ---" -ForegroundColor Yellow
Invoke-Checked "dotnet" @("build", $SlnPath, "-c", $Configuration)
Invoke-Checked "dotnet" @("test", $SlnPath, "-c", $Configuration, "--no-build")

$publishModeLabel = if ($FrameworkDependent) { "Framework-Dependent" } else { "Self-Contained win-x64" }
Write-Host "`n--- Publishing Distribution Layout ($publishModeLabel) ---" -ForegroundColor Yellow
if (Test-Path $DistDir) {
    Remove-Item -Recurse -Force $DistDir
}
if ($FrameworkDependent) {
    Invoke-Checked "dotnet" @("publish", $UiCsproj, "-c", $Configuration, "--no-self-contained", "-p:DebugType=None", "-p:DebugSymbols=false", "-o", $DistDir)
}
else {
    Invoke-Checked "dotnet" @(
        "publish", $UiCsproj,
        "-c", $Configuration,
        "-r", "win-x64",
        "--self-contained", "true",
        "-p:PublishSingleFile=true",
        "-p:EnableCompressionInSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=false",
        "-p:DebugType=None",
        "-p:DebugSymbols=false",
        "-o", $DistDir
    )
}

$dllCopies = @(
    @{ Src = "build\native-x64\$Configuration\version.dll";         Dst = "core\proxy\x64\version.dll" },
    @{ Src = "build\native-x86\$Configuration\version.dll";         Dst = "core\proxy\x86\version.dll" },
    @{ Src = "build\native-x64\$Configuration\winhttp.dll";         Dst = "core\proxy\x64\winhttp.dll" },
    @{ Src = "build\native-x86\$Configuration\winhttp.dll";         Dst = "core\proxy\x86\winhttp.dll" },
    @{ Src = "build\native-x64\$Configuration\afu_core_il2cpp.dll"; Dst = "core\il2cpp\x64\afu_core_il2cpp.dll" },
    @{ Src = "build\native-x86\$Configuration\afu_core_il2cpp.dll"; Dst = "core\il2cpp\x86\afu_core_il2cpp.dll" },
    @{ Src = "build\native-x64\$Configuration\afu_core_mono.dll";   Dst = "core\mono\x64\afu_core_mono.dll" },
    @{ Src = "build\native-x86\$Configuration\afu_core_mono.dll";   Dst = "core\mono\x86\afu_core_mono.dll" }
)

foreach ($item in $dllCopies) {
    $srcPath = Join-Path $Root $item.Src
    $dstPath = Join-Path $DistDir $item.Dst
    New-Item -ItemType Directory -Force -Path (Split-Path $dstPath -Parent) | Out-Null
    Copy-Item -Path $srcPath -Destination $dstPath -Force
}

foreach ($folder in @("fonts", "cache", "profiles", "config", "logs")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $DistDir $folder) | Out-Null
}

Write-Host "`n=== Distribution Artifacts ===" -ForegroundColor Green
Get-ChildItem -Path (Join-Path $DistDir "core") -Recurse -File |
    Select-Object @{N='RelativePath';E={$_.FullName.Substring($DistDir.Length + 1)}}, Length |
    Format-Table -AutoSize

$exeInfo = Get-Item (Join-Path $DistDir "AnyFontUnity.exe")
$exeMb = [math]::Round($exeInfo.Length / 1MB, 2)
Write-Host ("Entry EXE: AnyFontUnity.exe ({0} MB, {1})" -f $exeMb, $publishModeLabel) -ForegroundColor Cyan

if ($PackageZip) {
    $buildInfoPath = Join-Path $Root "src\dotnet\AnyFontUnity.Core\BuildInfo.cs"
    $buildInfoRaw = Get-Content $buildInfoPath -Raw -Encoding UTF8
    $verMatch = [regex]::Match($buildInfoRaw, 'Version\s*=\s*"([^"]+)"')
    $appVersion = if ($verMatch.Success) { $verMatch.Groups[1].Value } else { "2.0.0" }
    $archSuffix = if ($FrameworkDependent) { "win-x64-framework-dependent" } else { "win-x64-portable" }

    $zipName = "AnyFontUnity-v$appVersion-$archSuffix.zip"
    $zipPath = Join-Path $Root "dist\$zipName"
    $shaPath = "$zipPath.sha256"
    $stageRoot = Join-Path $Root "dist\_package_stage"
    $stageAppDir = Join-Path $stageRoot "AnyFontUnity"

    if (Test-Path $stageRoot) { Remove-Item -Recurse -Force $stageRoot }
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    if (Test-Path $shaPath) { Remove-Item -Force $shaPath }

    New-Item -ItemType Directory -Force -Path $stageAppDir | Out-Null

    Get-ChildItem -Path $DistDir -File | Where-Object { $_.Extension -ne ".pdb" } | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $stageAppDir $_.Name) -Force
    }

    foreach ($subDir in @("core", "locales")) {
        $srcSub = Join-Path $DistDir $subDir
        if (Test-Path $srcSub) {
            Copy-Item -Path $srcSub -Destination (Join-Path $stageAppDir $subDir) -Recurse -Force
        }
    }

    foreach ($docFile in @("README.md", "LICENSE")) {
        $srcDoc = Join-Path $Root $docFile
        if (Test-Path $srcDoc) {
            Copy-Item -Path $srcDoc -Destination (Join-Path $stageAppDir $docFile) -Force
        }
    }

    foreach ($emptyFolder in @("fonts", "cache", "profiles", "config", "logs")) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stageAppDir $emptyFolder) | Out-Null
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stageAppDir,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $true
    )

    $hashHex = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path $shaPath -Value "$hashHex  $zipName" -Encoding UTF8
    Remove-Item -Recurse -Force $stageRoot

    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    Write-Host ("Release ZIP: dist\{0} ({1} MB) | SHA256: {2}" -f $zipName, $zipMb, $hashHex) -ForegroundColor Green
}

Write-Host "=== BUILD SUCCEEDED ===" -ForegroundColor Green
