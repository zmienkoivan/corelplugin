param(
    [Parameter(Mandatory=$true)][string]$Python,
    [string]$OutputDirectory,
    [int[]]$Dpis=@(150,300),
    [switch]$SkipWholePage
)

# Native, opt-in Corel QA. Only this script's new fixture document is edited or
# closed. It never saves a user CDR, changes visibility, quits Corel or sends a
# PDF to a watched printer folder. PDF checks run after the fixture is closed.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $OutputDirectory){$OutputDirectory=Join-Path $root 'release/qa/sub-raster-native'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $out -Force|Out-Null
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $root 'addon/VanyaToolsNative/VanyaTools.Native.dll'))
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$export=$assembly.GetType('VanyaTools.Native.SportPrintExporter').GetMethod('Export',$static)
$optionsType=$assembly.GetType('VanyaTools.Native.SubPrintRasterOptions',$true)
if($export.GetParameters().Count -ne 10){throw 'Expected Export(..., SubPrintRasterOptions) as the tenth parameter.'}
foreach($dpi in $Dpis){if($dpi -notin @(150,300,600)){throw 'QA DPI must be 150, 300 or 600.'}}

function Set-Option($options,[string]$name,$value){
 $property=$optionsType.GetProperty($name,$instance)
 if($property){$property.SetValue($options,$value,$null);return}
 $field=$optionsType.GetField($name,$instance)
 if(-not $field){throw ('Missing raster option '+$name)}
 $field.SetValue($options,$value)
}
function Read-Member($value,[string]$name){
 $type=$value.GetType();$field=$type.GetField($name,$instance)
 if($field){return $field.GetValue($value)}
 return $type.GetProperty($name,$instance).GetValue($value,$null)
}
function Box($value){
 [double]$x=0;[double]$y=0;[double]$w=0;[double]$h=0
 $value.GetBoundingBox([ref]$x,[ref]$y,[ref]$w,[ref]$h,$true)
 return @($x,$y,$w,$h)
}
function Assert-Box($expected,$actual,[string]$label){
 for($i=0;$i -lt 4;$i++){if([Math]::Abs($expected[$i]-$actual[$i]) -gt .001){throw ($label+' changed: '+($actual -join ','))}}
}
function Union-Boxes($a,$b){
 $x=[Math]::Min(([double]$a[0]),([double]$b[0]));$y=[Math]::Min(([double]$a[1]),([double]$b[1]))
 $right=[Math]::Max((([double]$a[0])+([double]$a[2])),(([double]$b[0])+([double]$b[2])))
 $top=[Math]::Max((([double]$a[1])+([double]$a[3])),(([double]$b[1])+([double]$b[3])))
 # Parentheses prevent PowerShell's comma operator from turning subtraction
 # into Object[] arithmetic while constructing the return array.
 return @($x,$y,($right-$x),($top-$y))
}

$app=New-Object -ComObject CorelDRAW.Application.27
$assembly.GetType('VanyaTools.Native.CorelApp').GetMethod('SetHostApplication',$static).Invoke($null,@($app))
$original=$app.ActiveDocument;$originalPage=$null
if($original){$originalPage=$original.ActivePage}
$preExisting=@();foreach($existing in $app.Documents){$preExisting+=$existing}
$owned=$null;$records=@()
try{
 $doc=$app.CreateDocument()
 foreach($existing in $preExisting){if([object]::Equals($doc,$existing)){throw 'Corel returned a pre-existing document for QA.'}}
 $owned=$doc;$doc.Unit=3;$doc.ActivePage.SetSize(170,125)
 $layer=$doc.ActiveLayer
 $body=$layer.CreateRectangle2(28,52,42,26,3,3,3,3)
 $body.Name='QA blue control with live drop shadow'
 $body.Fill.ApplyUniformFill($app.CreateRGBColor(20,80,230));$body.Outline.SetNoOutline()
 # Values verified from the installed VGCore typelib: Flat=0, Gaussian=4,
 # Linear=0, MergeNormal=0. Offset units follow document.Unit=millimetres.
 $effect=$body.CreateDropShadow(0,70,20,12,-9,$app.CreateRGBColor(0,0,0),4,0,-45,1,1,0)
 $shadow=$effect.DropShadow;$shadowShape=$shadow.ShadowGroup
 if($shadowShape -eq $null){throw 'Corel did not create a real live shadow fixture.'}
 $accent=$layer.CreateEllipse2(108,76,15,11,0,360,$false)
 $accent.Name='QA red accent'
 $accent.Fill.ApplyUniformFill($app.CreateRGBColor(230,45,25));$accent.Outline.SetNoOutline()
 $range=$doc.ActivePage.Shapes.All()
 $rangeBox=Box $range;$bodyBox=Box $body;$shadowBox=Box $shadowShape
 $fullBox=Union-Boxes $rangeBox $shadowBox
 $bodyId=[int]$body.StaticID;$sourceCount=[int]$range.Count
 $shadowState=@([double]$shadow.OffsetX,[double]$shadow.OffsetY,[double]$shadow.Opacity,[double]$shadow.Feather)
 $pageState=@([double]$doc.ActivePage.LeftX,[double]$doc.ActivePage.BottomY,[double]$doc.ActivePage.SizeWidth,[double]$doc.ActivePage.SizeHeight)
 $doc.Dirty=$false # Simulate a clean saved source; export must restore this flag.
 Write-Output ('Source selection bounds: '+($rangeBox -join ', '))
 Write-Output ('Control bounds: '+($bodyBox -join ', '))
 Write-Output ('DropShadow.ShadowGroup bounds: '+($shadowBox -join ', '))
 Write-Output ('Shadow-inclusive union: '+($fullBox -join ', '))
 $cases=@()
 foreach($dpi in $Dpis){foreach($cmyk in @($false,$true)){$cases+=@{Dpi=[int]$dpi;Cmyk=[bool]$cmyk;Selected=$true}}}
 if(-not $SkipWholePage){foreach($cmyk in @($false,$true)){$cases+=@{Dpi=300;Cmyk=[bool]$cmyk;Selected=$false}}}
 foreach($case in $cases){
  $options=[Activator]::CreateInstance($optionsType,$true)
  Set-Option $options 'Enabled' ([bool]$true)
  Set-Option $options 'Cmyk' ([bool]$case.Cmyk)
  Set-Option $options 'Dpi' ([int]$case.Dpi)
  $doc.Activate()
  if($case.Selected){$range.CreateSelection()}else{$doc.ClearSelection()}
  $model=if($case.Cmyk){'CMYK'}else{'RGB'}
  $scope=if($case.Selected){'selection'}else{'page'}
  $name=$model+'-'+$case.Dpi+'-'+$scope
  Write-Output ('Starting opaque SUB raster QA: '+$name)
  # Global DPI stays 300 so the selected raster DPI must travel all the way to
  # PDF publication rather than being downsampled back to the global setting.
  $result=$export.Invoke($null,@([string]$out,[int]300,[bool]$case.Selected,$false,$false,[string]'SUB',$null,[double]2,$false,$options))
  $width=[double](Read-Member $result 'WidthMm');$height=[double](Read-Member $result 'HeightMm')
  $path=[string](Read-Member $result 'Path')
  if($case.Selected){
   if($width -lt $fullBox[2]+3.98 -or $height -lt $fullBox[3]+3.98){throw 'Selection PDF crops shadow-inclusive bounds or loses the 2 mm margins.'}
  }elseif([Math]::Abs($width-$pageState[2]) -gt .001 -or [Math]::Abs($height-$pageState[3]) -gt .001){throw 'Whole-page PDF changed physical page size.'}
  Assert-Box $bodyBox (Box $body) 'Source control geometry'
  Assert-Box $shadowBox (Box $shadow.ShadowGroup) 'Source shadow geometry'
  Assert-Box $rangeBox (Box $range) 'Source artwork geometry'
  Assert-Box $pageState @([double]$doc.ActivePage.LeftX,[double]$doc.ActivePage.BottomY,[double]$doc.ActivePage.SizeWidth,[double]$doc.ActivePage.SizeHeight) 'Source page'
  Assert-Box $shadowState @([double]$shadow.OffsetX,[double]$shadow.OffsetY,[double]$shadow.Opacity,[double]$shadow.Feather) 'Source live-shadow settings'
  if([int]$body.StaticID -ne $bodyId -or [int]$doc.ActivePage.Shapes.Count -ne $sourceCount){throw 'Source objects were replaced or deleted.'}
  if([bool]$doc.Dirty){throw 'Export dirtied the source document.'}
  if(-not [object]::Equals($app.ActiveDocument,$doc)){throw 'Original QA source document was not restored.'}
  $expectedSelection=if($case.Selected){$sourceCount}else{0}
  if([int]$app.ActiveSelectionRange.Count -ne $expectedSelection){throw 'Original source selection was not restored.'}
  $records+=@{Name=$name;Pdf=$path;Cmyk=[bool]$case.Cmyk;Dpi=[int]$case.Dpi;Selected=[bool]$case.Selected;Width=$width;Height=$height;SourceBounds=$rangeBox;ShadowBounds=$shadowBox;FullBounds=$fullBox;PageBounds=$pageState}
 }
 $records|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $out 'results.json') -Encoding UTF8
}finally{
 if($owned){try{$owned.Dirty=$false;$owned.Close()}catch{Write-Warning ('Could not close the owned fixture: '+$_.Exception.Message)}}
 if($original){try{$original.Activate();if($originalPage){$originalPage.Activate()}}catch{Write-Warning ('Could not reactivate the original view: '+$_.Exception.Message)}}
}

$pdfCheck=@'
import json, math, sys
from pathlib import Path
from pypdf import PdfReader
from pypdf.generic import ContentStream

rows=json.loads(Path(sys.argv[1]).read_text(encoding='utf-8-sig'))
for row in rows:
    reader=PdfReader(row['Pdf']); assert len(reader.pages)==1
    page=reader.pages[0]
    mm=[float(page.mediabox.width)*25.4/72,float(page.mediabox.height)*25.4/72]
    assert abs(mm[0]-row['Width'])<.02 and abs(mm[1]-row['Height'])<.02, (row['Name'],mm)
    images=[]; seen=set()
    def scan(resources):
        for name,ref in resources.get('/XObject',{}).items():
            key=(getattr(ref,'idnum',None),getattr(ref,'generation',None))
            if key in seen: continue
            seen.add(key); item=ref.get_object()
            if item.get('/Subtype')=='/Image': images.append(item)
            elif item.get('/Subtype')=='/Form': scan(item.get('/Resources',resources))
    scan(page['/Resources'])
    assert len(images)==1, (row['Name'],'expected one image including no separate alpha image',len(images))
    image=images[0]
    assert '/SMask' not in image and '/Mask' not in image, (row['Name'],'opaque output still has a mask')
    assert 'DCTDecode' not in str(image.get('/Filter')), (row['Name'],'lossy JPEG compression')
    cs=image['/ColorSpace'].get_object()
    while isinstance(cs,list) and cs[0]=='/Indexed': cs=cs[1].get_object()
    components=cs[1].get_object()['/N'] if isinstance(cs,list) and cs[0]=='/ICCBased' else {'/DeviceRGB':3,'/DeviceCMYK':4}.get(str(cs))
    assert components==(4 if row['Cmyk'] else 3), (row['Name'],'wrong PDF image color model',cs)
    # Native PDF image matrices are recorded in points. Track q/Q and cm so the
    # actual placed image resolution is checked independently of its pixel size.
    matrix=(1.,0.,0.,1.,0.,0.); stack=[]; placements=[]
    def concat(m,n):
        a,b,c,d,e,f=m; A,B,C,D,E,F=n
        return (a*A+c*B,b*A+d*B,a*C+c*D,b*C+d*D,a*E+c*F+e,b*E+d*F+f)
    for args,op in ContentStream(page.get_contents(),reader).operations:
        if op==b'q': stack.append(matrix)
        elif op==b'Q': matrix=stack.pop()
        elif op==b'cm': matrix=concat(matrix,tuple(map(float,args)))
        elif op==b'Do':
            obj=page['/Resources']['/XObject'][args[0]].get_object()
            if obj.get('/Subtype')=='/Image':
                width=math.hypot(matrix[0],matrix[1])*25.4/72
                height=math.hypot(matrix[2],matrix[3])*25.4/72
                placements.append((width,height))
    assert len(placements)==1,(row['Name'],'expected one painted image',placements)
    width,height=placements[0]
    assert abs(int(image['/Width'])-width*row['Dpi']/25.4)<=2.1,(row['Name'],'horizontal DPI mismatch',width,image['/Width'])
    assert abs(int(image['/Height'])-height*row['Dpi']/25.4)<=2.1,(row['Name'],'vertical DPI mismatch',height,image['/Height'])
    # With a blue control and red accent, neutral grey midtones come from the
    # actual drop shadow, not from either solid artwork color or white paper.
    decoded=page.images[0].image.convert('RGB')
    grey=sum(1 for r,g,b in decoded.getdata() if 20<min(r,g,b) and max(r,g,b)<245 and max(r,g,b)-min(r,g,b)<16)
    assert grey>10,(row['Name'],'no visible grey drop-shadow pixels')
    print(json.dumps({'case':row['Name'],'mm':mm,'pixels':[int(image['/Width']),int(image['/Height'])],'color_components':int(components),'opaque':True,'shadow_gray_pixels':grey}))
print('Native SUB raster QA passed: one opaque color image, selected RGB/CMYK/DPI, shadow extent, page dimensions and source state.')
'@
$pdfCheck | & $Python -B - (Join-Path $out 'results.json')
if($LASTEXITCODE -ne 0){throw 'Generated SUB PDFs failed structural or pixel checks.'}
