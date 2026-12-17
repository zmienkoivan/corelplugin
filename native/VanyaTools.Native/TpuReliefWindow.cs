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
        private readonly CheckBox _exaggerate,_colorView,_clearView,_accentClear;
        private readonly Image _white=new Image{Height=150,Stretch=Stretch.Uniform},_clear=new Image{Height=150,Stretch=Stretch.Uniform};
        private readonly TextBlock _status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,6,3,2)};
        private readonly Button _export, _pdf;
        private readonly DispatcherTimer _timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        private CancellationTokenSource _work;
        private TpuReliefRender _ready;
        private bool _closed;
        internal TpuReliefWindow(TpuReliefSource source)
        {
            if(!source.Registered)throw new InvalidOperationException("Карты ИИ не совмещены. Исходный коллаж сохранён.");
            _source=source;
            bool local=source.FromArtwork;
            var saved=local?TpuReliefArtwork.Defaults(source):TpuReliefSettings.Load(source.Job);
            Title="UV/TPU · рельеф WHITE → цвет → CLEAR · Vanya Tools";Width=Math.Min(1150,SystemParameters.WorkArea.Width-30);Height=Math.Min(850,SystemParameters.WorkArea.Height-30);MinWidth=760;MinHeight=540;WindowStartupLocation=WindowStartupLocation.CenterOwner;DockerTheme.Apply(this);
            var root=new DockPanel{Margin=new Thickness(10)};Content=root;
            var bar=new WrapPanel{Margin=new Thickness(0,0,0,6)};DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
            bar.Children.Add(Button("Объём",()=>Scene.View(40)));bar.Children.Add(Button("Сверху",()=>Scene.View(87)));bar.Children.Add(Button("Низкий ракурс",()=>Scene.View(8)));bar.Children.Add(Button("Вписать",()=>Scene.Fit()));
            _exaggerate=Toggle("В просмотре ×4",false,()=>Scene.Exaggerate(_exaggerate.IsChecked==true));bar.Children.Add(_exaggerate);
            _colorView=Toggle("Цвет",true,()=>{Scene.ShowColor=_colorView.IsChecked==true;Scene.Material();});bar.Children.Add(_colorView);
            _clearView=Toggle("Показать лак",true,()=>{Scene.ShowClear=_clearView.IsChecked==true;Scene.Material();});bar.Children.Add(_clearView);
            if(local)
            {
                var light=Scene.Background;
                var dark=new SolidColorBrush(Color.FromRgb(37,44,55));
                CheckBox background=null;
                background=Toggle("Тёмный фон",true,()=>Scene.Background=background.IsChecked==true?dark:light);
                Scene.Background=dark;bar.Children.Add(background);
            }
            _pdf=DockerTheme.Primary(Button("Сохранить PDF · 3 слоя…",ExportPdf));_pdf.IsEnabled=false;bar.Children.Add(_pdf);
            DockPanel.SetDock(_status,Dock.Bottom);root.Children.Add(_status);
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(270)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(body);
            var controls=new StackPanel{Margin=new Thickness(0,0,10,0)};body.Children.Add(new ScrollViewer{Content=controls,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            controls.Children.Add(Note(local?"Рельеф из рисунка":"Фактура по карте ИИ"));
            _texture=new ComboBox
            {
                ItemsSource=local?new[]{"Скруглить края по контуру","Светлое выше","Тёмное выше","Шеврон · кант и детали"}:
                    new[]{"Исходная карта ИИ","Прямые рёбра · прежний режим","Ряды рёбер · прежний режим","Гладкий объём","Машинная вышивка · стежки ИИ"},
                SelectedIndex=local?saved.ArtworkMode:saved.Texture
            };
            controls.Children.Add(_texture);
            var patchControls=new StackPanel();controls.Children.Add(patchControls);
            if(local)
            {
                var field=source.FieldColor;
                patchControls.Children.Add(Note($"Цвет поля   #{field.R:X2}{field.G:X2}{field.B:X2}"));
                Add("RimMm","Мин. ширина канта, мм",0,3,.05,saved.RimMm,1,patchControls);
                Add("FieldTolerance","Допуск цвета поля",1,255,1,saved.FieldTolerance,1,patchControls);
                _accentClear=Toggle("Лак только на канте и деталях",saved.AccentClear,Queue);
                patchControls.Children.Add(_accentClear);
            }
            if(!local && source.Job.Request.TpuStyleVersion==0)controls.Children.Add(Note("Этот ответ получен прежним запросом. Можно обработать сохранённую карту. Новый рисунок стежков появится только после новой генерации ИИ."));
            Add("WhitePercent","Максимум WHITE, %",0,100,1,saved.WhitePercent);
            Add("WhiteBasePercent","Подложка WHITE, %",0,100,1,saved.WhiteBasePercent);
            _sliders["WhitePercent"].ValueChanged+=(_,__)=>_sliders["WhiteBasePercent"].Maximum=_sliders["WhitePercent"].Value;
            _sliders["WhiteBasePercent"].Maximum=saved.WhitePercent;
            Add("ClearPercent","Плотность CLEAR, %",0,100,1,saved.ClearPercent);
            var edgeControls=new StackPanel();controls.Children.Add(edgeControls);
            var stitchControls=new StackPanel();controls.Children.Add(stitchControls);
            Add("ThreadDepth","Доля высоты нитей, %",0,.8,.01,saved.ThreadDepth,100,stitchControls);
            Add("EdgeBevelMm","Скругление края, мм",0,1,.01,saved.EdgeBevelMm,1,edgeControls);
            if(!local)Add("Detail","Выраженность фактуры",0,1,.01,saved.Detail);
            Add("SmoothMm","Сглаживание, мм",0,.5,.01,saved.SmoothMm);
            Add("HeightMm","3D при 100% WHITE, мм",.01,3,.01,saved.HeightMm);
            var advanced=new StackPanel();Add("Gamma","Кривая высоты",.25,4,.05,saved.Gamma,1,advanced);
            var aiAdvanced=new StackPanel();advanced.Children.Add(aiAdvanced);
            Add("TrendMm","Отделение крупного тона, мм",.15,3,.05,saved.TrendMm,1,aiAdvanced);
            Add("FormRetention","Сохранить крупный объём, %",0,1,.01,saved.FormRetention,100,aiAdvanced);
            aiAdvanced.Children.Add(Note("0% крупного объёма подавляет широкие перепады тона. При увеличении возвращается форма из исходной карты; вместе с ней может вернуться и ошибочное освещение ИИ."));
            controls.Children.Add(new Expander{Header="Тон и форма · дополнительно",Content=advanced});
            var legacy=new StackPanel();controls.Children.Add(legacy);
            Add("ThreadMm","Толщина ребра, мм",.1,2,.01,saved.ThreadMm,1,legacy);
            Add("PitchMm","Шаг ребра, мм",.1,3,.01,saved.PitchMm,1,legacy);
            Add("Angle","Направление, °",0,180,1,saved.Angle,1,legacy);
            if(local)controls.Children.Add(Note("Подложка задаёт высоту поля, максимум — вершины деталей. Увеличьте допуск, чтобы мелкие отличия цвета поля не давали рельеф."));
            controls.Children.Add(Note("Проценты WHITE меняют сам канал печати. Высота в мм и ×4 действуют только в 3D. Для точной высоты нужна пробная шкала на вашем принтере."));
            controls.Children.Add(Note("Без зеркала. В RIP задайте порядок WHITE → цвет → CLEAR. Переключатели просмотра на PDF не влияют."));
            _export=Button("Сохранить пакет рельефа…",Export);_export.IsEnabled=false;controls.Children.Add(_export);
            var view=new DockPanel{Margin=new Thickness(6,0,0,0)};Grid.SetColumn(view,1);body.Children.Add(view);
            var caption=Note(EmbroideryRequest.F(source.WidthMm)+" × "+EmbroideryRequest.F(source.HeightMm)+" мм · мышь — вращение, колесо — масштаб");DockPanel.SetDock(caption,Dock.Top);view.Children.Add(caption);
            var maps=new UniformGrid{Columns=2};var a=new StackPanel();a.Children.Add(Note("WHITE · карта высоты"));a.Children.Add(_white);maps.Children.Add(a);var b=new StackPanel();b.Children.Add(Note("CLEAR · маска лака"));b.Children.Add(_clear);maps.Children.Add(b);DockPanel.SetDock(maps,Dock.Bottom);view.Children.Add(maps);view.Children.Add(Scene);
            void TextureControls()
            {
                bool fibers=!local&&(_texture.SelectedIndex==1||_texture.SelectedIndex==2),ai=!local&&_texture.SelectedIndex==4;
                legacy.Visibility=fibers?Visibility.Visible:Visibility.Collapsed;
                stitchControls.Visibility=aiAdvanced.Visibility=ai?Visibility.Visible:Visibility.Collapsed;
                bool patch=local&&_texture.SelectedIndex==3;
                patchControls.Visibility=patch?Visibility.Visible:Visibility.Collapsed;
                edgeControls.Visibility=ai||patch||(local&&_texture.SelectedIndex==0)?Visibility.Visible:Visibility.Collapsed;
            }
            _texture.SelectionChanged+=(_,__)=>{TextureControls();Queue();};TextureControls();_timer.Tick+=async(_,__)=>{_timer.Stop();await Rebuild();};
            Loaded+=(_,__)=>Queue();Closed+=(_,__)=>{_closed=true;_timer.Stop();_work?.Cancel();_ready=null;_white.Source=_clear.Source=null;};
            void Add(string key,string label,double min,double max,double step,double value,double displayScale=1,Panel target=null)
            {
                var title=Note("");var slider=new Slider{Minimum=min,Maximum=max,TickFrequency=step,IsSnapToTickEnabled=true,Value=value,Margin=new Thickness(0,1,0,7)};
                (target??controls).Children.Add(title);(target??controls).Children.Add(slider);_sliders.Add(key,slider);
                void Text()=>title.Text=label+": "+EmbroideryRequest.F(slider.Value*displayScale);Text();slider.ValueChanged+=(_,__)=>{Text();Queue();};
            }
        }
        private static TextBlock Note(string text)=>new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,4,2,4)};
        private static Button Button(string label,Action action){var button=new Button{Content=label,Margin=new Thickness(2),Padding=new Thickness(7,4,7,4)};button.Click+=(_,__)=>action();return button;}
        private static CheckBox Toggle(string label,bool value,Action action){var box=new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(6),VerticalAlignment=VerticalAlignment.Center};box.Checked+=(_,__)=>action();box.Unchecked+=(_,__)=>action();return box;}
        private TpuReliefSettings Read()
        {
            var value=_source.FromArtwork?new TpuReliefSettings{Texture=0,ArtworkMode=_texture.SelectedIndex}:new TpuReliefSettings{Texture=_texture.SelectedIndex};
            if(_source.FromArtwork)value.AccentClear=_accentClear.IsChecked==true;
            foreach(var item in _sliders)typeof(TpuReliefSettings).GetProperty(item.Key).SetValue(value,item.Value.Value);
            value.Validate();return value;
        }
        private void Queue()
        {if(_closed||_export==null)return;_ready=null;_pdf.IsEnabled=_export.IsEnabled=false;_status.Text="Обновляю рельеф локально… Пока показан предыдущий вид.";_work?.Cancel();_timer.Stop();_timer.Start();}
        internal async Task Rebuild()
        {
            _work?.Cancel();var work=new CancellationTokenSource();_work=work;
            try
            {
                var settings=Read();var pair=await Task.Run(()=>{var render=TpuReliefEngine.Render(_source,settings,work.Token);work.Token.ThrowIfCancellationRequested();return Tuple.Create(render,TpuReliefMesh.Build(render,work.Token));},work.Token);
                if(_closed||work.IsCancellationRequested||!ReferenceEquals(_work,work))return;
                if(!_source.FromArtwork)settings.Save(_source.Job);
                _ready=pair.Item1;_white.Source=_ready.White8;_clear.Source=_ready.Clear;Scene.Set(_ready,pair.Item2,_exaggerate.IsChecked==true);_pdf.IsEnabled=_export.IsEnabled=true;
                _status.Text="WHITE до "+EmbroideryRequest.F(settings.WhitePercent)+"% · CLEAR до "+EmbroideryRequest.F(settings.ClearPercent)+"%. "+_ready.TextureNote;
            }
            catch(OperationCanceledException){}
            catch(Exception error){if(!_closed&&ReferenceEquals(_work,work)){_status.Text=error.GetBaseException().Message;Log.Error("TPU relief preview failed.",error);}}
            finally{if(ReferenceEquals(_work,work))_work=null;work.Dispose();}
        }
        private void ExportPdf()
        {
            var render=_ready;
            if(render==null)return;
            var dialog=new Microsoft.Win32.SaveFileDialog{Filter="PDF с плашками WHITE и CLEAR|*.pdf",FileName="UV-TPU-WHITE-COLOR-CLEAR.pdf",OverwritePrompt=true};
            if(dialog.ShowDialog(this)!=true)return;
            try
            {
                TpuReliefPdf.Save(render,dialog.FileName);
                _status.Text="PDF сохранён. Проверьте разделение WHITE и CLEAR в RIP перед печатью. "+dialog.FileName;
            }
            catch(Exception error){_status.Text=error.GetBaseException().Message;}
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
