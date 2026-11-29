[CmdletBinding()]
param([string]$AssemblyPath = '', [string]$ModelFile = '', [string]$PreviewPath = '',
    [ValidateRange(0,90)][double]$MetalTransparency=0, [ValidateRange(0,90)][double]$GlassTransparency=85,
    [switch]$DetailView, [switch]$BareFrame, [ValidateRange(0,120)][double]$Explode=0)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Web.Extensions
$repo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $AssemblyPath){
    $AssemblyPath=Join-Path $repo 'addon\VanyaToolsNative\VanyaTools.Native.dll'
}
$assembly=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$ot=$assembly.GetType('VanyaTools.Native.LoftPartitionOptions',$true)
if($ModelFile){$options=$assembly.GetType('VanyaTools.Native.LoftPartitionOutput').GetMethod('Load').Invoke($null,@([string]$ModelFile))}
else{$options=[Activator]::CreateInstance($ot,$true)}
$wt=$assembly.GetType('VanyaTools.Native.LoftPartition3DWindow',$true)
$window=[Activator]::CreateInstance($wt,[Reflection.BindingFlags]'Instance,Public,NonPublic',$null,@($options,$null),$null)
$window.Title+=' · '+$assembly.GetName().Version.ToString()
$viewFlags=[Reflection.BindingFlags]'Instance,NonPublic'
$wt.GetField('_metalTransparency',$viewFlags).GetValue($window).Value=$MetalTransparency
$wt.GetField('_glassTransparency',$viewFlags).GetValue($window).Value=$GlassTransparency
if($BareFrame){foreach($name in @('_glass','_front','_rear')){$wt.GetField($name,$viewFlags).GetValue($window).IsChecked=$false}}
$wt.GetField('_explode',$viewFlags).GetValue($window).Value=$Explode
if($PreviewPath -or $DetailView){
    if($PreviewPath){$window.Left=-20000;$window.Top=-20000;$window.ShowInTaskbar=$false}
    $timer=[Windows.Threading.DispatcherTimer]::new();$timer.Interval=[TimeSpan]::FromMilliseconds(200)
    $watch=[Diagnostics.Stopwatch]::StartNew();$script:frames=0;$script:previewFailure=$null
    $timer.Add_Tick({
        try{
            $status=$wt.GetField('_status',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($window)
            $scene=$wt.GetField('_scene',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($window)
            if($status.Text.StartsWith('Не удалось')){throw $status.Text}
            if($watch.Elapsed.TotalSeconds -gt 120){throw '3D build timed out'}
            if(-not $scene){return}
            $script:frames++
            if($DetailView -and $script:frames -eq 1){
                $wt.GetField('_glass',$viewFlags).GetValue($window).IsChecked=$false
                $zone=if($scene.Fabrication.Model.Members | Where-Object Id -eq 'L-V01'){'L'}else{'R'}
                $post=$scene.Fabrication.Model.Members | Where-Object Id -eq ($zone+'-V01')
                $rail=$scene.Fabrication.Model.Members | Where-Object Id -eq ($zone+'-H02-01')
                if(-not $post -or -not $rail){throw 'Detail preview requires a side zone'}
                $wt.GetField('_target',$viewFlags).SetValue($window,[Windows.Media.Media3D.Point3D]::new(($post.X+$post.Width/2),($rail.Y+$rail.Height/2),-20))
                $wt.GetField('_yaw',$viewFlags).SetValue($window,[double]145);$wt.GetField('_pitch',$viewFlags).SetValue($window,[double]18)
                $wt.GetField('_distance',$viewFlags).SetValue($window,[double]280)
                $null=$wt.GetMethod('Camera',$viewFlags).Invoke($window,@())
            }
            if($script:frames -lt 3){return}
            if(-not $PreviewPath){$timer.Stop();return}
            $timer.Stop();$window.Content.UpdateLayout()
            $width=[int][Math]::Ceiling($window.Content.ActualWidth+$window.Content.Margin.Left+$window.Content.Margin.Right);$height=[int][Math]::Ceiling($window.Content.ActualHeight+$window.Content.Margin.Top+$window.Content.Margin.Bottom)
            $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
            $white=[Windows.Media.DrawingVisual]::new();$dc=$white.RenderOpen();$dc.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$width,$height));$dc.Close();$bmp.Render($white)
            $bmp.Render($window.Content);$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
            $stream=[IO.File]::Create([IO.Path]::GetFullPath($PreviewPath));try{$encoder.Save($stream)}finally{$stream.Dispose()}
            $window.Close()
        }catch{$script:previewFailure=$_.Exception.Message;$timer.Stop();$window.Close()}
    })
    $timer.Start()
}
$null=$window.ShowDialog()
if($script:previewFailure){throw $script:previewFailure}
if($PreviewPath){Write-Output "3D preview: $PreviewPath"}
