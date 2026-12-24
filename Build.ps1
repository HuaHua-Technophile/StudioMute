#Requires -Version 7.0
[CmdletBinding()]
param([string]$MidiPackage)
$ErrorActionPreference = 'Stop'
$env:CARGO_TARGET_DIR = Join-Path $env:TEMP 'StudioMute-target'
$dir = Join-Path $PSScriptRoot 'dist'
$agent = Join-Path $PSScriptRoot 'agent'
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    $env:Path = "$HOME\.cargo\bin;$env:Path"
}
$bin = Convert-Path "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\BrechtSanders.WinLibs.POSIX.MSVCRT_*\mingw64\bin" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($bin) { $env:Path = "$bin;$env:Path" }
# Avoid embedding the build user's home directory and source checkout paths.
$env:CARGO_ENCODED_RUSTFLAGS = (@("--remap-path-prefix=$HOME=/home/builder","--remap-path-prefix=$PSScriptRoot=/src/StudioMute") -join [char]31)
Push-Location "$PSScriptRoot\core"
try {
    cargo test --locked
    if ($LASTEXITCODE) { throw "Rust tests failed" }
    cargo build --locked --release
    if ($LASTEXITCODE) { throw "Rust build failed" }
} finally { Pop-Location }
dotnet publish "$PSScriptRoot\ui\StudioMute.Settings.csproj" -c Release --no-self-contained -o $dir -p:DebugType=None
if ($LASTEXITCODE) { throw "WinUI publish failed" }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/win32icon:$PSScriptRoot\assets\StudioMute.ico" /platform:x64 /r:System.ServiceProcess.dll "/out:$dir\StudioMute.Startup.exe" "$PSScriptRoot\startup\Startup.cs"
if ($LASTEXITCODE) { throw "Startup helper build failed" }
Copy-Item "$PSScriptRoot\assets\StudioMute.ico","$PSScriptRoot\assets\StudioMute.png","$PSScriptRoot\LICENSE","$PSScriptRoot\README.md" $dir -Force
$built = "$env:CARGO_TARGET_DIR\release\studiomute-core.exe"
if (!(Test-Path "$dir\studiomute-core.exe") -or (Get-FileHash $built).Hash -ne (Get-FileHash "$dir\studiomute-core.exe").Hash) { Copy-Item $built $dir -Force }
& "$PSScriptRoot\Prepare-Midi.ps1" -Destination $dir -Package $MidiPackage
New-Item -ItemType Directory -Path $agent -Force | Out-Null
foreach ($name in 'studiomute-core.exe','Windows.Devices.Midi2.dll','Windows.Devices.Midi2.LICENSE.txt') {
    Copy-Item -LiteralPath (Join-Path $dir $name) -Destination $agent -Force
}
Write-Output "Launch $dir\StudioMute.Settings.exe"
