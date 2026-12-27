# Microsoft Windows MIDI Services App SDK (x64, MIT), upstream release:
# https://github.com/microsoft/MIDI/releases/tag/inbox-preview-15
# PowerShell 7. The package is only published as a GitHub release asset.
[CmdletBinding()]
param([string]$Destination = "$PSScriptRoot\dist", [string]$Package)
$ErrorActionPreference = 'Stop'
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$packageHash = '267A321F3D07AB4C6702684C674CF001F4198A91CC73D5D061DD03F160FF5C3F'
$dllHash = '3FFFEBB5809C2621C27D21ACEA5F778E5A691850189D8750AD5CFBE218A24D94'
$url = 'https://github.com/microsoft/MIDI/releases/download/inbox-preview-15/Windows.Devices.Midi2.0.99.107-preview.15.nupkg'
$name = 'Windows.Devices.Midi2.dll'
$file = Join-Path $Destination $name
function Test-MidiHash([string]$Path, [string]$Hash) {
    (Test-Path -LiteralPath $Path -PathType Leaf) -and ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Hash)
}
foreach ($path in @($Destination,$file,(Join-Path $Destination 'Windows.Devices.Midi2.LICENSE.txt'))) {
    $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    if ($item -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.LinkType)) {
        throw "Linked MIDI destination: $path"
    }
}
[void](New-Item -ItemType Directory -Force -Path $Destination)
. "$PSScriptRoot\Publish-Build.ps1"
$outputs = [ordered]@{}
$outputs[(Join-Path $Destination 'Windows.Devices.Midi2.LICENSE.txt')] = "$PSScriptRoot\Windows.Devices.Midi2.LICENSE.txt"
if (!$Package -and (Test-MidiHash $file $dllHash)) {
    Publish-BuildFiles $outputs
    Write-Output "Verified $file"
    return
}
$work = Join-Path $env:TEMP ("StudioMute-Midi-" + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
try {
    $dll = Join-Path $work $name
    if (!$Package) {
        # The large release includes PDBs and ARM binaries. Request only the
        # deflated x64 entry, then verify its SHA256 before deploying anything.
        $part = Join-Path $work 'midi.part'
        Invoke-WebRequest -Uri $url -TimeoutSec 90 -Headers @{ Range='bytes=233676-1673457' } -OutFile $part
        if ((Get-Item -LiteralPath $part).Length -eq 1439782) {
            $src = $zip = $out = $null
            try {
                $src = [IO.File]::OpenRead($part)
                $zip = [IO.Compression.DeflateStream]::new($src,[IO.Compression.CompressionMode]::Decompress)
                $out = [IO.File]::Create($dll)
                $buffer = [byte[]]::new(65536)
                while (($read=$zip.Read($buffer,0,$buffer.Length)) -gt 0) {
                    if ($out.Length + $read -gt 7177544) { throw 'Unexpected SDK DLL size.' }
                    $out.Write($buffer,0,$read)
                }
            } finally {
                if ($out) { $out.Dispose() }
                if ($zip) { $zip.Dispose() }
                if ($src) { $src.Dispose() }
            }
        } else { $Package = $part }
    }
    if ($Package) {
        if (!(Test-MidiHash $Package $packageHash)) { throw 'Invalid MIDI SDK package SHA256.' }
        $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Package).Path)
        try {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("runtimes/win-x64/native/$name"),$dll)
        } finally { $zip.Dispose() }
    }
    if (!(Test-MidiHash $dll $dllHash)) { throw 'Invalid MIDI SDK DLL SHA256.' }
    $outputs[$file] = $dll
    Publish-BuildFiles $outputs
    if (!(Test-MidiHash $file $dllHash)) { throw 'MIDI SDK copy failed.' }
    Write-Output "Verified $file"
} finally {
    foreach ($item in @('midi.part',$name)) {
        $path=Join-Path $work $item
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    if (!(Get-ChildItem -LiteralPath $work -Force)) { Remove-Item -LiteralPath $work }
}
