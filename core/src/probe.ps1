# Read-only. Keep the UTF-16 encoded command under the Windows OpenSSH shell limit.
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$ps=@(Get-Process 'Studio One' -ErrorAction SilentlyContinue)
$root="$env:APPDATA\PreSonus"
$agent="$env:LOCALAPPDATA\Programs\StudioMute\studiomute-core.exe"
if($ps.Count){
 $info=($ps|ForEach-Object {
  $title=($_.MainWindowTitle -replace '[\r\n]',' ').Trim()
  "Studio One $($_.ProductVersion) 运行中 $title".Trim()
 }) -join ', '
 $v=($ps[0].ProductVersion -split '\.')[0]
}else{
 $paths=@(
  "$env:ProgramFiles\PreSonus\Studio One *\Studio One.exe"
  "$env:LOCALAPPDATA\Programs\PreSonus\Studio One *\Studio One.exe"
  (Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*','HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ea 0|Where-Object{$_.DisplayName -match '^(PreSonus )?Studio One( |$)' -and $_.InstallLocation}|ForEach-Object{Join-Path $_.InstallLocation 'Studio One.exe'})
 )
 $versions=@(Get-Item -Path $paths -ea 0|ForEach-Object{$_.VersionInfo.ProductVersion}|Sort-Object -Unique)
 $info=if($versions.Count){"Studio One $($versions -join ', ') 已安装，未运行"}else{'未发现 Studio One'}
 $v=($versions[-1] -split '\.')[0]
}
$parts=@($env:COMPUTERNAME,$info)
$parts+=if(Test-Path -LiteralPath $agent){'已安装控制核心'}else{'未检测到安装版核心'}
$svc=Get-Service midisrv -ea 0
$parts+=if($svc){"MIDI 服务 $($svc.Status) / $($svc.StartType)"}else{'未检测到 MIDI 服务'}
if($v -match '^\d+$'){
 $dir="$root\Studio One $v"
 $devices=Get-Content "$dir\MusicDevices.settings" -Raw -Encoding UTF8 -ea 0
 $parts+=if($devices -match 'receivePortID="WinMidi/Receive/StudioMute B"' -and $devices -match 'sendPortID="WinMidi/Send/StudioMute B"'){'已配置 StudioMute B 收发'}else{'未确认 MIDI 绑定'}
 $cfg=Get-Content "$dir\Studio One.settings" -Raw -Encoding UTF8 -ea 0
 $parts+=if($cfg -match 'cueMixMuteFollowsChannel"\s+value="1"'){'Cue 跟随开启'}else{'Cue 跟随未确认'}
}
[Console]::WriteLine("SM1 "+($parts -join ' · '))

