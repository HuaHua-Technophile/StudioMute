# Read-only inventory. SSH sessions cannot always see interactive window titles.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$processes = @(Get-Process -Name 'Studio One' -ErrorAction SilentlyContinue)
$paths = @(
    "$env:ProgramFiles\PreSonus\Studio One *\Studio One.exe"
    "$env:LOCALAPPDATA\Programs\PreSonus\Studio One *\Studio One.exe"
    (Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -match '^(PreSonus )?Studio One( |$)' -and $_.InstallLocation } |
        ForEach-Object { Join-Path $_.InstallLocation 'Studio One.exe' })
) | Where-Object { $_ }
$versions = @(Get-Item -Path $paths -ErrorAction SilentlyContinue |
    ForEach-Object { $_.VersionInfo.ProductVersion } | Sort-Object -Unique)
if ($processes.Count) {
    $info = ($processes | ForEach-Object {
        $title = ($_.MainWindowTitle -replace '[\r\n]', ' ').Trim()
        "Studio One $($_.ProductVersion) 运行中 $title".Trim()
    }) -join ', '
} elseif ($versions.Count) {
    $info = "Studio One $($versions -join ', ') 已安装，未运行"
} else {
    $info = '未发现 Studio One 进程或常规安装记录'
}
$native = if (Test-Path -LiteralPath "$env:LOCALAPPDATA\Programs\StudioMute\studiomute-core.exe" -PathType Leaf) {
    '已找到远端核心'
} else { '未找到远端核心' }
[Console]::WriteLine("SM1 $env:COMPUTERNAME · $info · $native")

