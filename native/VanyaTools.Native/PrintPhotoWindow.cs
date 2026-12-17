using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace VanyaTools.Native
{
    internal sealed class PrintPhotoWindow : Window
    {
        private readonly Canvas _canvas=new Canvas { Background=Brushes.Transparent, Cursor=Cursors.Cross };
        private readonly Image _preview=new Image { Stretch=Stretch.Uniform };
        private readonly ComboBox _mode=new ComboBox { ItemsSource=new[]{"Только выровнять","Краска на тёмном · фото","Краска на тёмном · плашки"},SelectedIndex=0,MinWidth=215 };
        private readonly Slider _cutoff=new Slider { Minimum=1,Maximum=254,Value=105,Width=150,TickFrequency=1,IsSnapToTickEnabled=true };
        private readonly TextBlock _hint=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8) };
        private readonly TextBlock _value=new TextBlock { MinWidth=95,VerticalAlignment=VerticalAlignment.Center };
        private readonly Button _accept=new Button { Content="Принять в мастер",MinWidth=150,MinHeight=32,IsEnabled=false };
        private readonly List<Point> _points=new List<Point>();
        private readonly BitmapSource _source,_small;
        private readonly DispatcherTimer _timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(95) };
        private int _drag=-1;
        internal Point[] Corners => _points.Select(p=>new Point(p.X*_source.PixelWidth/_canvas.Width,p.Y*_source.PixelHeight/_canvas.Height)).ToArray();
        internal int InkMode => _mode.SelectedIndex;
        internal int Cutoff => (int)_cutoff.Value;

        internal PrintPhotoWindow(BitmapSource source)
        {
            _source=source;
            double scale=Math.Min(1,1400.0/Math.Max(source.PixelWidth,source.PixelHeight));
            _small=scale==1?source:new TransformedBitmap(source,new ScaleTransform(scale,scale));
            _small.Freeze();
            Title="Принт с фотографии · локально";
            Width=Math.Min(1300,SystemParameters.WorkArea.Width-36);
            Height=Math.Min(840,SystemParameters.WorkArea.Height-36);
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            DockerTheme.Apply(this);
            var root=new DockPanel { Margin=new Thickness(12) };Content=root;
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(new TextBlock{Text="Отметьте четыре угла вокруг одного принта по часовой стрелке, начиная с левого верхнего. Ведите стороны вдоль строк. Точки можно перетаскивать.",TextWrapping=TextWrapping.Wrap});
            var controls=new WrapPanel { Margin=new Thickness(0,8,0,0) };
            top.Children.Add(controls);
            Button ActionButton(string title,Action call)
            {
                var button=new Button { Content=title,MinHeight=28,Margin=new Thickness(0,0,6,0) };
                button.Click+=(_,__)=>call();controls.Children.Add(button);return button;
            }
            ActionButton("Весь кадр",()=>{
                _points.Clear();_points.AddRange(new[]{new Point(),new Point(_canvas.Width,0),new Point(_canvas.Width,_canvas.Height),new Point(0,_canvas.Height)});
                Draw();
            });
            ActionButton("Назад",()=>{if(_points.Count>0)_points.RemoveAt(_points.Count-1);Draw();});
            ActionButton("Сброс",()=>{_points.Clear();Draw();});
            controls.Children.Add(_mode);controls.Children.Add(_value);controls.Children.Add(_cutoff);
            var backdrop=new Border{Background=Brushes.DarkSlateGray,Child=_preview,Margin=new Thickness(8,0,0,0)};
            ActionButton("Подложка",()=>backdrop.Background=backdrop.Background==Brushes.DarkSlateGray?Brushes.White:Brushes.DarkSlateGray);
            var bottom=new DockPanel{Margin=new Thickness(0,8,0,0)};
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var cancel=new Button{Content="Отмена",MinWidth=84,IsCancel=true,Margin=new Thickness(8,0,0,0)};
            DockPanel.SetDock(cancel,Dock.Right);bottom.Children.Add(cancel);
            DockPanel.SetDock(_accept,Dock.Right);bottom.Children.Add(DockerTheme.Primary(_accept));bottom.Children.Add(_hint);
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());root.Children.Add(grid);
            double f=1000.0/Math.Max(source.PixelWidth,source.PixelHeight);
            _canvas.Width=source.PixelWidth*f;_canvas.Height=source.PixelHeight*f;
            _canvas.Children.Add(new Image { Source=_small,Width=_canvas.Width,Height=_canvas.Height,Stretch=Stretch.Fill });
            grid.Children.Add(new Viewbox { Child=_canvas,Margin=new Thickness(10) });
            Grid.SetColumn(backdrop,1);grid.Children.Add(backdrop);
            _canvas.MouseLeftButtonDown+=(_,e)=>{
                Point p=e.GetPosition(_canvas);
                _drag=_points.FindIndex(q=>(q-p).Length<22);
                if(_drag<0 && _points.Count<4){_drag=_points.Count;_points.Add(p);}
                if(_drag>=0){_canvas.CaptureMouse();Draw();}
            };
            _canvas.MouseMove+=(_,e)=>{
                if(_drag<0 || e.LeftButton!=MouseButtonState.Pressed)return;
                Point p=e.GetPosition(_canvas);
                _points[_drag]=new Point(Math.Max(0,Math.Min(_canvas.Width,p.X)),Math.Max(0,Math.Min(_canvas.Height,p.Y)));
                Draw();
            };
            _canvas.MouseLeftButtonUp+=(_,__)=>_canvas.ReleaseMouseCapture();
            _canvas.LostMouseCapture+=(_,__)=>_drag=-1;
            _timer.Tick+=(_,__)=>PreviewResult();
            _mode.SelectionChanged+=(_,__)=>Draw();_cutoff.ValueChanged+=(_,__)=>Draw();
            _accept.Click+=(_,__)=>DialogResult=true;
            Closed+=(_,__)=>_timer.Stop();
            Draw();
        }

        private void Draw()
        {
            _timer.Stop();_accept.IsEnabled=false;_cutoff.IsEnabled=InkMode!=0;_value.Text="   Порог "+Cutoff;
            _canvas.Children.RemoveRange(1,_canvas.Children.Count-1);
            var line=new Polyline{Stroke=Brushes.Gold,StrokeThickness=3,IsHitTestVisible=false};
            _canvas.Children.Add(line);
            for(int i=0;i<_points.Count;i++)
            {
                Point p=_points[i];line.Points.Add(p);
                var dot=new TextBlock{Background=Brushes.Gold,Foreground=Brushes.Black,Width=32,Height=32,
                    TextAlignment=TextAlignment.Center,Text=(i+1).ToString(),FontSize=23,IsHitTestVisible=false};
                Canvas.SetLeft(dot,p.X-16);Canvas.SetTop(dot,p.Y-16);_canvas.Children.Add(dot);
            }
            if(_points.Count==4)
            {
                line.Points.Add(_points[0]);_hint.Text="Готовлю предпросмотр…";_timer.Start();
            }
            else
            {
                _preview.Source=null;
                _hint.Text="Следующий угол — "+new[]{"левый верхний","правый верхний","правый нижний","левый нижний"}[_points.Count];
            }
        }

        private void PreviewResult()
        {
            _timer.Stop();
            try
            {
                var points=_points.Select(p=>new Point(p.X*_small.PixelWidth/_canvas.Width,p.Y*_small.PixelHeight/_canvas.Height)).ToArray();
                var result=PrintPhoto.Rectify(_small,points,CancellationToken.None,850);
                _preview.Source=InkMode==0?result:PrintPhoto.Ink(result,Cutoff,InkMode==2,CancellationToken.None);
                _accept.IsEnabled=true;
                _hint.Text=InkMode==0?"Проверьте пропорции и поля. Дальше можно выделить краску или уточнить рисунок через ИИ.":
                    "Порог выше — больше потёртостей. Тёмная краска также исчезает. Проверьте отверстия букв и тонкие линии.";
            }
            catch(Exception ex){_preview.Source=null;_hint.Text=ex.Message;}
        }
    }
}
