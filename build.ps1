<#
.SYNOPSIS
    Automated build, test, auto-versioning, size-optimized self-contained publish (Windows 10 21H2+),
    WiX MSI builder, and update.json manifest generator for 重影 (ChongYing).
.DESCRIPTION
    - Starting version is 1.10 (1.10.0); each subsequent build auto-increments (1.11, 1.12, ...).
    - Optimizes package size (no WinForms, no PDBs, zh-Hans only, no R2R bloat, high CAB compression).
    - Produces dist\ChongYing-v<Major>.<Minor>-win-x64.msi and updates update.json with SHA-256.
#>
param(
    [switch]$NoBump,
    [switch]$SkipTests,
    [string]$ReleaseNotes = "常规性能优化与体验改进"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$dotnetExe = "$env:USERPROFILE\.dotnet\dotnet.exe"
if (-not (Test-Path $dotnetExe)) { $dotnetExe = "dotnet" }
$wixExe = "$env:USERPROFILE\.dotnet\tools\wix.exe"
if (-not (Test-Path $wixExe)) { $wixExe = "wix" }

$env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
$env:PATH = "$env:USERPROFILE\.dotnet;$env:USERPROFILE\.dotnet\tools;$env:PATH"

# 1. Load & auto-increment version.json
$versionFile = Join-Path $root "version.json"
$verObj = Get-Content $versionFile -Raw | ConvertFrom-Json

if (-not ($verObj.PSObject.Properties.Name -contains "hasBuiltInitial")) {
    $verObj | Add-Member -NotePropertyName "hasBuiltInitial" -NotePropertyValue $false
}

if ($verObj.hasBuiltInitial -and -not $NoBump) {
    $verObj.minor = [int]$verObj.minor + 1
    $verObj.patch = 0
}

$major = [int]$verObj.major
$minor = [int]$verObj.minor
$patch = [int]$verObj.patch
$displayVer = "$major.$minor"
$msiVer = "$major.$minor.$patch"
$asmVer = "$major.$minor.$patch.0"
$tag = "v$displayVer"

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  正在构建 重影 $tag (MSI $msiVer)" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

$rcloneExe = Join-Path $root "engine\rclone.exe"
if (-not (Test-Path $rcloneExe)) {
    throw "缺少开源拷贝引擎 engine\rclone.exe，请先从 https://github.com/rclone/rclone/releases 下载 rclone-windows-amd64.zip 并放入 engine\ 目录。"
}

# 2. Run unit & E2E tests
if (-not $SkipTests) {
    Write-Host "[1/4] 运行单元测试与 rclone 校验端到端测试..." -ForegroundColor Yellow
    & $dotnetExe test LensOffload.sln -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "测试未通过！" }
}

# 3. Publish size-optimized self-contained win-x64 for Windows 10 21H2+
$publishDir = Join-Path $root "publish\win-x64"
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }

Write-Host "[2/4] 发布体积优化独立运行包 (win-x64, 兼容 Windows 10 21H2+)..." -ForegroundColor Yellow
& $dotnetExe publish "src\LensOffload.App\LensOffload.App.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$msiVer `
    -p:AssemblyVersion=$asmVer `
    -p:FileVersion=$asmVer `
    -p:PublishReadyToRun=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:SatelliteResourceLanguages=zh-Hans `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败！" }

# Strip any leftover PDB/XML doc files to keep MSI lean
Get-ChildItem -Path $publishDir -Include *.pdb,*.xml -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# Ensure engine\rclone.exe is present in publish output
if (-not (Test-Path (Join-Path $publishDir "engine\rclone.exe"))) {
    New-Item -ItemType Directory -Force -Path (Join-Path $publishDir "engine") | Out-Null
    Copy-Item $rcloneExe -Destination (Join-Path $publishDir "engine\rclone.exe") -Force
}

# 4. Build MSI installer via WiX v5 (high CAB compression)
$distDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$msiFileName = "ChongYing-$tag-win-x64.msi"
$msiOut = Join-Path $distDir $msiFileName
if (Test-Path $msiOut) { Remove-Item -Force $msiOut }

Write-Host "[3/4] 使用 WiX v5 打包高压缩 MSI 安装包..." -ForegroundColor Yellow
$wxsFile = Join-Path $root "installer\Package.wxs"
$iconFile = Join-Path $root "src\LensOffload.App\Assets\app.ico"
$pinScriptFile = Join-Path $root "installer\PinToStart.ps1"

& $wixExe build `
    $wxsFile `
    -arch x64 `
    -d "ProductVersion=$msiVer" `
    -d "PublishDir=$publishDir" `
    -d "IconPath=$iconFile" `
    -d "PinScriptPath=$pinScriptFile" `
    -o $msiOut
if ($LASTEXITCODE -ne 0) { throw "WiX MSI 打包失败！" }

# 4b. Also wrap MSI in a WiX Burn Setup.exe so Windows Explorer shows the exact 重影 logo on the installer file!
$balDll = "$env:USERPROFILE\.wix\local_ext\bal\wixext5\WixToolset.BootstrapperApplications.wixext.dll"
$bundleWxs = Join-Path $root "installer\Bundle.wxs"
$logo64 = Join-Path $root "installer\logo64.png"
if ((Test-Path $balDll) -and (Test-Path $bundleWxs) -and (Test-Path $logo64)) {
    $setupFileName = "ChongYing-$tag-win-x64-Setup.exe"
    $setupOut = Join-Path $distDir $setupFileName
    if (Test-Path $setupOut) { Remove-Item -Force $setupOut }
    Write-Host "[3b/4] 封装自带重影 Logo 图标的 Setup.exe 安装程序..." -ForegroundColor Yellow
    & $wixExe build `
        $bundleWxs `
        -ext $balDll `
        -arch x64 `
        -d "ProductVersion=$msiVer" `
        -d "IconPath=$iconFile" `
        -d "LogoPngPath=$logo64" `
        -d "MsiPath=$msiOut" `
        -o $setupOut
    if ($LASTEXITCODE -ne 0) { throw "WiX Setup.exe 封装失败！" }
}

# 5. Compute SHA-256 & write update.json for mirror-first auto-updater
$sha256 = (Get-FileHash -Path $msiOut -Algorithm SHA256).Hash.ToLowerInvariant()
$updateManifest = [ordered]@{
    version     = $msiVer
    tag         = $tag
    msiFileName = $msiFileName
    downloadUrl = "https://github.com/Jadis038/PhotoCopy/releases/download/$tag/$msiFileName"
    sha256      = $sha256
    notes       = $ReleaseNotes
}
$updateManifest | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $root "update.json") -Encoding UTF8

# 6. Persist version state so next build auto-increments
$verObj.hasBuiltInitial = $true
$verObj | ConvertTo-Json | Set-Content -Path $versionFile -Encoding UTF8

$msiInfo = Get-Item $msiOut
$sizeMb = [Math]::Round($msiInfo.Length / 1MB, 2)
Write-Host "[4/4] 构建成功！" -ForegroundColor Green
Write-Host "      MSI 路径: $($msiInfo.FullName)" -ForegroundColor Green
Write-Host "      文件大小: $sizeMb MB" -ForegroundColor Green
Write-Host "      SHA-256 : $sha256" -ForegroundColor Green
Write-Host "      当前版本: $tag (下次运行 .\build.ps1 将自动递增至 v$major.$($minor + 1))" -ForegroundColor Green
