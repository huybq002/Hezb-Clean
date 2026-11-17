$root = 'H:\Hezb\Hezb-cleaning'
$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet'
$env:NUGET_PACKAGES = Join-Path $root '.nuget\packages'
$env:TEMP = Join-Path $root '.tmp'
$env:TMP = Join-Path $root '.tmp'

New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:TEMP | Out-Null

dotnet build (Join-Path $root 'HezbClean.sln') @args
