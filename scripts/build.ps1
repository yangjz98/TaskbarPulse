#Requires -Version 5.1
<#
.SYNOPSIS
    编译并打包 TaskbarPulse。

.DESCRIPTION
    默认做 self-contained 单文件发布（用户机器不需要装 .NET 运行时），
    产物在 dist\TaskbarPulse-<版本>-win-x64\ 下，并顺带压成 zip。

.PARAMETER Version
    版本号，默认取 Directory.Build.props 里的 Version。
.PARAMETER NoZip
    只发布目录，不压 zip。
.PARAMETER Installer
    额外构建安装包 TaskbarPulse-Setup-<版本>.exe（把 zip 内嵌进去的单文件向导）。
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [switch]$NoZip,
    [switch]$Installer
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $root 'src\TaskbarPulse.App\TaskbarPulse.App.csproj'
$distRoot = Join-Path $root 'dist'

if (-not $Version) {
    $props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
    if ($props -match '<Version>([^<]+)</Version>') { $Version = $Matches[1] } else { $Version = '0.1.0' }
}

$outDir = Join-Path $distRoot "TaskbarPulse-$Version-win-x64"
Write-Host "==> 清理 $outDir" -ForegroundColor Cyan
if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

Write-Host "==> 测试" -ForegroundColor Cyan
& dotnet test (Join-Path $root 'src\TaskbarPulse.Tests\TaskbarPulse.Tests.csproj') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "单元测试未通过，停止打包" }

Write-Host "==> 发布 $Version" -ForegroundColor Cyan
& dotnet publish $appProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:Version=$Version `
    -p:DebugType=none `
    -o $outDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "发布失败" }

Copy-Item (Join-Path $root 'README.md') $outDir -Force
Copy-Item (Join-Path $root 'LICENSE') $outDir -Force -ErrorAction SilentlyContinue

# 协议文档跟着发行包走：用户想给自己写的脚本接通知时，不用回仓库翻。
$docsDir = Join-Path $outDir 'docs'
New-Item -ItemType Directory -Path $docsDir -Force | Out-Null
$agentDoc = Join-Path $root 'docs\agent-events.md'
if (Test-Path $agentDoc) { Copy-Item $agentDoc $docsDir -Force }

if (-not $NoZip) {
    $zip = Join-Path $distRoot "TaskbarPulse-$Version-win-x64.zip"
    Write-Host "==> 压缩 $zip" -ForegroundColor Cyan
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zip
}

# 安装包：把上面那个 zip 作为嵌入资源编进一个自包含单文件向导。
# 单独做成 exe 是为了让用户"双击安装"而不是"解压到某个文件夹再去找 exe"。
if ($Installer) {
    if (-not (Test-Path $zip)) { throw "缺少 $zip，无法构建安装包（不要和 -NoZip 一起用）" }

    $setupProject = Join-Path $root 'src\TaskbarPulse.Setup\TaskbarPulse.Setup.csproj'
    $setupOut = Join-Path $distRoot 'setup'
    Write-Host "==> 构建安装包" -ForegroundColor Cyan
    if (Test-Path $setupOut) { Remove-Item $setupOut -Recurse -Force }

    & dotnet publish $setupProject `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:PayloadZip=$zip `
        -p:Version=$Version `
        -p:DebugType=none `
        -o $setupOut `
        --nologo
    if ($LASTEXITCODE -ne 0) { throw "安装包构建失败" }

    $setupExe = Join-Path $distRoot "TaskbarPulse-Setup-$Version.exe"
    if (Test-Path $setupExe) { Remove-Item $setupExe -Force }
    Copy-Item (Join-Path $setupOut 'TaskbarPulse-Setup.exe') $setupExe -Force
    Remove-Item $setupOut -Recurse -Force
    Write-Host "==> 安装包：$setupExe" -ForegroundColor Cyan
}

Write-Host "完成：$outDir" -ForegroundColor Green
