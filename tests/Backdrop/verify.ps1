#Requires -Version 5.1
<#
.SYNOPSIS
Verify desktop transmission and picture contrast at every blur preset.
.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/Backdrop/verify.ps1 -Zip release/StudioMute-0.9.3-Portable-x64.zip
.NOTES
Use an interactive Windows desktop with transparency enabled and a trusted local portable build.
This test temporarily puts two windows on top. Only sample points belonging to the test window
are sampled. No screenshots are saved. The extracted test instance is isolated in TEMP.
The DC measurement is the 95th percentile difference with white vs black underneath.
Inverting stripe patterns measures detail separately from overall transmission.
#>
param([Parameter(Mandatory=$true)][string]$Zip)
$ErrorActionPreference='Stop'
$run=Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms -TypeDefinition @"
using System;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
public class BehindBackdrop:Form{protected override bool ShowWithoutActivation{get{return true;}}}
public static class ProbeBackdrop{
 [DllImport("user32")]public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr id);
 [DllImport("user32")]public static extern bool SetWindowPos(IntPtr h, IntPtr after,int x,int y,int w,int ht,int flags);
 [DllImport("user32")]public static extern bool GetWindowRect(IntPtr h,int[] rect);
 [DllImport("user32")]public static extern bool GetWindowDisplayAffinity(IntPtr h,out uint affinity);
 [DllImport("user32")]static extern IntPtr WindowFromPoint(Point p);
 [DllImport("user32")]static extern IntPtr GetAncestor(IntPtr hwnd,int kind);
 public static double[] Measure(IntPtr hwnd, Form f){
   SetWindowPos(hwnd,new IntPtr(-1),0,0,0,0,0x53);System.Threading.Thread.Sleep(200);var r=new int[4]; if(!GetWindowRect(hwnd,r))throw new Exception("no rect");
   int x=r[0]+40,y=r[1]+85,w=r[2]-x-40,h=r[3]-y-55;
   if(!f.Visible){f.SetBounds(x,y,w,h); f.Show();} if(!SetWindowPos(f.Handle,hwnd,x,y,w,h,0x50))throw new Exception("cannot place");
      int n=0;
   double[] result=new double[6];double chroma=0;
   int j=0;
   foreach(int gap in new[]{0,24,64,144}){
   using(var a=new Bitmap(w,h)) using(var b=new Bitmap(w,h)){
    foreach(Bitmap bitmap in new[]{a,b}){
            using(var tile=new Bitmap(w,h)){
        using(var g=Graphics.FromImage(tile)){
          g.Clear(bitmap==a?Color.White:Color.Black);
          if(gap>0)for(int x0=gap;x0<w;x0+=2*gap)g.FillRectangle(bitmap==a?Brushes.Black:Brushes.White,x0,0,gap,h);
        }
        f.BackgroundImageLayout=ImageLayout.None;f.BackgroundImage=tile;f.Refresh();
      for(int i=0;i<10;i++){Application.DoEvents();System.Threading.Thread.Sleep(25);}
      using(var g=Graphics.FromImage(bitmap)){g.CopyFromScreen(x,y,0,0,bitmap.Size);}f.BackgroundImage=null;}
    }
    var deltas=new System.Collections.Generic.List<int>();
    for(int u=64;u<w-64;u+=11)for(int v=45;v<h-45;v+=13){
     if(GetAncestor(WindowFromPoint(new Point(x+u,y+v)),2)!=hwnd)continue;
     Color p=a.GetPixel(u,v),q=b.GetPixel(u,v);
     int d=(p.G-q.G)*((gap==0 || (u/gap)%2==0)?1:-1);deltas.Add(d);n++;if(gap==0)chroma+=Math.Abs((p.R+q.R)-(p.B+q.B))/2.0;
    }
    if(deltas.Count<200)throw new Exception("insufficient visible samples");
    deltas.Sort();result[j++]=deltas[deltas.Count*95/100];result[4]=deltas.Count; } } result[5]=chroma/result[4];return result;
 }
}
"@
[void][ProbeBackdrop]::SetThreadDpiAwarenessContext(-4)
function Find-BackdropControl($name,$cls){
 foreach($i in 1..8){
  $found=$u.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)|Where-Object {$_.Current.Name -eq $name -and $_.Current.ClassName -match $cls -and ($name -ne "关闭" -or $_.Current.HelpText -in "已选中","切换到关闭")}|Select-Object -First 1
  if($found){return $found}
  Start-Sleep -Milliseconds 180
 }
 throw "missing $name $cls"
}
function Confirm-BackdropState($prop,$value){
 Start-Sleep -Milliseconds 600
 $p.Refresh();[uint32]$aff=1
 if($p.HasExited -or !$p.Responding -or ![ProbeBackdrop]::GetWindowDisplayAffinity($p.MainWindowHandle,[ref]$aff) -or $aff -ne 0){throw "window failed after $prop $value"}
 $s=Get-Content $pref -Encoding UTF8 -Raw|ConvertFrom-Json
 if($s.appearanceVersion -ne 5){throw "wrong appearance version"}
 if($s.$prop -ne $value){throw "$prop expected $value actual $($s.$prop)"}
 if((Get-Content "$run\StudioMute-ui.log" -Raw -Encoding utf8) -match 'unhandled |desktop blur [0-9A-F]{3}|glass update |glass filter |transparent setup |composition graph |artwork upload '){throw 'exception logged'}
 "OK pid=$($p.Id) $prop=$value affinity=$aff"
}
function Select-BackdropOption($text,$prop,$value){
 (Find-BackdropControl $text '^Button$').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
 Confirm-BackdropState $prop $value
}
function Set-BackdropSlider($text,$v,$prop,$value){
 (Find-BackdropControl $text Slider).GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).SetValue([double]$v)
 Confirm-BackdropState $prop $value
}
function Measure-Backdrop($mode){
 $delta=[ProbeBackdrop]::Measure($p.MainWindowHandle,$f)
 "$mode dc=$($delta[0]) stripe24=$($delta[1]) stripe64=$($delta[2]) stripe144=$($delta[3]) samples=$($delta[4]) chroma=$([math]::Round($delta[5],3))"
 $script:values[$mode]=$delta
}

New-Item -ItemType Directory $run|Out-Null
"test=$run"
 "archive=$((Get-FileHash $Zip).Hash)"
 Expand-Archive -LiteralPath $Zip -DestinationPath $run
 $dir=$run
 $folder="$run\data"
 if(!(Test-Path "$run\portable.flag")){throw 'not portable'}
 New-Item -ItemType Directory $folder|Out-Null
 New-Item -ItemType File "$folder\reporting.disabled"|Out-Null
$exe="$dir\StudioMute.Settings.exe";$core="$dir\studiomute-core.exe"
if(!(Test-Path $exe) -or !(Test-Path $core) -or (Test-Path "$folder\config.json")){throw 'wrong package'}

if(Get-Process StudioMute.Settings,studiomute-core -ErrorAction SilentlyContinue|Where-Object {$_.Path -in $exe,$core}){throw 'exit test instance first'}
$pref="$folder\preferences.json"
$pic="$run\stripes.png"
$bitmap=[Drawing.Bitmap]::new(1600,960)
$g=[Drawing.Graphics]::FromImage($bitmap)
try{
 $g.Clear([Drawing.Color]::Blue)
 for($y=0;$y -lt 960;$y+=96){$g.FillRectangle([Drawing.Brushes]::Red,0,$y,1600,48)}
 $bitmap.Save($pic,[Drawing.Imaging.ImageFormat]::Png)
}finally{$g.Dispose();$bitmap.Dispose()}
$seed=@{appearanceVersion=5;theme='default';background='solid';clearOpacity=0;imagePath=$pic;opacity=50;blurLevel=0}|ConvertTo-Json -Compress

$env:TEMP=$env:TMP=$run
try{
 [IO.File]::WriteAllText($pref,$seed)
 $p=Start-Process $exe -WorkingDirectory $dir -PassThru -WindowStyle Hidden
 Start-Sleep -Milliseconds 3300;$p.Refresh()
 if(!$p.MainWindowHandle -or $p.Path -ne $exe){throw 'settings missing'}
 $u=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
 (Find-BackdropControl '外观设置' 'NavigationViewItem').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
 Start-Sleep -Milliseconds 540
 $f=New-Object BehindBackdrop
 $f.FormBorderStyle='None';$f.ShowInTaskbar=$false;$f.StartPosition='Manual'
 $script:values=@{}
 $buttons=$u.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
  Where-Object {$_.Current.ClassName -eq 'Button'} | ForEach-Object {$_.Current.Name}
 foreach($old in 'OLED 黑','亚克力','云母','纯色','透明'){
  if($old -in $buttons){throw "retired appearance option still present: $old"}
 }
 Select-BackdropOption 浅色 theme light
 Set-BackdropSlider 背景透明度 25 clearOpacity 75
 Select-BackdropOption 深色 theme dark
 Set-BackdropSlider 背景透明度 70 clearOpacity 30
 Select-BackdropOption 浅色 theme light
 $lightProfile=Get-Content $pref -Raw -Encoding utf8|ConvertFrom-Json
 if($lightProfile.clearOpacity -ne 75){throw 'light theme lost its background transparency'}
 Select-BackdropOption 跟随系统 theme default
 $defaultProfile=Get-Content $pref -Raw -Encoding utf8|ConvertFrom-Json
 if($defaultProfile.clearOpacity -ne 0 -or $defaultProfile.background -ne 'solid' -or $defaultProfile.imagePath -ne $pic -or $defaultProfile.opacity -ne 50){throw 'default theme lost its background settings'}
 Set-BackdropSlider 背景透明度 100 clearOpacity 0
 $keys=@('关闭','轻度','中度','强烈')
 foreach($group in 'desktop','art','opaque','pic','picFull'){
  switch($group){
   art {Select-BackdropOption 极光 background aurora;Set-BackdropSlider 图片透明度 100 opacity 0;Set-BackdropSlider 图片透明度 50 opacity 50}
   opaque {Set-BackdropSlider 图片透明度 0 opacity 100}
   pic {Select-BackdropOption 使用上次图片 background image;Set-BackdropSlider 图片透明度 50 opacity 50}
   picFull {Set-BackdropSlider 图片透明度 0 opacity 100}
  }
  foreach($i in 0..3){
   Select-BackdropOption $keys[$i] blurLevel $i
   $state=Get-Content $pref -Encoding utf8 -Raw|ConvertFrom-Json
   $expected=if($group -in 'opaque','picFull'){100}else{50}
   if($state.clearOpacity -ne 0 -or $state.opacity -ne $expected){throw "opacity preference changed $group$i"}
   Measure-Backdrop "$group$i"
  }
 }
 Select-BackdropOption 关闭 blurLevel 0
 Select-BackdropOption 无 background solid
 Measure-Backdrop 'restore'
 if($values.desktop0[0] -lt 180 -or $values.restore[1] -lt 180){throw 'clear not visible'}
 foreach($group in 'desktop','art','opaque','pic','picFull'){
  $dc=$values["$group" + "0"][0]
  $last=1000
  foreach($i in 0..3){
   $r=$values["$group$i"]
   if([math]::Abs($r[0]-$dc) -gt 4){throw "opacity changed $group$i dc=$($r[0]) baseline=$dc"}
   if($group -in 'opaque','picFull'){
    if($r[0] -gt 4){throw "opaque picture leaks desktop $group$i"}
   }else{
    if($r[0] -lt 25){throw "desktop hidden $group$i"}
    $score=($r[1]+$r[2]+$r[3])/$r[0]
    if($score -ge $last){throw "desktop contrast did not decrease $group$i"}
    $last=$score
   }
  }
  if($group -in 'art','pic'){foreach($i in 0..3){if([math]::Abs($values["$group$i"][0]-127.5) -gt 4.5){throw "50% transmission failed $group$i expected 127.5 +/- 4.5"}}}
  if($group -in 'pic','picFull'){
   $c=0..3|ForEach-Object {$values["$group$_"][5]}
   if($c[0] -lt 8 -or $c[1] -ge $c[0] -or $c[2] -ge $c[1] -or $c[3] -ge $c[2]){throw "image chroma failed $group $c"}
  }
 }
 "PASS pid=$($p.Id)"
}finally{
 if($f){$f.Dispose()}
 if($p -and !$p.HasExited -and $p.Path -eq $exe){[void]$p.CloseMainWindow();[void]$p.WaitForExit(5000)}
 if(Get-Process studiomute-core -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $core}){& $core stop}
 if(Test-Path "$run\StudioMute-ui.log"){Get-Content "$run\StudioMute-ui.log" -Tail 3 -Encoding utf8}
}
