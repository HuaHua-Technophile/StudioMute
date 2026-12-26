[CmdletBinding(DefaultParameterSetName='Live')]
param(
 [Parameter(Mandatory,ParameterSetName='Live')][string]$Exe,
 [Parameter(Mandatory,ParameterSetName='Self')][switch]$SelfTest,
 [switch]$HighRange
)
$ErrorActionPreference='Stop'
$values=@(0..10)+(9..0)
if($HighRange){
    $up=@(0,10,15,17,18,19,20,25,30,35,36,37,38,40,45,50,55,58,59,60)
    $values=$up+$up[($up.Count-2)..0]
}
if(!('StudioFrostTest' -as [type])){
 Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class StudioFrostTest {
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr w,IntPtr after,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w,[Out] int[] rect);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(long point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmFlush();
    public static bool IsOurs(IntPtr hwnd, int x, int y) {
        return GetAncestor(WindowFromPoint(((long)y<<32)|(uint)x),2)==hwnd;
    }
    public static int Pattern(int x, bool high=false) {
        if(high) return x>=450 ? 255 : 0;
        bool light = (x >= 150 && x < 300) || x == 450 || (x >= 600 && x < 792 && (x-600)%16 < 8);
        return light ? 255 : 0;
    }
    // Every column is constant, so the vertical pass preserves the result.
    public static int[] Reference(int s, bool high=false) {
        var result=new int[900];
        int radius=3*s;
        for(int x=0;x<result.Length;x++){
            if(s==0){result[x]=Pattern(x,high);continue;}
            double weight=0, sum=0;
            for(int i=-radius;i<=radius;i++) {
                double k=Math.Exp(-0.5*i*i/(s*s));
                weight+=k;
                sum+=Pattern(x+i,high)*k;
            }
            result[x]=(int)Math.Round(sum/weight);
        }
        return result;
    }
}
"@
}

function Assert-TargetVisible {
    $rect=[int[]]::new(4)
    if(![StudioFrostTest]::IsWindowVisible($form.Handle) -or
       ![StudioFrostTest]::GetWindowRect($form.Handle,$rect) -or
       ($rect[0]+200) -ne $left -or $rect[1] -ne $top -or
       ($rect[2]-$left) -ne 1100 -or $rect[3]-$top -ne 600) {throw 'Target geometry mismatch'}
    foreach($y in 8,300,591){
        for($x=-192;$x -lt 1100;$x+=32){
            if(![StudioFrostTest]::IsOurs($form.Handle,$left+$x,$top+$y)){throw "Target occluded at $x,$y"}
        }
    }
}

function Get-GpuSamples {
    Add-Type -AssemblyName System.Windows.Forms,System.Drawing
    $previous=[StudioFrostTest]::SetThreadDpiAwarenessContext([intptr](-4))
    if(!$previous.ToInt64()){throw 'Cannot set physical pixel mode'}
    $form=$null
    $bitmap=$null
    $proc=$null
    try{
        $screen=[Windows.Forms.Screen]::AllScreens|Where-Object {!$_.Primary -and $_.WorkingArea.Width -ge 1300 -and $_.WorkingArea.Height -ge 600}|Select-Object -First 1
        if(!$screen){throw 'No secondary screen fits the 900x600 test card plus its filter halo'}
        $left=$screen.WorkingArea.X+[int](($screen.WorkingArea.Width-900)/2)
        $top=$screen.WorkingArea.Y+[int](($screen.WorkingArea.Height-600)/2)
        $form=[Windows.Forms.Form]::new()
        $form.AutoScaleMode='None'
        $form.FormBorderStyle='None'
        $form.ShowInTaskbar=$false
        $form.StartPosition='Manual'
        # Pad both sides by 200 pixels so the largest tested kernel samples only our target.
        $form.Bounds=[Drawing.Rectangle]::new(($left-200),$top,1300,600)
        $bitmap=[Drawing.Bitmap]::new(1300,600)
        $canvas=[Drawing.Graphics]::FromImage($bitmap)
        try{
            $canvas.Clear([Drawing.Color]::Black)
            for($i=-200;$i -lt 1100;$i++){
                if([StudioFrostTest]::Pattern($i,[bool]$HighRange)){ $canvas.FillRectangle([Drawing.Brushes]::White,($i+200),0,1,600) }
            }
        }finally{$canvas.Dispose()}
        $form.BackgroundImageLayout='None'
        $form.BackgroundImage=$bitmap
        # SWP_SHOWWINDOW | SWP_NOACTIVATE.
        if(![StudioFrostTest]::SetWindowPos($form.Handle,[intptr](-1),($left-200),$top,1300,600,80)){throw 'Cannot place test card'}
        $form.Refresh()
        for($i=0;$i -lt 10;$i++){[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 40}
        [void][StudioFrostTest]::DwmFlush()
        Assert-TargetVisible
        $si=[Diagnostics.ProcessStartInfo]::new()
        $si.FileName=(Resolve-Path -LiteralPath $Exe).Path
        $si.WorkingDirectory=Split-Path $si.FileName
        $si.UseShellExecute=$false
        $si.CreateNoWindow=$true
        $si.Arguments="$left $top 900 600 "+($values -join ',')
        $si.RedirectStandardOutput=$true
        $si.RedirectStandardError=$true
        $proc=[Diagnostics.Process]::Start($si)
        $stdout=$proc.StandardOutput.ReadToEndAsync()
        $stderr=$proc.StandardError.ReadToEndAsync()
        $clock=[Diagnostics.Stopwatch]::StartNew()
        while(!$proc.WaitForExit(30)){
            [Windows.Forms.Application]::DoEvents()
            Assert-TargetVisible
            if($clock.Elapsed.TotalSeconds -gt 50){throw 'Lab timeout'}
        }
        if($proc.ExitCode -ne 0){throw "Lab exit $($proc.ExitCode): $($stderr.Result)"}
        Assert-TargetVisible
        foreach($line in ($stdout.Result -split '\r?\n')){
            if(!$line.Trim()){continue}
            $line | ConvertFrom-Json
        }
    }finally{
        if($proc){if(!$proc.HasExited){$proc.Kill()};$proc.Dispose()}
        if($form){$form.Dispose()}
        if($bitmap){$bitmap.Dispose()}
        [void][StudioFrostTest]::SetThreadDpiAwarenessContext($previous)
    }
}

$samples=if($SelfTest){
    foreach($v in $values){[pscustomobject]@{sigma=$v;row=[StudioFrostTest]::Reference($v,[bool]$HighRange)}}
}else{Get-GpuSamples}
if($samples.Count -ne $values.Count){throw "Expected $($values.Count) rows, got $($samples.Count)"}
$seen=@{}
$edge=if($HighRange){450}else{150}
$half=if($HighRange){230}else{50}
$summary=for($i=0;$i -lt $values.Count;$i++){
    $s=$values[$i]
    $sample=$samples[$i]
    if($null -eq $sample.sigma -or [double]$sample.sigma -ne $s){throw "Bad sigma at row $i"}
    if($sample.row -is [string]){$sample.row=[Convert]::FromBase64String($sample.row)}
    if($sample.row.Count -ne 900){throw "Bad row length at $s"}
    $ref=[StudioFrostTest]::Reference($s,[bool]$HighRange)
    $row=[int[]]$sample.row
    $maxErr=0
    $hysteresis=0
    $spread=0
    $variation=0
    for($x=0;$x -lt 900;$x++){
        if($row[$x] -lt 0 -or $row[$x] -gt 255){throw "Channel out of range at $x"}
        $maxErr=[Math]::Max($maxErr,[Math]::Abs($ref[$x]-$row[$x]))
        if($seen.ContainsKey($s)){$hysteresis=[Math]::Max($hysteresis,[Math]::Abs($seen[$s][$x]-$row[$x]))}
        if($x -ge ($edge-$half) -and $x -lt ($edge+$half)){
            $spread+=[Math]::Abs($row[$x]-[StudioFrostTest]::Pattern($x,[bool]$HighRange))
            if($row[$x] -lt $row[$x-1]){throw "Non-monotonic edge at $s, $x"}
        }
        if($x -ge 640 -and $x -lt 752){$variation+=[Math]::Pow($row[$x]-127.5,2)}
    }
    if($maxErr -gt $(if($HighRange){3}else{1}) -or ($s -eq 0 -and $maxErr)){throw "Gaussian reference mismatch sigma $s max=$maxErr"}
    if($hysteresis -gt 1){throw "Sweep mismatch sigma $s max=$hysteresis"}
    $jump=$row[$edge]-$row[$edge-1]
    $expected=$ref[$edge]-$ref[$edge-1]
    $width=$spread/255*[Math]::Sqrt([Math]::PI/2)
    if($i -gt 0){
        $step=($width-$previousWidth)/($s-$values[$i-1])
        $tolerance=if($HighRange){0.45}else{0.17}
        if([Math]::Abs(1-$step) -gt $tolerance){throw "Width jump at sigma $s ($step)"}
    }
    if([Math]::Abs($jump-$expected) -gt 2){throw "Residual hard edge at $s"}
    if(!$HighRange -and [Math]::Abs($row[450]-$jump) -gt 3){throw "Line peak mismatch at $s"}
    if($HighRange -and [Math]::Abs($width-$s) -gt [Math]::Max(0.25,0.035*$s)){throw "High sigma $s width $width"}
    $previousWidth=$width
    $seen[$s]=$row
    [pscustomobject]@{sigma=$s;spread=[math]::Round($width,3);edgeStep=$jump;expectedStep=$expected;linePeak=if(!$HighRange){$row[450]};stripeRms=if(!$HighRange){[math]::Round([Math]::Sqrt($variation/112),2)};maxErr=$maxErr;reverseErr=$hysteresis}
}
if(!$SelfTest){
    $resultsDir=Join-Path $env:TEMP StudioFrostLab
    New-Item $resultsDir -ItemType Directory -Force|Out-Null
    $prefix=if($HighRange){"high-"}else{""}
    $summary|Export-Csv (Join-Path $resultsDir ($prefix+"measurements.csv")) -NoTypeInformation
    $samples|ConvertTo-Json -Depth 5 -Compress|Set-Content (Join-Path $resultsDir ($prefix+"profiles.json")) -Encoding utf8
}
$summary|Format-Table -AutoSize
if($SelfTest){'CPU SELF-TEST ONLY'}elseif($HighRange){'PASS: 39 live rows, 900 pixels per row, full/half/quarter boundaries and reverse scan'}else{'PASS: 21 live rows, 900 pixels per row, Gaussian edge, line, stripe and reverse scan'}
