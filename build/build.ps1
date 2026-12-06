# ======================================================================
#  GearScope - full build
#   1. publishes the app (self-contained, no .NET needed) -> build\out\app
#   2. adds the tools (HeadsetControl, from redist\)
#   3. compiles the installer (with PawnIO) -> build\out\GearScope-Setup-<version>.exe
#  The Rainmeter skins are no longer shipped (1.0.10): the app widgets replace them.
# ======================================================================
param(
    [switch]$NoInstaller,
    # delivered build: version +1 (1.0.6 -> 1.0.7), shown in the app and in Windows "Apps"
    [switch]$Bump
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
$app = Join-Path $out 'app'
$proj = Join-Path $root 'src\GearScope\GearScope.csproj'
New-Item -ItemType Directory -Force $out | Out-Null

# --- version ---
if ($Bump) {
    $txt = [IO.File]::ReadAllText($proj)
    $m = [regex]::Match($txt, '<Version>(\d+)\.(\d+)\.(\d+)</Version>')
    $new = "$($m.Groups[1].Value).$($m.Groups[2].Value).$([int]$m.Groups[3].Value + 1)"
    [IO.File]::WriteAllText($proj, $txt.Replace($m.Value, "<Version>$new</Version>"), (New-Object Text.UTF8Encoding($false)))
    Write-Host "      version $new"
}

# --- 1. publish ---
Write-Host '[1/3] Publish' -ForegroundColor Cyan
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
& dotnet publish $proj -c Release -r win-x64 --self-contained true -o $app -nologo -v q `
    -p:DebugType=none -p:GenerateDocumentationFile=false
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
Get-ChildItem $app -Include *.pdb, *.xml -Recurse | Remove-Item -Force
# debugger / crash-dump / HTTP3 / alternative GC files: never used by the app (about 10 MB)
foreach ($f in 'Microsoft.DiaSymReader.Native.amd64.dll', 'mscordaccore*.dll', 'mscordbi.dll', 'clrgc.dll', 'clrgcexp.dll', 'msquic.dll', 'createdump.exe') {
    Get-ChildItem $app -Filter $f | Remove-Item -Force
}

# --- 2. tools ---
Write-Host '[2/3] Tools' -ForegroundColor Cyan
New-Item -ItemType Directory -Force (Join-Path $app 'tools') | Out-Null
Copy-Item (Join-Path $root 'redist\headsetcontrol.exe') (Join-Path $app 'tools\')

# --- 3. installer ---
if ($NoInstaller) { return }
Write-Host '[3/3] Installer' -ForegroundColor Cyan
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup)' }
$ver = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
& $iscc /Q "/DAppVersion=$ver" (Join-Path $root 'installer\GearScope.iss')
if ($LASTEXITCODE -ne 0) { throw 'installer failed' }
Get-Item (Join-Path $out "GearScope-Setup-$ver.exe") | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
