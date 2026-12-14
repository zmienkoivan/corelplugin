param(
 [Parameter(Mandatory=$true)][string]$Python,
 [string]$OutputDirectory
)

# Opt-in native Corel QA. Run only when no other native QA is running. Owns
# four new fixture documents; never saves or closes a user's document and never
# sends a PDF to a watched printer folder. Whole-artwork rasterization is OFF.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(-not $OutputDirectory){$OutputDirectory=Join-Path $root 'release/qa/sub-shadows-native'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $out -Force|Out-Null
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $root 'addon/VanyaToolsNative/VanyaTools.Native.dll'))
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$export=$assembly.GetType('VanyaTools.Native.SportPrintExporter').GetMethod('Export',$static)
$optionsType=$assembly.GetType('VanyaTools.Native.SubPrintRasterOptions',$true)
if($export.GetParameters().Count -ne 10){throw 'Expected Export(..., SubPrintRasterOptions) as the tenth parameter.'}
function Set-Option($options,[string]$name,$value){
 $property=$optionsType.GetProperty($name,$instance)
 if($property){$property.SetValue($options,$value,$null);return}
 $optionsType.GetField($name,$instance).SetValue($options,$value)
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
function Assert-Numbers($expected,$actual,[string]$label){
 if($expected.Count -ne $actual.Count){throw ($label+' member count changed.')}
 for($i=0;$i -lt $expected.Count;$i++){
  if([Math]::Abs(([double]$expected[$i])-([double]$actual[$i])) -gt .001){throw ($label+' changed: '+($actual -join ','))}
 }
}
function Ids($range){
 $ids=@();foreach($value in $range){$ids+=([int]$value.StaticID)}
 return @($ids|Sort-Object)
}
function Assert-Ids($expected,$actual,[string]$label){
 if(($expected -join ',') -ne ($actual -join ',')){throw ($label+' changed: '+($actual -join ','))}
}
function Shadow-State($shadow){
 return @([double]$shadow.OffsetX,[double]$shadow.OffsetY,[double]$shadow.Opacity,[double]$shadow.Feather,[double]$shadow.MergeMode)
}

$app=New-Object -ComObject CorelDRAW.Application.27
$assembly.GetType('VanyaTools.Native.CorelApp').GetMethod('SetHostApplication',$static).Invoke($null,@($app))
$original=$app.ActiveDocument;$originalPage=$null
if($original){$originalPage=$original.ActivePage}
$preExisting=@();foreach($existing in $app.Documents){$preExisting+=$existing}
$owned=$null;$records=@()
$cases=@(
 @{Name='normal-selection';Merge=0;Scope='selection'},
 @{Name='multiply-selection';Merge=9;Scope='selection'},
 @{Name='multiply-control-only';Merge=9;Scope='control'},
 @{Name='multiply-whole-page';Merge=9;Scope='page'}
)
try{
 foreach($case in $cases){
  try{
   $doc=$app.CreateDocument()
   foreach($existing in $preExisting){if([object]::Equals($doc,$existing)){throw 'Corel returned a pre-existing document for QA.'}}
   $owned=$doc;$doc.Unit=3;$doc.ActivePage.SetSize(170,125)
   $layer=$doc.ActiveLayer
   $background=$layer.CreateRectangle2(15,20,135,85,0,0,0,0)
   $background.Name='QA yellow background remains vector'
   $background.Fill.ApplyUniformFill($app.CreateRGBColor(240,210,90));$background.Outline.SetNoOutline()
   $body=$layer.CreateRectangle2(28,52,42,26,3,3,3,3)
   $body.Name='QA blue vector control with colored live shadow'
   $body.Fill.ApplyUniformFill($app.CreateRGBColor(20,80,230));$body.Outline.SetNoOutline()
   # Flat=0, Gaussian=4, Linear=0, Normal=0, Multiply=9 in VGCore 27.
   $effect=$body.CreateDropShadow(0,70,20,12,-9,$app.CreateRGBColor(75,10,110),4,0,-45,1,1,[int]$case.Merge)
   $shadow=$effect.DropShadow;$proxy=$shadow.ShadowGroup
   if($null -eq $proxy){throw 'No live shadow fixture.'}
   $accent=$layer.CreateEllipse2(108,76,15,11,0,360,$false)
   $accent.Name='QA red vector accent'
   $accent.Fill.ApplyUniformFill($app.CreateRGBColor(230,45,25));$accent.Outline.SetNoOutline()
   $all=$doc.ActivePage.Shapes.All()
   $rootIds=Ids $all;$bodyBox=Box $body;$shadowBox=Box $proxy
   $backgroundBox=Box $background;$accentBox=Box $accent;$shadowState=Shadow-State $shadow
   $pageState=@([double]$doc.ActivePage.LeftX,[double]$doc.ActivePage.BottomY,[double]$doc.ActivePage.SizeWidth,[double]$doc.ActivePage.SizeHeight)
   $layerName=[string]$layer.Name
   if($case.Scope -eq 'page'){$doc.ClearSelection()}
   elseif($case.Scope -eq 'control'){
    $control=$app.CreateShapeRange();$control.Add($body)
    # CreateSelection may implicitly select Corel's companion. Check the exact
    # control-only input directly as well, before making the real UI selection.
    $include=$assembly.GetType('VanyaTools.Native.SubPrintShadows',$true).GetMethod('IncludeCompanions',$static)
    $withCompanion=$include.Invoke($null,@($app,$control))
    Assert-Ids @(([int]$body.StaticID),([int]$proxy.StaticID)) (Ids $withCompanion) 'Control-only IncludeCompanions'
    if([int]$control.Count -ne 1){throw 'IncludeCompanions changed the original control-only range.'}
    $control.CreateSelection()
   }else{$all.CreateSelection()}
   $selectionIds=Ids $app.ActiveSelectionRange
   $doc.Dirty=$false
   $options=[Activator]::CreateInstance($optionsType,$true)
   Set-Option $options 'Enabled' ([bool]$false)
   Set-Option $options 'Cmyk' ([bool]$false)
   Set-Option $options 'Dpi' ([int]300)
   $selected=($case.Scope -ne 'page')
   Write-Output ('Starting shadow-only SUB QA: '+$case.Name)
   $result=$export.Invoke($null,@([string]$out,[int]300,[bool]$selected,$false,$false,[string]'SUB',$null,[double]2,$false,$options))
   $width=[double](Read-Member $result 'WidthMm');$height=[double](Read-Member $result 'HeightMm')
   $path=[string](Read-Member $result 'Path')
   if($case.Scope -eq 'page'){
    Assert-Numbers @($pageState[2],$pageState[3]) @($width,$height) 'Whole-page PDF size'
   }elseif($width -lt $shadowBox[2]+3.98 -or $height -lt $shadowBox[3]+3.98){throw 'PDF crops shadow-inclusive selection bounds.'}
   Assert-Numbers $bodyBox (Box $body) 'Source vector control'
   Assert-Numbers $shadowBox (Box $shadow.ShadowGroup) 'Source shadow bounds'
   Assert-Numbers $backgroundBox (Box $background) 'Source background'
   Assert-Numbers $accentBox (Box $accent) 'Source accent'
   Assert-Numbers $shadowState (Shadow-State $shadow) 'Source live-shadow settings'
   Assert-Numbers $pageState @([double]$doc.ActivePage.LeftX,[double]$doc.ActivePage.BottomY,[double]$doc.ActivePage.SizeWidth,[double]$doc.ActivePage.SizeHeight) 'Source page'
   Assert-Ids $rootIds (Ids ($doc.ActivePage.Shapes.All())) 'Source root IDs/count'
   Assert-Ids $selectionIds (Ids $app.ActiveSelectionRange) 'Source selection'
   if([bool]$doc.Dirty){throw 'Export dirtied the source.'}
   if(-not [object]::Equals($app.ActiveDocument,$doc)){throw 'Export did not restore the source document.'}
   if([string]$doc.ActiveLayer.Name -ne $layerName -or -not [object]::Equals($doc.ActiveLayer,$layer)){throw 'Export did not restore the source active layer.'}
   if([int]$body.Effects.Count -ne 1 -or [int]$body.Effects.Item(1).Type -ne 5){throw 'Source live drop shadow was changed or removed.'}
   $records+=@{Name=$case.Name;Pdf=$path;Merge=[int]$case.Merge;Scope=$case.Scope;Dpi=300;Width=$width;Height=$height;ShadowBounds=$shadowBox;BodyBounds=$bodyBox;SourceRootIds=$rootIds;SourceSelectionIds=$selectionIds}
  }finally{
   if($owned){try{$owned.Dirty=$false;$owned.Close()}finally{$owned=$null}}
  }
 }
 $records|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $out 'results.json') -Encoding UTF8
}finally{
 if($owned){try{$owned.Dirty=$false;$owned.Close()}catch{Write-Warning ('Could not close the owned fixture: '+$_.Exception.Message)}}
 if($original){try{$original.Activate();if($originalPage){$originalPage.Activate()}}catch{Write-Warning ('Could not restore the original view: '+$_.Exception.Message)}}
}

$pdfCheck=@'
import json, math, sys
from pathlib import Path
from pypdf import PdfReader
from pypdf.generic import ContentStream
rows=json.loads(Path(sys.argv[1]).read_text(encoding='utf-8-sig'))
def concat(m,n):
    a,b,c,d,e,f=m; A,B,C,D,E,F=n
    return(a*A+c*B,b*A+d*B,a*C+c*D,b*C+d*D,a*E+c*F+e,b*E+d*F+f)
for row in rows:
    reader=PdfReader(row['Pdf']); assert len(reader.pages)==1
    page=reader.pages[0]; mm=[float(page.mediabox.width)*25.4/72,float(page.mediabox.height)*25.4/72]
    assert abs(mm[0]-row['Width'])<.02 and abs(mm[1]-row['Height'])<.02,(row['Name'],'page size',mm)
    placements=[]; paints=[]
    def walk(stream,resources,matrix=(1.,0.,0.,1.,0.,0.),blend='/Normal',depth=0):
        assert depth<32,'Unexpected recursive PDF forms'
        stack=[]
        for args,op in ContentStream(stream,reader).operations:
            if op==b'q': stack.append((matrix,blend))
            elif op==b'Q': matrix,blend=stack.pop()
            elif op==b'cm': matrix=concat(matrix,tuple(map(float,args)))
            elif op==b'gs':
                state=resources['/ExtGState'][args[0]].get_object()
                blend=state.get('/BM',blend)
            elif op in (b'f',b'f*',b'F',b'S',b's',b'B',b'B*',b'b',b'b*'): paints.append(op)
            elif op==b'Do':
                obj=resources['/XObject'][args[0]].get_object()
                if obj.get('/Subtype')=='/Image':
                    width=math.hypot(matrix[0],matrix[1])*25.4/72
                    height=math.hypot(matrix[2],matrix[3])*25.4/72
                    placements.append((obj,width,height,blend))
                elif obj.get('/Subtype')=='/Form':
                    transform=tuple(map(float,obj.get('/Matrix',[1,0,0,1,0,0])))
                    walk(obj,obj.get('/Resources',resources),concat(matrix,transform),blend,depth+1)
    walk(page.get_contents(),page['/Resources'])
    assert len(placements)==1,(row['Name'],'expected ONLY shadow bitmap, preserving vector artwork',len(placements))
    assert len(paints)>=(1 if row['Scope']=='control' else 3),(row['Name'],'lost vector controls/background',len(paints))
    image,width,height,blend=placements[0]
    assert '/SMask' in image,(row['Name'],'shadow lacks alpha soft mask')
    assert '/Mask' not in image,(row['Name'],'unexpected color-key mask')
    assert 'DCTDecode' not in str(image.get('/Filter')),(row['Name'],'lossy shadow compression')
    assert abs(width-row['ShadowBounds'][2])<.03 and abs(height-row['ShadowBounds'][3])<.03,(row['Name'],'shadow physical extent',width,height)
    assert abs(int(image['/Width'])-width*row['Dpi']/25.4)<=2.1,(row['Name'],'horizontal shadow DPI')
    assert abs(int(image['/Height'])-height*row['Dpi']/25.4)<=2.1,(row['Name'],'vertical shadow DPI')
    cs=image['/ColorSpace'].get_object()
    while isinstance(cs,list) and cs[0]=='/Indexed': cs=cs[1].get_object()
    components=cs[1].get_object()['/N'] if isinstance(cs,list) and cs[0]=='/ICCBased' else {'/DeviceRGB':3,'/DeviceCMYK':4,'/DeviceGray':1}.get(str(cs))
    assert components in (3,4),(row['Name'],'colored shadow changed to grayscale',cs)
    alpha=image['/SMask'].get_object()
    assert int(alpha['/Width'])==int(image['/Width']) and int(alpha['/Height'])==int(image['/Height']),(row['Name'],'alpha dimensions')
    data=alpha.get_data(); assert min(data)<max(data) and max(data)>0,(row['Name'],'alpha is empty or opaque')
    bm=str(blend)
    if row['Merge']==9: assert '/Multiply' in bm,(row['Name'],'Multiply not preserved',bm)
    if row['Scope']!='control': assert width*height<row['Width']*row['Height']*.5,(row['Name'],'whole artwork unexpectedly rasterized')
    print(json.dumps({'case':row['Name'],'mm':mm,'shadow_mm':[width,height],'shadow_pixels':[int(image['/Width']),int(image['/Height'])],'vector_paints':len(paints),'blend':bm,'alpha_extrema':[min(data),max(data)]}))
print('Native SUB shadow-only QA passed: vectors, shadow alpha/color/blend/DPI, page size and unchanged source state.')
'@
$pdfCheck|& $Python -B - (Join-Path $out 'results.json')
if($LASTEXITCODE -ne 0){throw 'Generated shadow-only SUB PDFs failed structural checks.'}
