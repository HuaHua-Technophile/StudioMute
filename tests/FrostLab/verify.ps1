[CmdletBinding(DefaultParameterSetName='Live')]
param(
 [Parameter(Mandatory,ParameterSetName='Live')][string]$Exe,
 [Parameter(Mandatory,ParameterSetName='Self')][switch]$SelfTest,
 [Parameter(ParameterSetName='Live')][ValidateRange(-1,255)][int]$ScreenIndex=-1,
 [Parameter(ParameterSetName='Live')][switch]$Cover,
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
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hwnd,uint affinity);
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr hwnd,out uint affinity);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint direction);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,uint attr,out int value,int size);
    // Hit-testing alone can miss click-through overlays and windows below
    // the excluded cover. Reject other visible windows over the test card.
    public static bool IsUnobstructed(IntPtr target, IntPtr cover, int[] bounds) {
        var rect = new int[4];
        var current = target;
        for(int i=0;i<4096;i++) {
            current = GetWindow(current,3); // GW_HWNDPREV
            if(current==IntPtr.Zero) return true;
            if(current==cover || !IsWindowVisible(current)) continue;
            if(!GetWindowRect(current,rect)) return false;
            if(rect[2]<=bounds[0] || rect[3]<=bounds[1] || rect[0]>=bounds[2] || rect[1]>=bounds[3]) continue;
            if(DwmGetWindowAttribute(current,14,out int cloaked,4)==0 && cloaked!=0) continue;
            return false;
        }
        return false;
    }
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
    $coverHandle=[intptr]::Zero
    if($shield){
        $coverHandle=$shield.Handle
        [uint32]$affinity=0
        if(![StudioFrostTest]::GetWindowDisplayAffinity($coverHandle,[ref]$affinity) -or $affinity -ne 17){
            throw 'Window capture exclusion lost'
        }
    }
    if(![StudioFrostTest]::IsUnobstructed($form.Handle,$coverHandle,$rect)){throw 'Calibration target covered by another window'}
    foreach($y in 8,300,591){
        for($x=-192;$x -lt 1100;$x+=32){
            $expected=if($shield -and $x -ge 0 -and $x -lt 900){$coverHandle}else{$form.Handle}
            if(![StudioFrostTest]::IsOurs($expected,$left+$x,$top+$y)){throw "Target occluded at $x,$y"}
        }
    }
}

function Get-GpuSamples {
    Add-Type -AssemblyName System.Windows.Forms,System.Drawing
    $previous=[StudioFrostTest]::SetThreadDpiAwarenessContext([intptr](-4))
    if(!$previous.ToInt64()){throw 'Cannot set physical pixel mode'}
    $form=$null
    $shield=$null
    $bitmap=$null
    $proc=$null
    try{
        $screen=$screens[$ScreenIndex]
        if($screen.WorkingArea.Width -lt 1300 -or $screen.WorkingArea.Height -lt 600){throw "Screen $ScreenIndex cannot fit the calibration target"}
        $left=$screen.WorkingArea.X+[int](($screen.WorkingArea.Width-900)/2)
        $top=$screen.WorkingArea.Y+[int](($screen.WorkingArea.Height-600)/2)
        $form=[Windows.Forms.Form]::new()
        $form.TopMost=$true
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
        # First show can recreate the form when crossing a DPI boundary.
        if(![StudioFrostTest]::SetWindowPos($form.Handle,[intptr](-1),($left-200),$top,1300,600,80)){throw 'Cannot settle test card'}
        [Windows.Forms.Application]::DoEvents()
        [void][StudioFrostTest]::DwmFlush()
        Assert-TargetVisible
        if($Cover){
            # The opaque foreground window must be absent from the duplicated texture.
            $shield=[Windows.Forms.Form]::new()
            $shield.FormBorderStyle='None'
            $shield.AutoScaleMode='None'
            $shield.ShowInTaskbar=$false
            $shield.StartPosition='Manual'
            $shield.TopMost=$true
            $shield.BackColor=[Drawing.Color]::Magenta
            $shield.Bounds=[Drawing.Rectangle]::new($left,$top,900,600)
            if(![StudioFrostTest]::SetWindowDisplayAffinity($shield.Handle,17)){throw 'Cannot exclude test cover'}
            if(![StudioFrostTest]::SetWindowPos($shield.Handle,[intptr](-1),$left,$top,900,600,80)){throw 'Cannot place test cover'}
            $shield.Refresh()
            [Windows.Forms.Application]::DoEvents()
            [void][StudioFrostTest]::DwmFlush()
            Assert-TargetVisible
        }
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
        $identity=$stderr.Result.Trim()
        if(!$identity.StartsWith("DXGI output=$($screen.DeviceName) adapter=")){throw "Unexpected output: $identity"}
        Write-Host "$identity cover=$Cover"
        foreach($line in ($stdout.Result -split '\r?\n')){
            if(!$line.Trim()){continue}
            $line | ConvertFrom-Json
        }
    }finally{
        if($proc){if(!$proc.HasExited){$proc.Kill()};$proc.Dispose()}
        if($shield){$shield.Dispose()}
        if($form){$form.Dispose()}
        if($bitmap){$bitmap.Dispose()}
        [void][StudioFrostTest]::SetThreadDpiAwarenessContext($previous)
    }
}

if(!$SelfTest){
    Add-Type -AssemblyName System.Windows.Forms
    $screens=@([Windows.Forms.Screen]::AllScreens|Sort-Object DeviceName)
    if(!$screens.Count -or $ScreenIndex -ge $screens.Count){throw "Invalid screen index $ScreenIndex"}
    if($ScreenIndex -eq -1){
        for($index=0;$index -lt $screens.Count;$index++){
            & $PSCommandPath -Exe $Exe -ScreenIndex $index -Cover:$Cover -HighRange:$HighRange
        }
        return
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
    $prefix="screen-$ScreenIndex-"
    if($Cover){$prefix+="covered-"}
    if($HighRange){$prefix+="high-"}
    $summary|Export-Csv (Join-Path $resultsDir ($prefix+"measurements.csv")) -NoTypeInformation
    $samples|ConvertTo-Json -Depth 5 -Compress|Set-Content (Join-Path $resultsDir ($prefix+"profiles.json")) -Encoding utf8
}
$summary|Format-Table -AutoSize
if($SelfTest){'CPU SELF-TEST ONLY'}elseif($HighRange){'PASS: 39 live rows, 900 pixels per row, full/half/quarter boundaries and reverse scan'}else{'PASS: 21 live rows, 900 pixels per row, Gaussian edge, line, stripe and reverse scan'}
