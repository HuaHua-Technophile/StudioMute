#Requires -Version 7.0
[CmdletBinding()]
param([string]$MidiPackage)
$ErrorActionPreference = 'Stop'
function Assert-PackagePath([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($item -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.LinkType)) {
        throw "Linked package path: $Path"
    }
}
function Write-PackageZip([string]$Root, [string[]]$Paths, [string]$Output, [switch]$Portable) {
    $temp = Join-Path $env:TEMP ("StudioMute-zip-" + [guid]::NewGuid().ToString('N') + '.zip')
    try {
        $archive = [IO.Compression.ZipFile]::Open($temp,'Create')
        try {
            foreach ($path in $Paths) {
                $file = Join-Path $Root $path
                if (!(Test-Path -LiteralPath $file -PathType Leaf) -or
                    ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw "Missing or linked package file: $path"
                }
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file,$path.Replace('\','/'))
            }
            if ($Portable) { [void]$archive.CreateEntry('portable.flag') }
        } finally { $archive.Dispose() }
        Assert-PackagePath $Output
        if (Test-Path -LiteralPath $Output -PathType Container) { throw "Expected a file: $Output" }
        Copy-Item -LiteralPath $temp -Destination $Output -Force
        if ((Get-FileHash -LiteralPath $temp).Hash -ne (Get-FileHash -LiteralPath $Output).Hash) {
            throw "Archive verification failed: $Output"
        }
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
}

function Get-SourceManifest {
    # Include new modules, but never local test logs, build outputs or user profiles.
    $fixed = @('.gitignore','AGENTS.md','README.md','LICENSE','Build.ps1','Package.ps1',
        'StudioMute.iss','Prepare-Midi.ps1','Windows.Devices.Midi2.LICENSE.txt',
        'core/Cargo.lock','core/Cargo.toml','core/build.rs','ui/StudioMute.Settings.csproj',
        'ui/Directory.Build.props','ui/app.manifest','assets/StudioMute.svg',
        'assets/StudioMute.ico','assets/StudioMute.png')
    $allowed = '^(core/src/[\w./-]+\.(rs|ps1)|ui/[\w./-]+\.(cs|xaml)|startup/[\w./-]+\.cs)$'
    $controlled = ((Test-Path -LiteralPath '.git') -and (Get-Command git -ErrorAction SilentlyContinue))
    if ($controlled) {
        $files = @(git -c core.quotepath=false ls-files --cached)
        if ($LASTEXITCODE) { throw 'Cannot enumerate source repository.' }
        $extras = @(git -c core.quotepath=false ls-files --others --exclude-standard -- core/src ui startup)
        if ($LASTEXITCODE) { throw 'Cannot check untracked modules.' }
        if ($extras -match $allowed) { throw "Stage new modules before packaging: $($extras -match $allowed)" }
    } else {
        # Allow releases to be rebuilt directly from the published source archive.
        $files = @(Get-ChildItem -LiteralPath 'core/src','ui','startup' -File -Recurse |
            ForEach-Object { [IO.Path]::GetRelativePath($PSScriptRoot,$_.FullName).Replace('\','/') })
    }
    $modules = @($files | Where-Object { $_ -cmatch $allowed -and $_ -notmatch '/(obj|bin|target|\.git|audit|data)/' })
    foreach ($required in 'core/src/main.rs','ui/App.xaml','ui/App.xaml.cs','startup/Startup.cs') {
        if ($required -notin $modules) { throw "Missing required source: $required" }
    }
    ($fixed + $modules) | Sort-Object -Unique
}

Push-Location $PSScriptRoot
try {
    $sources = @(Get-SourceManifest)
    $version = ([xml](Get-Content -LiteralPath ui/StudioMute.Settings.csproj -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$' -or
        !(Select-String -Path core/Cargo.toml -Pattern ('^version = "' + [regex]::Escape($version) + '"$') -Quiet) -or
        !(Select-String -Path StudioMute.iss -Pattern ('^AppVersion=' + [regex]::Escape($version) + '$') -Quiet) -or
        !(Select-String -Path StudioMute.iss -Pattern ('^OutputBaseFilename=StudioMute-' + [regex]::Escape($version) + '-Setup-x64$') -Quiet)) {
        throw 'Version mismatch between the UI, core and installer.'
    }
    $compiler = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe","$env:ProgramFiles\Inno Setup 6\ISCC.exe","$([Environment]::GetFolderPath('ProgramFilesX86'))\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$compiler) { throw 'Inno Setup 6 missing' }
    & ./Build.ps1 -MidiPackage $MidiPackage
    $payload = @(Get-Content -LiteralPath StudioMute.iss | ForEach-Object {
        if ($_ -match '^Source: "dist\\([a-zA-Z0-9_.-]+)";') { $Matches[1] }
        elseif ($_ -match '^\s*Source:') { throw "Non-explicit Inno source: $_" }
    })
    if ($payload.Count -eq 0 -or ($payload | Sort-Object -Unique).Count -ne $payload.Count) {
        throw 'Empty or duplicate installer file list.'
    }
    $prefix = Join-Path $PSScriptRoot "release\StudioMute-$version"
    Assert-PackagePath "$PSScriptRoot\release"
    foreach ($suffix in 'Setup-x64.exe','Portable-x64.zip','source.zip') {
        Assert-PackagePath "$prefix-$suffix"
    }
    & $compiler /Q .\StudioMute.iss
    if ($LASTEXITCODE) { throw 'Installer build failed' }
    Write-PackageZip -Root "$PSScriptRoot\dist" -Paths $payload -Output "$prefix-Portable-x64.zip" -Portable
    Write-PackageZip -Root $PSScriptRoot -Paths $sources -Output "$prefix-source.zip"
} finally { Pop-Location }
