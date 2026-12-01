# Installs backdesk for the current Windows user. No admin rights needed.
#
#   irm https://raw.githubusercontent.com/pithpusher/backdesk/main/scripts/install.ps1 | iex
#
# Downloads the newest release zip and SHA256SUMS.txt from GitHub, checks the zip's SHA-256,
# unpacks backdesk.exe into %LOCALAPPDATA%\Programs\backdesk, adds that folder to your user PATH
# and runs `backdesk doctor`. Uninstall:
#
#   & ([scriptblock]::Create((irm https://raw.githubusercontent.com/pithpusher/backdesk/main/scripts/install.ps1))) -Uninstall
#
# Options: -Version v0.2.0 (default: latest release), -InstallDir <folder>, -NoPath, -NoDoctor, -Uninstall.
param(
    [string]$Version = 'latest',
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\backdesk'),
    [switch]$NoPath,
    [switch]$NoDoctor,
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'  # Invoke-WebRequest is very slow with the progress bar on Windows PowerShell 5.1
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$repo = 'pithpusher/backdesk'

function Get-UserPath { [Environment]::GetEnvironmentVariable('Path', 'User') }
function Set-UserPath([string]$value) { [Environment]::SetEnvironmentVariable('Path', $value, 'User') }
function Test-OnPath([string]$dir) { (Get-UserPath) -split ';' | Where-Object { $_.TrimEnd('\') -ieq $dir.TrimEnd('\') } }
# Any running copy (daemon, MCP server, viewer) locks the exe. Ask the daemon to stop, wait up to 5 s, then end what is left.
function Stop-Backdesk([string]$exe) {
    if (-not (Test-Path $exe)) { return }
    & $exe daemon-stop 2>$null | Out-Null
    $running = { Get-Process backdesk -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exe } }
    $deadline = (Get-Date).AddSeconds(5)
    while ((& $running) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    & $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}

if ($Uninstall) {
    $exe = Join-Path $InstallDir 'backdesk.exe'
    Stop-Backdesk $exe
    if (Test-Path $InstallDir) { Remove-Item -Recurse -Force $InstallDir }
    if (Test-OnPath $InstallDir) {
        Set-UserPath ((((Get-UserPath) -split ';') | Where-Object { $_ -and $_.TrimEnd('\') -ine $InstallDir.TrimEnd('\') }) -join ';')
    }
    Write-Host "Removed $InstallDir and its PATH entry. Session data in %LOCALAPPDATA%\backdesk was left in place."
    return
}

if (-not [Environment]::Is64BitOperatingSystem -or $env:PROCESSOR_ARCHITECTURE -eq 'ARM64') {
    throw 'backdesk ships for Windows x64 only. ARM64 is untested.'
}

# releases/latest skips prereleases, so ask the API for the newest published release of any kind.
if ($Version -eq 'latest') { $Version = (Invoke-RestMethod -UseBasicParsing "https://api.github.com/repos/$repo/releases?per_page=1")[0].tag_name }
$base = "https://github.com/$repo/releases/download/$Version"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("backdesk-install-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    Write-Host "Downloading backdesk ($Version) from github.com/$repo ..."
    $zip = Join-Path $tmp 'backdesk-win-x64.zip'
    $sums = Join-Path $tmp 'SHA256SUMS.txt'
    Invoke-WebRequest -UseBasicParsing -Uri "$base/backdesk-win-x64.zip" -OutFile $zip
    Invoke-WebRequest -UseBasicParsing -Uri "$base/SHA256SUMS.txt" -OutFile $sums

    $expected = (Get-Content $sums | Where-Object { $_ -match '\s\*?backdesk-win-x64\.zip$' } | Select-Object -First 1) -replace '\s.*$', ''
    $actual = (Get-FileHash -Algorithm SHA256 -Path $zip).Hash.ToLowerInvariant()
    if (-not $expected -or $expected.ToLowerInvariant() -ne $actual) {
        throw "Checksum mismatch for backdesk-win-x64.zip (expected '$expected', got '$actual'). Nothing was installed."
    }
    Write-Host "SHA-256 verified: $actual"

    $existing = Join-Path $InstallDir 'backdesk.exe'
    Stop-Backdesk $existing
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Expand-Archive -Path $zip -DestinationPath $InstallDir -Force
    $exe = Join-Path $InstallDir 'backdesk.exe'
    Write-Host "Installed $exe"
} finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}

if (-not $NoPath -and -not (Test-OnPath $InstallDir)) {
    $current = Get-UserPath
    Set-UserPath ((@($current.TrimEnd(';'), $InstallDir) | Where-Object { $_ }) -join ';')
    Write-Host "Added $InstallDir to your user PATH. Open a new terminal to use 'backdesk' by name."
}
$env:Path = "$env:Path;$InstallDir"

if (-not $NoDoctor) {
    Write-Host "`nRunning backdesk doctor ..."
    & $exe doctor
}

Write-Host @"

Next, connect an agent (copy one line):
  Codex:       codex mcp add backdesk -- "$exe" mcp
  Claude Code: claude mcp add --transport stdio backdesk -- "$exe" mcp
Docs: https://pithpusher.github.io/backdesk/
"@
