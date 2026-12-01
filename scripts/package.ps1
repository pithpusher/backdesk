# Publishes backdesk (self-contained, win-x64, single file) to artifacts\publish, zips it, and writes SHA256SUMS.txt.
# The fixture exe is never shipped. Set NUGET_PACKAGES beforehand to use a package cache outside the default location.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
$zip = Join-Path $artifacts 'backdesk-win-x64.zip'
$sums = Join-Path $artifacts 'SHA256SUMS.txt'

if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
New-Item -ItemType Directory -Force -Path $publish | Out-Null

dotnet publish (Join-Path $root 'src\Backdesk.Cli\Backdesk.Cli.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$files = Get-ChildItem -Path $publish -File | Where-Object { $_.Name -notlike 'backdesk-fixture*' }
if (-not ($files | Where-Object Name -eq 'backdesk.exe')) { throw 'backdesk.exe missing from the publish output' }

if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path $files.FullName -DestinationPath $zip

$lines = foreach ($f in @($zip) + $files.FullName) {
    $hash = (Get-FileHash -Algorithm SHA256 -Path $f).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $f)"
}
Set-Content -Path $sums -Value $lines -Encoding ascii
Write-Host "Packaged $($files.Count) file(s) into $zip"
Get-Content $sums | Write-Host
