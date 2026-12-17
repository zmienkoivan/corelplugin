using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VanyaTools.Native;

internal static partial class Program
{
    // Optional manual QA with a local photo. No sample artwork or API keys in the repository.
    private static int PhotoProof(string[] args)
    {
        if(args.Length==5 && (args[0]=="--vector" || args[0]=="--auto" || args[0]=="--auto-white"))
        {
            var source=PrintRestorationImages.Load(args[1]);
            var lines=new System.Collections.Generic.List<PrintLine>();
            if(args[0]=="--auto" || args[0]=="--auto-white")
            {
                source=PrintPhoto.FromBlack(source,CancellationToken.None)??throw new InvalidOperationException("Expected black substrate");
                PrintRestorationImages.Save(source,args[2]);
            }
            else if(args[2]!="-")lines=PrintPhotoLayout.Load(args[2],source.PixelWidth,source.PixelHeight);
            var svg=System.Threading.Tasks.Task.Run(()=>PrintPhotoVector.Build(source,lines,3,int.Parse(args[4]),CancellationToken.None,args[0]=="--auto-white")).GetAwaiter().GetResult();
            File.WriteAllText(args[3],svg);
            var preview=PrintPhotoVector.Preview(svg,source.PixelWidth,source.PixelHeight,1200);
            PrintRestorationImages.Save(preview,args[3]+".png");
            var print=PrintPhotoVector.PrintPng(svg,source.PixelWidth,source.PixelHeight,int.Parse(args[4]));
            PrintRestorationImages.Save(print,Path.ChangeExtension(args[3],".300ppi.png"));
            return 0;
        }
        if(args.Length!=12 || args[0]!="--photo")throw new ArgumentException("--photo source.png output-prefix threshold x1 y1 x2 y2 x3 y3 x4 y4");
        var input=PrintRestorationImages.Load(args[1]);
        var quad=Enumerable.Range(0,4).Select(i=>new Point(int.Parse(args[i*2+4]),int.Parse(args[i*2+5]))).ToArray();
        var output=PrintPhoto.Rectify(input,quad,CancellationToken.None);
        PrintRestorationImages.Save(output,args[2]+"-photo.png");
        foreach(bool flat in new[]{false,true})
        {
            var ink=PrintPhoto.Ink(output,int.Parse(args[3]),flat,CancellationToken.None);
            PrintRestorationImages.Save(ink,args[2]+(flat?"-flat.png":"-ink.png"));
            var stats=PrintRestorationImages.Audit(ink,5,CancellationToken.None);
            Console.WriteLine($"{ink.PixelWidth}x{ink.PixelHeight}, visible: {stats.Visible}, partial: {stats.SemiTransparent}");
        }
        return 0;
    }

    private static void PhotoChecks(string folder)
    {
        const int n=32;
        var pixels=new byte[n*n*4];
        for(int p=0;p<pixels.Length;p+=4){pixels[p]=44;pixels[p+1]=20;pixels[p+2]=10;pixels[p+3]=255;}
        pixels[2]=205;pixels[4]=pixels[5]=pixels[6]=210;pixels[7]=180;
        var input=BitmapSource.Create(n,n,300,300,PixelFormats.Bgra32,null,pixels,n*4);input.Freeze();
        var corners=new[]{new Point(0,0),new Point(n,0),new Point(n,n),new Point(0,n)};
        var result=PrintPhoto.Rectify(input,corners,CancellationToken.None);
        Check(Data(result).SequenceEqual(pixels) && Math.Abs(result.DpiX-300)<.01,"Identity crop changed original pixels or DPI");
        var cut=Data(PrintPhoto.Ink(result,100,true,CancellationToken.None));
        Check(cut[0]==0&&cut[1]==0&&cut[2]==255&&cut[3]==255&&cut[4]==255&&cut[7]==180&&cut[11]==0,"Dark ink separation or alpha failed");
        Check(Data(input).SequenceEqual(pixels),"Source changed during extraction");
        var ink=PrintPhoto.FromBlack(input,CancellationToken.None);
        var direct=PrintPhotoVector.Build(ink,Array.Empty<PrintLine>(),3,300,CancellationToken.None);
        Check(direct.Contains("ink-") && !direct.Contains("line-") && !direct.Contains("font"),"Automatic tracing required manual line entry");
        Check(PrintPhoto.FromBlack(ink,CancellationToken.None)==null,"Separated print must not be keyed twice");
        var merged=PrintPhotoVector.Build(ink,Array.Empty<PrintLine>(),3,300,CancellationToken.None,true);
        Check(merged.Contains("#FFFFFF") && direct.Contains("#D2D2D2") && !merged.Contains("#D2D2D2"),"Optional white ink treatment changed the wrong palette");
        var title=new PrintLine{Box=new Rect(5,8,24,10),Font="Arial",Text="Ё & 01",Color=Colors.White};
        var svg=PrintPhotoVector.Build(PrintPhoto.Ink(input,100,true,CancellationToken.None),new[]{title},3,240,CancellationToken.None);
        Check(svg.Contains("aria-label=\"Ё &amp; 01\"") && !svg.Contains("<title") && svg.Contains("240mm") && !svg.Contains("<image"),"Invalid SVG output or text");
        var rendered=Data(PrintPhotoVector.Preview(svg,n,n,n));
        Check(rendered[3]>0 && rendered[(n*n-1)*4+3]==0,"SVG mask moved");
        Check(Enumerable.Range(n*8,10*n).Any(j=>rendered[4*j+3]>0),"Text did not land inside its box");
        title.Arc=true;
        Check(title.Shape().Bounds.Width>10 && !title.Replaces(17,9),"Arc glyphs or centre protection failed");
        string layout=Path.Combine(folder,"lines.txt");
        title.Text="А|Б";title.Inset=1.5;
        PrintPhotoLayout.Save(layout,n,n,new[]{title});
        var saved=PrintPhotoLayout.Load(layout,n,n).Single();
        Check(saved.Arc && saved.Box==title.Box && saved.Inset==1.5 && saved.Text==title.Text && saved.Color==title.Color,"Layout roundtrip failed");
        bool mismatch=false;
        try{PrintPhotoLayout.Load(layout,n+1,n);}catch(ArgumentException){mismatch=true;}
        Check(mismatch,"Mismatched layout frame accepted");
        var png=PrintPhotoVector.PrintPng(svg,n,n,25.4);
        string proof=Path.Combine(folder,"proof.png");
        PrintRestorationImages.Save(png,proof);
        var reloaded=PrintRestorationImages.Load(proof);
        Check(reloaded.PixelWidth==300 && reloaded.PixelHeight==300 && Math.Abs(reloaded.DpiX-300)<.1,"Incorrect print size or PNG metadata");
        var output=Data(reloaded);
        // The smoothed corner is transparent at high DPI. Sample the centre of the first red pixel.
        int centre=(4*300+4)*4;
        Check(output[centre+3]==255 && output[centre+2]==255 && output[centre]==0,"PNG lost the red pigment");
        Check(output[output.Length-1]==0,"PNG lost transparency");
        Check(Enumerable.Range(300*80,300*60).Any(j=>output[j*4+3]>0),"Print PNG misplaced text");
        bool oversized=false;
        try{PrintPhotoVector.PrintPng(svg,n,n,3000);}catch(ArgumentException){oversized=true;}
        Check(oversized,"Excessive PNG dimensions admitted");
        var editor=new PrintPhotoVectorWindow(input,null);
        Field<TextBox>(editor,"_text").Text="АБВ";
        bool invalidLine=false;
        try{Call(editor,"ReplaceLine");}catch(System.Reflection.TargetInvocationException ex){invalidLine=ex.InnerException is ArgumentException;}
        Check(invalidLine,"Text replacement without a box should fail");
        editor.Close();
        var rotated=PrintPhoto.Rectify(input,new[]{corners[1],corners[2],corners[3],corners[0]},CancellationToken.None);
        Check(Data(rotated)[(n-1)*n*4+2]==205,"Rotation mapping incorrect");
        bool rejected=false;
        try{PrintPhoto.Rectify(input,new[]{corners[0],corners[2],corners[1],corners[3]},CancellationToken.None);}catch(ArgumentException){rejected=true;}
        Check(rejected,"Crossed corners accepted");
        bool canceled=false;
        try{PrintPhoto.Rectify(input,corners,new CancellationToken(true));}catch(OperationCanceledException){canceled=true;}
        Check(canceled,"Canceled rectification ran");
        var window=new PrintPhotoWindow(input);
        var points=Field<System.Collections.Generic.List<Point>>(window,"_points");
        points.AddRange(new[]{new Point(10,110),new Point(990,10),new Point(800,800),new Point(160,830)});
        Call(window,"Draw");Call(window,"PreviewResult");
        Check(Field<Button>(window,"_accept").IsEnabled && window.Corners.Length==4,"Photo wizard preview did not accept a trapezoid");
        window.Close();
        string path=Path.Combine(folder,"test-photo.png");PrintRestorationImages.Save(input,path);
        var old=new PrintRestorationRequest{SourcePath=path,ModelId="google/nano-banana-2",Resolution="4K"};
        var fresh=new PrintRestorationRequest{SourcePath=path,ModelId="google/nano-banana-2.1",Resolution="4K"};
        Check(!old.SameInput(fresh)&&fresh.Price==.1134m,"New model reused a different paid run or wrong price");
        var box=new TextBox{Text="исходный текст"};
        var picker=(StackPanel)RestorationPrompts.Picker(box);
        var choices=(ComboBox)picker.Children[0];
        var add=(Button)((System.Windows.Controls.Primitives.UniformGrid)picker.Children[1]).Children[0];
        choices.SelectedIndex=2;add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(box.Text.Contains("исходный текст")&&box.Text.Contains("кириллицу"),"Template discarded typed notes");
    }
}
