#Requires -Version 5.1
<#
.SYNOPSIS
Verify desktop blur and the independent, opaque custom-picture mode.
.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/Backdrop/verify.ps1 -Zip release/StudioMute-0.9.41-Portable-x64.zip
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
   foreach(int gap in new[]{0,32,96,192}){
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
 "$mode dc=$($delta[0]) stripe32=$($delta[1]) stripe96=$($delta[2]) stripe192=$($delta[3]) samples=$($delta[4]) chroma=$([math]::Round($delta[5],3))"
 $script:values[$mode]=$delta
}

New-Item -ItemType Directory $run|Out-Null
"test=$run"
 "archive=$((Get-FileHash $Zip).Hash)"
 Expand-Archive -LiteralPath $Zip -DestinationPath $run
 $folder="$run\data"
 if(!(Test-Path "$run\portable.flag")){throw 'not portable'}
 New-Item -ItemType Directory $folder|Out-Null
 New-Item -ItemType File "$folder\reporting.disabled"|Out-Null
$exe="$run\StudioMute.Settings.exe";$core="$run\studiomute-core.exe"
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
$seed=@{appearanceVersion=5;theme='default';imagePath=$pic;opacity=50}|ConvertTo-Json -Compress

$oldTemp,$oldTmp=$env:TEMP,$env:TMP
try{
 $env:TEMP=$env:TMP=$run
 [IO.File]::WriteAllText($pref,$seed)
 $p=Start-Process $exe -WorkingDirectory $run -PassThru -WindowStyle Hidden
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
 foreach($old in 'OLED 黑','亚克力','云母','纯色','透明','极光','冰川','晚霞'){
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
 if($defaultProfile.clearOpacity -ne 50 -or $defaultProfile.background -ne 'solid' -or $defaultProfile.imagePath -ne $pic -or $defaultProfile.opacity -ne 50){throw 'default theme lost its background settings'}
 if($defaultProfile.blurLevel -ne 2){throw 'desktop must default to medium blur'}
 Set-BackdropSlider 背景透明度 100 clearOpacity 0
 $keys=@('关闭','轻度','中度','强烈')
 $last=1000
 foreach($i in 0..3){
  Select-BackdropOption $keys[$i] blurLevel $i
  Confirm-BackdropState clearOpacity 0
  Measure-Backdrop "desktop$i"
  $r=$values["desktop$i"]
  if($r[0] -lt 180 -or [math]::Abs($r[0]-$values.desktop0[0]) -gt 4){throw "desktop transmission failed level $i"}
  $score=($r[1]+$r[2]+$r[3])/$r[0]
  if($score -ge ($last - 0.10)){throw "desktop contrast did not decrease at level $i"}
  $last=$score
 }
 # Start with the strongest blur to catch accidental desktop bleed-through.
 Select-BackdropOption 自定义图片 background image
 $visible=$u.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
  Where-Object {!$_.Current.IsOffscreen} | ForEach-Object {$_.Current.Name}
 foreach($name in '背景透明度','轻度','中度','强烈'){
  if($name -in $visible){throw "desktop option in picture mode: $name"}
 }
 foreach($alpha in 0,50,100){
  Set-BackdropSlider 图片透明度 (100-$alpha) opacity $alpha
  Measure-Backdrop "picture$alpha"
  if($values["picture$alpha"][0] -gt 4){throw "desktop leaked through image at opacity $alpha"}
 }
 if($values.picture100[5] -lt 8 -or $values.picture100[5] -le $values.picture50[5] -or $values.picture50[5] -le $values.picture0[5]){throw 'custom image opacity did not change stripe contrast'}
 Set-BackdropSlider 图片模糊 100 imageBlur 100
 Confirm-BackdropState opacity 100
 Measure-Backdrop 'blurredImage'
 if($values.blurredImage[0] -gt 4 -or $values.blurredImage[5] -ge $values.picture100[5]){throw 'picture blur did not reduce contrast'}
 Set-BackdropSlider 图片模糊 0 imageBlur 0
 Select-BackdropOption 桌面透视 background solid
 Confirm-BackdropState blurLevel 3
 Select-BackdropOption 关闭 blurLevel 0
 Measure-Backdrop 'restore'
 if($values.restore[1] -lt 180){throw 'clear desktop not restored'}
 Select-BackdropOption 自定义图片 background image
 Measure-Backdrop 'pictureNoBlur'
 if($values.pictureNoBlur[0] -gt 4 -or [math]::Abs($values.pictureNoBlur[5]-$values.picture100[5]) -gt 3){throw 'desktop blur changed custom image'}
 Select-BackdropOption 清除图片 background solid
 Confirm-BackdropState imagePath ''
 "PASS pid=$($p.Id)"
}finally{
 $env:TEMP,$env:TMP=$oldTemp,$oldTmp
 if($f){$f.Dispose()}
 if($p -and !$p.HasExited -and $p.Path -eq $exe){[void]$p.CloseMainWindow();[void]$p.WaitForExit(5000)}
 if(Get-Process studiomute-core -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $core}){& $core stop}
}
