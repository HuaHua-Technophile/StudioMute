#Requires -Version 7.0
[CmdletBinding()]
param([string]$MidiPackage)
$ErrorActionPreference = 'Stop'
# Resolve offline SDK inputs at the caller's location before Push-Location
# changes the meaning of relative paths and the build switches to a snapshot.
if ($MidiPackage) {
    $sdk = Get-Item -LiteralPath $MidiPackage -Force
    if ($sdk -isnot [IO.FileInfo]) { throw 'MidiPackage must be a file.' }
    $MidiPackage = $sdk.FullName
}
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
    $fixed = @('.gitignore','AGENTS.md','README.md','LICENSE','Build.ps1','Package.ps1','Publish-Build.ps1',
        'StudioMute.iss','Prepare-Midi.ps1','Windows.Devices.Midi2.LICENSE.txt',
        'core/Cargo.lock','core/Cargo.toml','core/build.rs','ui/StudioMute.Settings.csproj',
        'ui/Directory.Build.props','ui/app.manifest','assets/StudioMute.svg',
        'assets/StudioMute.ico','assets/StudioMute.png',
        'tests/Backdrop/verify.ps1','tests/OverlayPreview/verify.ps1',
        'tests/FeedbackLab/FeedbackLab.csproj','tests/FeedbackLab/Program.cs',
        'tests/FeedbackLab/TransportChecks.cs','tests/FeedbackLab/ErrorChecks.cs')
    $allowed = '^(core/src/[\w./-]+\.(rs|ps1)|ui/[\w./-]+\.(cs|xaml)|startup/[\w./-]+\.cs)$'
    $controlled = ((Test-Path -LiteralPath '.git') -and (Get-Command git -ErrorAction SilentlyContinue))
    if ((Test-Path -LiteralPath '.git') -and !$controlled) { throw 'Git is required for a repository build.' }
    if ($controlled) {
        git diff --quiet -- .
        if ($LASTEXITCODE) { throw 'Stage all tracked edits before packaging.' }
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

$snapshot = $null
Push-Location -LiteralPath $PSScriptRoot
try {
    $sources = @(Get-SourceManifest)
    $tree = $null
    if (Test-Path -LiteralPath .git) {
        $tree = git write-tree
        if ($LASTEXITCODE) { throw 'Invalid Git index.' }
    }
    $version = ([xml](Get-Content -LiteralPath ui/StudioMute.Settings.csproj -Raw)).Project.PropertyGroup.Version
    if (!(Select-String -LiteralPath README.md -Pattern ("^# StudioMute " + [regex]::Escape($version) + "$") -Quiet) -or
        $version -notmatch '^\d+\.\d+\.\d+$' -or
        !(Select-String -Path core/Cargo.toml -Pattern ('^version = "' + [regex]::Escape($version) + '"$') -Quiet) -or
        !(Select-String -Path StudioMute.iss -Pattern ('^AppVersion=' + [regex]::Escape($version) + '$') -Quiet) -or
        !(Select-String -Path StudioMute.iss -Pattern ('^OutputBaseFilename=StudioMute-' + [regex]::Escape($version) + '-Setup-x64$') -Quiet)) {
        throw 'Version mismatch between the UI, core and installer.'
    }
    $compiler = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe","$env:ProgramFiles\Inno Setup 6\ISCC.exe","$([Environment]::GetFolderPath('ProgramFilesX86'))\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$compiler) { throw 'Inno Setup 6 missing' }
    . "$PSScriptRoot\Publish-Build.ps1"
    $payload = @(Get-Content -LiteralPath StudioMute.iss | ForEach-Object {
        if ($_ -match '^Source: "dist\\([a-zA-Z0-9_.-]+)";') { $Matches[1] }
        elseif ($_ -match '^\s*Source:') { throw "Non-explicit Inno source: $_" }
    })
    if ($payload.Count -eq 0 -or ($payload | Sort-Object -Unique).Count -ne $payload.Count) {
        throw 'Empty or duplicate installer file list.'
    }
    # Build only the staged source set. Untracked or ignored project files
    # must not silently change the binaries shipped in the installer.
    $snapshot = Join-Path $env:TEMP ('StudioMute-snapshot-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($snapshot)
    foreach ($name in $sources) {
        $target = Join-Path $snapshot $name
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
        Assert-PackagePath $name
        [IO.File]::Copy((Join-Path $PSScriptRoot $name),$target)
        if ($tree) {
            # Apply the source path's Git normalization to the copied bytes.
            # A clean core.autocrlf checkout may have CRLF in the worktree
            # while the staged blob uses LF.
            $blob = git hash-object "--path=$name" -- $target
            if ($LASTEXITCODE -or $blob -ne (git rev-parse --verify "${tree}:$name")) {
                throw "Source differs from staged Git blob: $name"
            }
        }
    }
    $cache = 'dist\Windows.Devices.Midi2.dll'
    if (!$MidiPackage -and (Test-Path -LiteralPath $cache -PathType Leaf)) {
        Assert-PackagePath 'dist'
        Assert-PackagePath $cache
        [void][IO.Directory]::CreateDirectory("$snapshot\dist")
        Copy-Item -LiteralPath $cache -Destination "$snapshot\dist"
    }
    & "$snapshot\Build.ps1" -MidiPackage $MidiPackage | Where-Object { $_ -notlike 'Launch *' }
    & $compiler /Q "$snapshot\StudioMute.iss"
    if ($LASTEXITCODE) { throw 'Installer build failed' }
    $prefix = "StudioMute-$version"
    $out = "$snapshot\release"
    $assets = @("$prefix-Setup-x64.exe","$prefix-Portable-x64.zip","$prefix-source.zip")
    Write-PackageZip -Root "$snapshot\dist" -Paths $payload -Output "$out\$($assets[1])" -Portable
    Write-PackageZip -Root $snapshot -Paths $sources -Output "$out\$($assets[2])"

    $outputs = [ordered]@{}
    foreach ($subdir in 'dist','agent') {
        foreach ($file in Get-ChildItem -LiteralPath "$snapshot\$subdir" -File) {
            $outputs["$PSScriptRoot\$subdir\$($file.Name)"] = $file.FullName
        }
    }
    $sums = foreach ($name in $assets) {
        $outputs["$PSScriptRoot\release\$name"] = "$out\$name"
        (Get-FileHash -LiteralPath "$out\$name" -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $name
    }
    Set-Content -LiteralPath "$out\SHA256SUMS.txt" -Value $sums -Encoding ascii
    $outputs["$PSScriptRoot\release\SHA256SUMS.txt"] = "$out\SHA256SUMS.txt"
    if ($tree) {
        git diff --quiet -- .
        if ($LASTEXITCODE -or (git write-tree) -ne $tree) { throw 'Sources changed during the build.' }
    }
    Publish-BuildFiles $outputs
    Write-Output $sums
} finally {
    Pop-Location
    if ($snapshot -and [IO.Path]::GetDirectoryName($snapshot) -eq [IO.Path]::TrimEndingDirectorySeparator($env:TEMP) -and
        [IO.Path]::GetFileName($snapshot) -match '^StudioMute-snapshot-[a-f0-9]{32}$') {
        [IO.Directory]::Delete($snapshot,$true)
    }
}
