function Assert-UnlinkedPath([string[]]$Paths) {
    foreach ($path in $Paths) {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
        if ($item -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.LinkType)) {
            throw "Linked path: $path"
        }
    }
}

function Get-InstallerPayload([string]$Script) {
    $payload = @(Get-Content -LiteralPath $Script | ForEach-Object {
        if ($_ -match '^Source: "dist\\([a-zA-Z0-9_.-]+)";') { $Matches[1] }
        elseif ($_ -match '^\s*Source:') { throw "Non-explicit Inno source: $_" }
    })
    if (!$payload.Count -or ($payload | Sort-Object -Unique).Count -ne $payload.Count) {
        throw 'Empty or duplicate installer file list.'
    }
    $payload
}

# Caller supplies only reviewed destination paths. Keep backups until the entire
# candidate (including its checksums) passes verification. A sibling file is
# required for an atomic rename when TEMP and the checkout use different drives.
function Publish-BuildFiles([System.Collections.IDictionary]$Files) {
    # Compare, replace and roll back under the same lock. An otherwise valid
    # parallel build could change files that this build decided to skip.
    $gate = [Threading.Mutex]::new($false,'Global\StudioMute.Build.Publish.v1')
    try {
        try {
            if (!$gate.WaitOne([TimeSpan]::FromMinutes(1))) { throw 'Build publication is busy.' }
        } catch [Threading.AbandonedMutexException] {}
        try { Publish-VerifiedBuildFiles $Files }
        finally { $gate.ReleaseMutex() }
    } finally { $gate.Dispose() }
}

function Publish-VerifiedBuildFiles([System.Collections.IDictionary]$Files) {
    $ErrorActionPreference = 'Stop'
    $backups = Join-Path $env:TEMP ('StudioMute-backup-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($backups)
    $changes = [Collections.Generic.List[object]]::new()
    $applied = 0
    $keep = $false
    try {
        foreach ($target in $Files.Keys) {
            $source = $Files[$target]
            $folder = Split-Path -Parent $target
            Assert-UnlinkedPath $folder,$target
            [void][IO.Directory]::CreateDirectory($folder)
            if ([IO.Directory]::Exists($target)) { throw "Expected a file: $target" }
            $hash = (Get-FileHash -LiteralPath $source).Hash
            $backup = $null
            if ([IO.File]::Exists($target)) {
                $old = (Get-FileHash -LiteralPath $target).Hash
                if ($old -eq $hash) { continue }
                $backup = Join-Path $backups $changes.Count.ToString()
                [IO.File]::Copy($target,$backup)
                if ((Get-FileHash -LiteralPath $backup).Hash -ne $old) { throw "Backup failed: $target" }
            }
            $pending = Join-Path $folder ([IO.Path]::GetRandomFileName())
            [IO.File]::Copy($source,$pending)
            $changes.Add([pscustomobject]@{Target=$target; Pending=$pending; Backup=$backup; Hash=$hash})
            if ((Get-FileHash -LiteralPath $pending).Hash -ne $hash) { throw "Copy failed: $target" }
        }
        foreach ($entry in $changes) {
            [IO.File]::Move($entry.Pending,$entry.Target,($null -ne $entry.Backup))
            $applied++
            if ((Get-FileHash -LiteralPath $entry.Target).Hash -ne $entry.Hash) {
                throw "Published file mismatch: $($entry.Target)"
            }
        }
    } catch {
        for ($i=$applied-1; $i -ge 0; $i--) {
            $entry = $changes[$i]
            try {
                if ($entry.Backup) {
                    [IO.File]::Copy($entry.Backup,$entry.Pending)
                    [IO.File]::Move($entry.Pending,$entry.Target,$true)
                } else {
                    [IO.File]::Delete($entry.Target)
                }
            } catch {
                $keep = $true
                Write-Warning "Rollback failed for $($entry.Target). Recovery files: $backups"
                $changes | Select-Object Target,Backup | Export-Csv (Join-Path $backups "restore.csv") -NoTypeInformation
            }
        }
        throw
    } finally {
        foreach ($entry in $changes) {
            if ([IO.File]::Exists($entry.Pending)) { [IO.File]::Delete($entry.Pending) }
        }
        if (!$keep) {
            foreach ($file in [IO.Directory]::GetFiles($backups)) { [IO.File]::Delete($file) }
            [IO.Directory]::Delete($backups)
        }
    }
}
