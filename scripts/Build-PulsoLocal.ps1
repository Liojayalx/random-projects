<#
Builds the PULSO app (Pulso.exe) on this PC and opens it, without waiting for a full
GitHub build. It reuses the native parts (USB/video core, iUsbBridge, drivers) from a
PULSO portable ZIP that GitHub Actions already built, and compiles only the app.

Usage (PowerShell, no admin needed):
  powershell -ExecutionPolicy Bypass -File Build-PulsoLocal.ps1 [-PortableZip <path>] [-Branch <name>]
#>
param(
    [string]$PortableZip,
    [string]$Branch = 'claude/sweet-sagan-htu4sk',
    [string]$Root = (Join-Path $env:USERPROFILE 'PULSO')
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
function Step($text) { Write-Host "`n==> $text" -ForegroundColor Green }

New-Item -ItemType Directory -Force -Path $Root | Out-Null
$app = Join-Path $Root 'app'

# 1. Native parts: a portable build from GitHub Actions (only needed the first time).
if (-not (Test-Path (Join-Path $app 'iPhoneMirror.Core.dll'))) {
    if (-not $PortableZip) {
        $PortableZip = Get-ChildItem (Join-Path $env:USERPROFILE 'Downloads') -Filter 'Pulso-portable-win-x64*.zip' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $PortableZip -or -not (Test-Path $PortableZip)) {
        throw "Download 'Pulso-portable-win-x64' from https://github.com/Liojayalx/Spotify-/actions/runs/50726891748 (Artifacts) into Downloads, then run this again."
    }
    Step "Extracting native parts from $PortableZip"
    Expand-Archive -LiteralPath $PortableZip -DestinationPath $app -Force
    $inner = Get-ChildItem $app -Recurse -Filter 'iPhoneMirror.Core.dll' | Select-Object -First 1
    if (-not $inner) { throw 'That ZIP does not contain a PULSO portable build.' }
    if ($inner.DirectoryName -ne $app) {
        Get-ChildItem $inner.DirectoryName -Force | Move-Item -Destination $app -Force
    }
}

# 2. .NET 10 SDK (installed per-user into $Root\dotnet if missing).
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
$hasSdk = $dotnet -and ((& $dotnet --list-sdks) -match '^10\.0\.[3-9]')
if (-not $hasSdk) {
    Step 'Installing the .NET 10 SDK (per-user, one time)'
    $installer = Join-Path $Root 'dotnet-install.ps1'
    Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
    & $installer -Channel 10.0 -InstallDir (Join-Path $Root 'dotnet') -NoPath
    $dotnet = Join-Path $Root 'dotnet\dotnet.exe'
}

# 3. Latest PULSO source.
Step "Downloading PULSO source ($Branch)"
$zip = Join-Path $Root 'source.zip'
Invoke-WebRequest "https://codeload.github.com/Liojayalx/Spotify-/zip/refs/heads/$Branch" -OutFile $zip
$src = Join-Path $Root 'source'
if (Test-Path $src) { Remove-Item $src -Recurse -Force }
Expand-Archive -LiteralPath $zip -DestinationPath $src -Force
$repo = Get-ChildItem $src -Directory | Select-Object -First 1

# 4. Build only the app.
Step 'Building Pulso.exe (a few minutes the first time)'
$out = Join-Path $Root 'publish'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Push-Location $repo.FullName
try {
    & $dotnet publish 'src/App/iPhoneMirror.App.csproj' -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:NuGetAudit=false -o $out
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE). Send the lines above to Claude." }
} finally { Pop-Location }

# 5. Swap in the new Pulso.exe and open it.
Get-Process Pulso -ErrorAction SilentlyContinue | Stop-Process -Force
Copy-Item (Join-Path $out 'Pulso.exe') (Join-Path $app 'Pulso.exe') -Force
Step "Opening $app\Pulso.exe"
Start-Process (Join-Path $app 'Pulso.exe') -WorkingDirectory $app
