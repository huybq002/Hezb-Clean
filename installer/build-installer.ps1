<#
.SYNOPSIS
    Publishes Hezb Cleaner (self-contained win-x64, single file) and compiles the
    Inno Setup installer.

.EXAMPLE
    .\installer\build-installer.ps1
    .\installer\build-installer.ps1 -Iscc 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
#>
param(
    [string]$Iscc = '',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\HezbClean.App\HezbClean.App.csproj'
$publishDir = Join-Path $repo 'release\publish'
$outputDir = Join-Path $repo 'release\installer'

function Find-Iscc {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    # winget/custom installs: read the location from the uninstall entry.
    $keys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
            'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
            'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    Get-ItemProperty $keys -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like 'Inno Setup*' -and $_.InstallLocation } |
        ForEach-Object { $candidates += (Join-Path $_.InstallLocation 'ISCC.exe') }
    return $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $Iscc) { $Iscc = Find-Iscc }
if (-not $Iscc -or -not (Test-Path $Iscc)) {
    throw 'ISCC.exe not found. Install Inno Setup 6 or pass -Iscc <path>.'
}

# One source for the version: Directory.Build.props.
[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'No <Version> in Directory.Build.props.' }

Write-Host "Publishing $version to $publishDir"
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
# Folder publish, not single-file: App publishes the elevated helper and the link
# launcher into the same folder, so all three share one .NET runtime and start
# without unpacking a bundle first.
dotnet publish $project -c $Configuration -r win-x64 --self-contained true `
    -o $publishDir -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
foreach ($required in 'HezbClean.App.exe', 'HezbClean.Elevated.exe', 'HezbClean.Link.exe') {
    if (-not (Test-Path (Join-Path $publishDir $required))) { throw "publish is missing $required" }
}

Write-Host "Compiling installer with $Iscc"
& $Iscc "/DAppVersion=$version" "/DPublishDir=$publishDir" "/DOutputDir=$outputDir" `
    (Join-Path $PSScriptRoot 'HezbClean.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

Get-ChildItem $outputDir -Filter '*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
    ForEach-Object { Write-Host ("Installer: {0} ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB)) }
