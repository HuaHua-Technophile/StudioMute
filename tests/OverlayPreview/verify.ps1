#Requires -Version 7.0
<#
.SYNOPSIS
Check preview ownership and expiry in a fresh portable directory.
.EXAMPLE
pwsh -NoProfile -File tests/OverlayPreview/verify.ps1 -Exe dist/studiomute-core.exe
.NOTES
Run from an interactive Windows desktop with a trusted x64 StudioMute build.
This test creates visible, click-through preview windows. It never copies a
profile, starts a MIDI rule, registers a hotkey or contacts a remote computer.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = $OutputEncoding = [Text.UTF8Encoding]::new($false)
if (!$IsWindows -or ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0) {
    throw 'Run this check in an interactive Windows session.'
}
$source = Get-Item -LiteralPath $Exe
if ($source.Name -ne 'studiomute-core.exe' -or $source.PSIsContainer) {
    throw 'Pass the path to the built studiomute-core.exe.'
}
if (!('OverlayProbe90' -as [type])) {
    Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Text;
public static class OverlayProbe90 {
    private delegate bool Callback(IntPtr hwnd, IntPtr data);
    [DllImport("user32")] private static extern bool EnumWindows(Callback cb, IntPtr data);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr hwnd, int[] rect);
    [DllImport("user32")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    private static bool Owns(int pid, IntPtr hwnd) {
        int current;
        GetWindowThreadProcessId(hwnd, out current);
        var cls = new StringBuilder(256);
        return current == pid && GetClassNameW(hwnd, cls, cls.Capacity) > 0 &&
            cls.ToString() == "StudioMute.Preview" && IsWindowVisible(hwnd);
    }
    public static IntPtr[] Find(int pid) {
        var list = new List<IntPtr>();
        EnumWindows((hwnd, data) => { if (Owns(pid, hwnd)) list.Add(hwnd); return true; }, IntPtr.Zero);
        return list.ToArray();
    }
    public static string Caption(IntPtr hwnd) {
        var text = new StringBuilder(512);
        GetWindowTextW(hwnd, text, text.Capacity);
        return text.ToString();
    }
    public static int[] Bounds(IntPtr hwnd) {
        var rect = new int[4];
        if (!GetWindowRect(hwnd, rect)) throw new InvalidOperationException("Lost preview window.");
        return rect;
    }
    public static bool Close(int pid, IntPtr hwnd) {
        return Owns(pid, hwnd) && PostMessageW(hwnd, 16, IntPtr.Zero, IntPtr.Zero);
    }
}
"@
}

function Assert-Preview([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw "FAIL: $Description" }
    Write-Output "PASS: $Description"
}
function Show-TestPreview([hashtable]$Rule) {
    $response = $Rule | ConvertTo-Json -Compress -Depth 8 | & $testExe preview | ConvertFrom-Json
    if (!$response.ok -or $response.result -ne 'PREVIEW') {
        throw "Preview rejected: $($response.result)"
    }
}

$parent = (Get-Item -LiteralPath $env:TEMP).FullName
$work = Join-Path $parent ('StudioMute-preview-' + [guid]::NewGuid().ToString('N'))
$testExe = Join-Path $work 'studiomute-core.exe'
$marker = Join-Path $work 'portable.flag'
$profile = Join-Path $work 'data\config.json'
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$dpi = [OverlayProbe90]::SetThreadDpiAwarenessContext([intptr](-4))
$ready = $false
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    New-Item -ItemType File -Path $marker | Out-Null
    Copy-Item -LiteralPath $source.FullName -Destination $testExe
    if (!(Test-Path -LiteralPath $marker -PathType Leaf) -or (Test-Path -LiteralPath $profile) -or
        (Get-FileHash -LiteralPath $source.FullName).Hash -ne (Get-FileHash -LiteralPath $testExe).Hash) {
        throw 'Could not prepare isolated copy.'
    }
    $env:TEMP = $env:TMP = $work
    $ready = $true
    $rule = @{
        host='local'; track=2; enabled=$false; label='preview-A'; style='pill'; mode='off'
        position='top-right'; color='#233544'; opacity=70; through=$true; animate=$false
        x=40; y=190; toggleKey=''
    }
    Show-TestPreview $rule
    $residents = @(Get-CimInstance Win32_Process -Filter "Name='studiomute-core.exe'" |
        Where-Object ExecutablePath -eq $testExe)
    Assert-Preview ($residents.Count -eq 1 -and $residents[0].CommandLine -match '\sidle$') 'one idle listener, no demo'
    $owner = $residents[0].ProcessId
    $windows = [OverlayProbe90]::Find($owner)
    Assert-Preview ($windows.Count -eq 1 -and [OverlayProbe90]::Caption($windows[0]) -eq 'StudioMute') 'visible first preview'
    $hwnd = $windows[0]
    $initial = [OverlayProbe90]::Bounds($hwnd)
    foreach ($i in 1..12) {
        $rule.label = "preview-$i"
        $rule.x = 40 + 6 * $i
        Show-TestPreview $rule
        $current = [OverlayProbe90]::Find($owner)
        Assert-Preview ($current.Count -eq 1 -and $current[0] -eq $hwnd -and
            [OverlayProbe90]::Caption($hwnd) -eq 'StudioMute') "replacement $i reused the same HWND"
    }
    $bounds = [OverlayProbe90]::Bounds($hwnd)
    Assert-Preview ($initial[2] - $bounds[2] -eq 72) 'position follows adjustments'
    $rule.style = 'icon'
    Show-TestPreview $rule
    $icon = [OverlayProbe90]::Bounds($hwnd)
    Assert-Preview ($icon[2]-$icon[0] -lt $bounds[2]-$bounds[0]) 'new style shrinks the existing surface'
    $rule.screen = 'all'
    Show-TestPreview $rule
    $screens = & $testExe screens | ConvertFrom-Json
    $many = [OverlayProbe90]::Find($owner)
    Assert-Preview ($screens.ok -and $many.Count -eq @($screens.result).Count) "one surface per screen ($($many.Count))"
    $rule.screen = ''
    Show-TestPreview $rule
    Assert-Preview ([OverlayProbe90]::Find($owner).Count -eq 1) 'switch back to a single screen'
    $stop = & $testExe preview-stop | ConvertFrom-Json
    Assert-Preview ($stop.ok -and $stop.result -eq 'STOPPED' -and [OverlayProbe90]::Find($owner).Count -eq 0) 'cancel before reply'
    Show-TestPreview $rule
    if (![OverlayProbe90]::Close($owner, [OverlayProbe90]::Find($owner)[0])) { throw 'Cannot close test surface.' }
    Start-Sleep -Milliseconds 300
    Assert-Preview ([OverlayProbe90]::Find($owner).Count -eq 0 -and (Get-Process -Id $owner).Path -eq $testExe) 'WM_CLOSE leaves tray running'
    Show-TestPreview $rule
    Start-Sleep -Milliseconds 4200
    Assert-Preview ([OverlayProbe90]::Find($owner).Count -eq 1) 'visible before timeout'
    Start-Sleep -Milliseconds 1200
    Assert-Preview ([OverlayProbe90]::Find($owner).Count -eq 0) 'hidden after timeout'
    Assert-Preview (!(Test-Path -LiteralPath $profile) -and (Get-Process -Id $owner).Path -eq $testExe) 'no profile writes or listener restart'
} finally {
    if ($dpi -ne [intptr]::Zero) { [void][OverlayProbe90]::SetThreadDpiAwarenessContext($dpi) }
    try {
        if ($ready -and (Test-Path -LiteralPath $marker -PathType Leaf)) {
            $exit = & $testExe stop | ConvertFrom-Json
            if (!$exit.ok) { throw 'Isolated resident did not stop.' }
            $remaining = @(Get-Process studiomute-core -ErrorAction SilentlyContinue | Where-Object Path -eq $testExe)
            foreach ($process in $remaining) {
                if (!$process.WaitForExit(4000)) { throw 'Waiting for isolated listener exit failed.' }
            }
        }
    } finally {
        $env:TEMP = $oldTemp
        $env:TMP = $oldTmp
    }
    if ($ready -and (Split-Path $work) -eq $parent -and
        !(Get-Item -LiteralPath $work).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        foreach ($item in $testExe, $marker, (Join-Path $work 'StudioMute-core.log')) {
            if (Test-Path -LiteralPath $item -PathType Leaf) { Remove-Item -LiteralPath $item }
        }
        if (!(Get-ChildItem -LiteralPath $work -Force)) { Remove-Item -LiteralPath $work }
    }
}
