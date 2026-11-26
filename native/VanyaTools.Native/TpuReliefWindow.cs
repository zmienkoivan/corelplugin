using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace VanyaTools.Native
{
    internal sealed class TpuReliefWindow : Window
    {
        internal readonly TpuReliefScene Scene=new TpuReliefScene();
        private readonly TpuReliefSource _source;
        private readonly Dictionary<string,Slider> _sliders=new Dictionary<string,Slider>();
        private readonly ComboBox _texture;
        private readonly CheckBox _exaggerate;
        private readonly Image _white=new Image{Height=150,Stretch=Stretch.Uniform},_clear=new Image{Height=150,Stretch=Stretch.Uniform};
        private readonly TextBlock _status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,6,3,2)};
        private readonly Button _export;
        private readonly DispatcherTimer _timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        private CancellationTokenSource _work;
        private TpuReliefRender _ready;
        private bool _closed;
        internal TpuReliefWindow(TpuReliefSource source)
        {
            if(!source.Registered)throw new InvalidOperationException("Карты ИИ не совмещены. Исходный коллаж сохранён.");
            _source=source;var saved=TpuReliefSettings.Load(source.Job);
            Title="UV/TPU · рельеф WHITE → цвет → CLEAR · Vanya Tools";Width=Math.Min(1150,SystemParameters.WorkArea.Width-30);Height=Math.Min(850,SystemParameters.WorkArea.Height-30);MinWidth=760;MinHeight=540;WindowStartupLocation=WindowStartupLocation.CenterOwner;DockerTheme.Apply(this);
            var root=new DockPanel{Margin=new Thickness(10)};Content=root;
            var bar=new WrapPanel{Margin=new Thickness(0,0,0,6)};DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
            bar.Children.Add(Button("Объём",()=>Scene.View(40)));bar.Children.Add(Button("Сверху",()=>Scene.View(87)));bar.Children.Add(Button("Низкий ракурс",()=>Scene.View(8)));bar.Children.Add(Button("Вписать",()=>Scene.Fit()));
            _exaggerate=Toggle("В просмотре ×4",false,()=>Scene.Exaggerate(_exaggerate.IsChecked==true));bar.Children.Add(_exaggerate);
            bar.Children.Add(Toggle("Цвет",true,()=>{Scene.ShowColor=!Scene.ShowColor;Scene.Material();}));bar.Children.Add(Toggle("Показать лак",true,()=>{Scene.ShowClear=!Scene.ShowClear;Scene.Material();}));
            DockPanel.SetDock(_status,Dock.Bottom);root.Children.Add(_status);
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(270)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(body);
            var controls=new StackPanel{Margin=new Thickness(0,0,10,0)};body.Children.Add(new ScrollViewer{Content=controls,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            controls.Children.Add(Note("ИИ-карты сохранены. Эти настройки работают локально, без новых запросов."));
            controls.Children.Add(Note("Фактура:"));_texture=new ComboBox{ItemsSource=new[]{"Фактура из ИИ-карты","Сатин · управляемые нити","Татами · управляемые нити","Гладкий объём"},SelectedIndex=saved.Texture};controls.Children.Add(_texture);
            Add("HeightMm","Максимум WHITE, мм",.01,3,.01,saved.HeightMm);
            Add("Detail","Выраженность фактуры",0,1,.01,saved.Detail);
            Add("Gamma","Кривая высоты",.25,4,.05,saved.Gamma);
            Add("SmoothMm","Сглаживание, мм",0,.5,.01,saved.SmoothMm);
            Add("ThreadMm","Толщина нити, мм",.1,2,.01,saved.ThreadMm);
            Add("PitchMm","Шаг нити, мм",.1,3,.01,saved.PitchMm);
            Add("Angle","Направление, °",0,180,1,saved.Angle);
            Add("ClearPercent","Плотность CLEAR, %",0,100,1,saved.ClearPercent);
            controls.Children.Add(Note("Толщина, шаг и направление применяются в режимах управляемых нитей. Карта из ИИ сохраняет собственные стежки."));
            controls.Children.Add(Note("WHITE — высота. CLEAR — независимая маска акцентов. Без зеркала. Значения мм пока относятся к модели; нужны тестовая шкала и профиль принтера/RIP."));
            _export=DockerTheme.Primary(Button("Сохранить пакет рельефа…",Export));controls.Children.Add(_export);
            var view=new DockPanel{Margin=new Thickness(6,0,0,0)};Grid.SetColumn(view,1);body.Children.Add(view);
            var caption=Note(EmbroideryRequest.F(source.WidthMm)+" × "+EmbroideryRequest.F(source.HeightMm)+" мм · мышь — вращение, колесо — масштаб");DockPanel.SetDock(caption,Dock.Top);view.Children.Add(caption);
            var maps=new UniformGrid{Columns=2};var a=new StackPanel();a.Children.Add(Note("WHITE · карта высоты"));a.Children.Add(_white);maps.Children.Add(a);var b=new StackPanel();b.Children.Add(Note("CLEAR · маска акцентов"));b.Children.Add(_clear);maps.Children.Add(b);DockPanel.SetDock(maps,Dock.Bottom);view.Children.Add(maps);view.Children.Add(Scene);
            void TextureControls(){bool fibers=_texture.SelectedIndex==1||_texture.SelectedIndex==2;foreach(string field in new[]{"ThreadMm","PitchMm","Angle"})_sliders[field].IsEnabled=fibers;}
            _texture.SelectionChanged+=(_,__)=>{TextureControls();Queue();};TextureControls();_timer.Tick+=async(_,__)=>{_timer.Stop();await Rebuild();};
            Loaded+=(_,__)=>Queue();Closed+=(_,__)=>{_closed=true;_timer.Stop();_work?.Cancel();_ready=null;_white.Source=_clear.Source=null;};
            void Add(string key,string label,double min,double max,double step,double value)
            {
                var title=Note("");var slider=new Slider{Minimum=min,Maximum=max,TickFrequency=step,IsSnapToTickEnabled=true,Value=value,Margin=new Thickness(0,1,0,7)};
                controls.Children.Add(title);controls.Children.Add(slider);_sliders.Add(key,slider);
                void Text()=>title.Text=label+": "+EmbroideryRequest.F(slider.Value);Text();slider.ValueChanged+=(_,__)=>{Text();Queue();};
            }
        }
        private static TextBlock Note(string text)=>new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,4,2,4)};
        private static Button Button(string label,Action action){var button=new Button{Content=label,Margin=new Thickness(2),Padding=new Thickness(7,4,7,4)};button.Click+=(_,__)=>action();return button;}
        private static CheckBox Toggle(string label,bool value,Action action){var box=new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(6),VerticalAlignment=VerticalAlignment.Center};box.Checked+=(_,__)=>action();box.Unchecked+=(_,__)=>action();return box;}
        private TpuReliefSettings Read(){var value=new TpuReliefSettings{Texture=_texture.SelectedIndex};foreach(var item in _sliders)typeof(TpuReliefSettings).GetProperty(item.Key).SetValue(value,item.Value.Value);value.Validate();return value;}
        private void Queue()
        {if(_closed||_export==null)return;_ready=null;_export.IsEnabled=false;_status.Text="Обновляю рельеф локально… Пока показан предыдущий вид.";_work?.Cancel();_timer.Stop();_timer.Start();}
        internal async Task Rebuild()
        {
            _work?.Cancel();var work=new CancellationTokenSource();_work=work;
            try
            {
                var settings=Read();var pair=await Task.Run(()=>{var render=TpuReliefEngine.Render(_source,settings,work.Token);work.Token.ThrowIfCancellationRequested();return Tuple.Create(render,TpuReliefMesh.Build(render));},work.Token);
                if(_closed||work.IsCancellationRequested||!ReferenceEquals(_work,work))return;
                settings.Save(_source.Job);_ready=pair.Item1;_white.Source=_ready.White8;_clear.Source=_ready.Clear;Scene.Set(_ready,pair.Item2,_exaggerate.IsChecked==true);_export.IsEnabled=true;
                _status.Text="Рельеф обновлён. WHITE: до "+EmbroideryRequest.F(settings.HeightMm)+" мм в модели · CLEAR "+EmbroideryRequest.F(settings.ClearPercent)+"%. Настройки сохранены; новых ИИ-запросов нет.";
            }
            catch(OperationCanceledException){}
            catch(Exception error){if(!_closed&&ReferenceEquals(_work,work)){_status.Text=error.GetBaseException().Message;Log.Error("TPU relief preview failed.",error);}}
            finally{if(ReferenceEquals(_work,work))_work=null;work.Dispose();}
        }
        private void Export()
        {
            if(_ready==null)return;
            using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="Папка для нового пакета UV/TPU",ShowNewFolderButton=true})
            {
                if(dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                string target=Path.Combine(dialog.SelectedPath,"UV-TPU-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,4));
                try{TpuReliefEngine.Export(_ready,target);_status.Text="Пакет сохранён: "+target+". Перед RIP нужна калибровка высоты.";}catch(Exception error){_status.Text=error.Message;}
            }
        }
    }
}
