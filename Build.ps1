#Requires -Version 7.0
[CmdletBinding()]
param([string]$MidiPackage)
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot 'dist'
$agent = Join-Path $PSScriptRoot 'agent'
$stage = Join-Path $env:TEMP ('StudioMute-publish-' + [guid]::NewGuid().ToString('N'))
$originalPath = $env:Path
$originalTarget = $env:CARGO_TARGET_DIR
$originalFlags = $env:CARGO_ENCODED_RUSTFLAGS
try {
    [void](New-Item -ItemType Directory -Path $stage)
    $env:CARGO_TARGET_DIR = Join-Path $env:TEMP 'StudioMute-target'
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        $env:Path = "$HOME\.cargo\bin;$env:Path"
    }
    $bin = Convert-Path "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\BrechtSanders.WinLibs.POSIX.MSVCRT_*\mingw64\bin" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($bin) { $env:Path = "$bin;$env:Path" }
    $env:CARGO_ENCODED_RUSTFLAGS = (@("--remap-path-prefix=$HOME=/home/builder","--remap-path-prefix=$PSScriptRoot=/src/StudioMute") -join [char]31)
    Push-Location "$PSScriptRoot\core"
    try {
        cargo test --locked
        if ($LASTEXITCODE) { throw "Rust tests failed" }
        cargo build --locked --release
        if ($LASTEXITCODE) { throw "Rust build failed" }
    } finally { Pop-Location }
    dotnet publish "$PSScriptRoot\ui\StudioMute.Settings.csproj" -c Release --no-self-contained -o $stage -p:DebugType=None
    if ($LASTEXITCODE) { throw "WinUI publish failed" }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/win32icon:$PSScriptRoot\assets\StudioMute.ico" /platform:x64 /r:System.ServiceProcess.dll "/out:$stage\StudioMute.Startup.exe" "$PSScriptRoot\startup\Startup.cs"
    if ($LASTEXITCODE) { throw "Startup helper build failed" }
    Copy-Item -LiteralPath "$PSScriptRoot\assets\StudioMute.ico","$PSScriptRoot\assets\StudioMute.png","$PSScriptRoot\LICENSE","$PSScriptRoot\README.md","$env:CARGO_TARGET_DIR\release\studiomute-core.exe" -Destination $stage
    if (!$MidiPackage -and (Test-Path -LiteralPath "$dir\Windows.Devices.Midi2.dll" -PathType Leaf)) {
        Copy-Item -LiteralPath "$dir\Windows.Devices.Midi2.dll" -Destination $stage
    }
    & "$PSScriptRoot\Prepare-Midi.ps1" -Destination $stage -Package $MidiPackage

    # The installer and portable ZIP consume the same reviewed, flat file list.
    $allowed = @(Get-Content -LiteralPath "$PSScriptRoot\StudioMute.iss" | ForEach-Object {
        if ($_ -match '^Source: "dist\\([a-zA-Z0-9_.-]+)";') { $Matches[1] }
    })
    if (!$allowed.Count) { throw 'No installer payload' }
    $changes = @(Compare-Object $allowed @(Get-ChildItem -LiteralPath $stage -Force | ForEach-Object Name))
    if ($changes.Count) { throw "Review installer file list: $($changes.InputObject -join ', ')" }
    foreach ($destination in $dir,$agent) {
        [void](New-Item -ItemType Directory -Path $destination -Force)
        if ((Get-Item -LiteralPath $destination).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked output: $destination" }
    }
    foreach ($name in $allowed) {
        $file = Join-Path $stage $name
        $hash = (Get-FileHash -LiteralPath $file).Hash
        $targets = @($dir)
        if ($name -in 'studiomute-core.exe','Windows.Devices.Midi2.dll','Windows.Devices.Midi2.LICENSE.txt') { $targets += $agent }
        foreach ($destination in $targets) {
            $out = Join-Path $destination $name
            if (Test-Path -LiteralPath $out) {
                $item = Get-Item -LiteralPath $out -Force
                if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked output: $out" }
                if ((Get-FileHash -LiteralPath $out).Hash -eq $hash) { continue }
            }
            Copy-Item -LiteralPath $file -Destination $out -Force
            if ((Get-FileHash -LiteralPath $out).Hash -ne $hash) { throw "Output mismatch: $name" }
        }
    }
    Write-Output "Launch $dir\StudioMute.Settings.exe"
} finally {
    $env:Path = $originalPath
    $env:CARGO_TARGET_DIR = $originalTarget
    $env:CARGO_ENCODED_RUSTFLAGS = $originalFlags
    if (Test-Path -LiteralPath $stage) {
        Get-ChildItem -LiteralPath $stage -File -Force | Remove-Item -Force
        if (!(Get-ChildItem -LiteralPath $stage -Force)) { Remove-Item -LiteralPath $stage }
    }
}
