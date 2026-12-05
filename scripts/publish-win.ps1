# 发布 Windows 自包含单文件（桌面端 + CLI）
# 用法: powershell -ExecutionPolicy Bypass -File scripts/publish-win.ps1
param(
    [string]$Runtime = "win-x64",
    [string]$Output = "dist/win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Write-Host "发布桌面端 -> $Output" -ForegroundColor Cyan
dotnet publish (Join-Path $root "src/PgSave.Desktop/PgSave.Desktop.csproj") `
    -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -o (Join-Path $root $Output)

Write-Host "发布 CLI -> $Output/cli" -ForegroundColor Cyan
dotnet publish (Join-Path $root "src/PgSave.Cli/PgSave.Cli.csproj") `
    -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -o (Join-Path $root "$Output/cli")

Write-Host "完成：" -ForegroundColor Green
Get-ChildItem (Join-Path $root $Output) -Filter *.exe -Recurse |
    Select-Object FullName, @{ Name = "MB"; Expression = { [math]::Round($_.Length / 1MB, 1) } }
