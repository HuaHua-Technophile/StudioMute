#Requires -Version 7.0
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    & ./Build.ps1
    $compiler = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe","$env:ProgramFiles\Inno Setup 6\ISCC.exe","$([Environment]::GetFolderPath('ProgramFilesX86'))\Inno Setup 6\ISCC.exe") | Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
    if (!$compiler) { throw 'Inno Setup 6 missing' }
    & $compiler /Q .\StudioMute.iss
    if ($LASTEXITCODE) { throw 'Installer build failed' }
    $files = Get-ChildItem dist -File | Where-Object Extension -ne '.pdb'
    $portable=Join-Path $PSScriptRoot 'release\StudioMute-0.3.0-Portable-x64.zip'
    Compress-Archive -LiteralPath $files.FullName -DestinationPath $portable -Force
    $zip=[IO.Compression.ZipFile]::Open($portable,'Update')
    try { $null=$zip.CreateEntry('portable.flag') } finally { $zip.Dispose() }
    Compress-Archive -LiteralPath core,ui,startup,assets,AGENTS.md,README.md,LICENSE,Build.ps1,Package.ps1,StudioMute.iss,Prepare-Midi.ps1,Windows.Devices.Midi2.LICENSE.txt,.gitignore -DestinationPath release\StudioMute-0.3.0-source.zip -Force
} finally { Pop-Location }

