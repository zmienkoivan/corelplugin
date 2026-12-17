using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace VanyaTools.Native
{
    internal sealed class PrintPhotoVectorWindow : Window
    {
        private readonly BitmapSource _image;
        private readonly List<PrintLine> _lines=new List<PrintLine>();
        private readonly Canvas _canvas=new Canvas { Cursor=Cursors.Cross,Background=Brushes.DarkSlateGray };
        private readonly Image _proof=new Image { Stretch=Stretch.Uniform };
        private readonly TextBox _text=new TextBox { Width=275,MaxLength=500 };
        private readonly ComboBox _font=new ComboBox { IsEditable=true,ItemsSource=new[]{"Bahnschrift","Arial Narrow","Impact","Arial","Times New Roman"},SelectedIndex=0,MinWidth=125 };
        private readonly ComboBox _palette=new ComboBox { ItemsSource=new[]{1,2,3,4,5,6,7,8},SelectedIndex=2 };
        private readonly CheckBox _arc=new CheckBox { Content="Нижняя дуга 120°",VerticalAlignment=VerticalAlignment.Center };
        private readonly CheckBox _white=new CheckBox { Content="Белый текст",IsChecked=true,VerticalAlignment=VerticalAlignment.Center };
        private readonly CheckBox _whiteInk=new CheckBox { Content="Светло-серый в белый",VerticalAlignment=VerticalAlignment.Center,
            ToolTip="Для белой краски на чёрном фоне. Объединяет серые края с белым до подбора палитры. Отключите при наличии серой краски." };
        private readonly TextBox _mm=new TextBox { MinWidth=62 };
        private readonly TextBlock _note=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6) };
        private readonly Button _save=new Button { Content="Сохранить SVG / PNG…",IsEnabled=false };
        private readonly Button _import=new Button { Content="Вставить SVG в Corel",IsEnabled=false };
        private readonly Rectangle _box=new Rectangle { Stroke=Brushes.Gold,IsHitTestVisible=false };
        private readonly CancellationTokenSource _stop=new CancellationTokenSource();
        private readonly Func<string,string> _insert;
        private readonly WrapPanel _inputs=new WrapPanel();
        private Point? _start;
        private Rect _bounds=Rect.Empty;
        private string _svg;
        private double _widthMm;
        private readonly double _scale;
        private bool _busy;

        internal PrintPhotoVectorWindow(BitmapSource image,Func<string,string> insert)
        {
            _image=image;_insert=insert;
            Title="Готовый принт · автоматическая обводка рисунка и надписей";
            Width=Math.Min(1370,SystemParameters.WorkArea.Width-36);
            Height=Math.Min(880,SystemParameters.WorkArea.Height-36);
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            DockerTheme.Apply(this);
            var root=new DockPanel{Margin=new Thickness(12)};Content=root;
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(new TextBlock{Text="Слева — принятый растр без фильтров предпросмотра. Справа — кривые по цветам. Надписи обводятся вместе с рисунком, шрифты не нужны.",TextWrapping=TextWrapping.Wrap});
            top.Children.Add(_inputs);
            var manualPanel=new WrapPanel();
            var manual=new Expander{Header="Поправить отдельную строку вручную",Content=manualPanel};
            top.Children.Add(manual);
            manualPanel.Children.Add(new TextBlock{Text="Обведите строку слева, введите замену и нажмите «Заменить».",Margin=new Thickness(4)});
            WrapPanel controls=manualPanel;
            void Add(Control control){control.Margin=new Thickness(2);control.MinHeight=26;controls.Children.Add(control);}
            void ActionButton(string name,Action act)
            {var b=new Button{Content=name};b.Click+=(_,__)=>{try{act();}catch(Exception e){_note.Text=e.Message;}};Add(b);}
            Add(_text);Add(_font);Add(_arc);Add(_white);
            ActionButton("Заменить",ReplaceLine);
            ActionButton("Отменить строку",()=>{
                if(_lines.Count==0)return;
                var item=_lines[_lines.Count-1];_text.Text=item.Text;_bounds=item.Box;
                _font.Text=item.Font;_arc.IsChecked=item.Arc;_white.IsChecked=item.Color==Colors.White;
                _lines.RemoveAt(_lines.Count-1);Draw();InvalidateProof();
            });
            ActionButton("Открыть разметку…",LoadLayout);
            ActionButton("Сохранить разметку…",SaveLayout);
            controls=_inputs;
            Add(new Label{Content="Цветов рисунка"});Add(_palette);Add(_whiteInk);
            _whiteInk.Checked+=(_,__)=>InvalidateProof();_whiteInk.Unchecked+=(_,__)=>InvalidateProof();
            _mm.Text=(_image.PixelWidth*25.4/_image.DpiX).ToString("0.##",CultureInfo.CurrentCulture);
            Add(new Label{Content="Холст, мм по ширине"});Add(_mm);
            var build=new Button{Content="Обновить превью"};build.Click+=async(_,__)=>await BuildAsync();Add(DockerTheme.Primary(build));
            manual.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled"){Source=_inputs});
            _text.TextChanged+=(_,__)=>{if(!_busy && !String.IsNullOrWhiteSpace(_text.Text))InvalidateProof();};
            _palette.SelectionChanged+=(_,__)=>InvalidateProof();_mm.TextChanged+=(_,__)=>InvalidateProof();
            var bottom=new DockPanel{Margin=new Thickness(0,6,0,0)};
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var close=new Button{Content="Закрыть",IsCancel=true};
            foreach(var b in new[]{close,_import,_save}){b.Margin=new Thickness(4);b.MinHeight=30;DockPanel.SetDock(b,Dock.Right);bottom.Children.Add(b);}
            bottom.Children.Add(_note);
            _save.Click+=(_,__)=>Export(false);_import.Click+=(_,__)=>Export(true);
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());root.Children.Add(grid);
            _scale=1000.0/Math.Max(image.PixelWidth,image.PixelHeight);
            _canvas.Width=image.PixelWidth*_scale;_canvas.Height=image.PixelHeight*_scale;
            _canvas.Children.Add(new Image{Source=image,Width=_canvas.Width,Height=_canvas.Height,Stretch=Stretch.Fill});
            grid.Children.Add(new Viewbox{Child=_canvas});
            var proof=new Border{Child=_proof,Background=Brushes.DarkSlateGray,Margin=new Thickness(6,0,0,0)};Grid.SetColumn(proof,1);grid.Children.Add(proof);
            _canvas.Cursor=Cursors.Arrow;
            manual.Expanded+=(_,__)=>_canvas.Cursor=Cursors.Cross;
            manual.Collapsed+=(_,__)=>_canvas.Cursor=Cursors.Arrow;
            _canvas.MouseLeftButtonDown+=(_,e)=>{if(_busy || !manual.IsExpanded)return;_start=Pixel(e);_bounds=Rect.Empty;_canvas.CaptureMouse();Draw();};
            _canvas.MouseMove+=(_,e)=>{if(_start.HasValue){_bounds=new Rect(_start.Value,Pixel(e));Draw();}};
            _canvas.MouseLeftButtonUp+=(_,__)=>{if(!_start.HasValue)return;_start=null;_canvas.ReleaseMouseCapture();_text.Focus();};
            _canvas.LostMouseCapture+=(_,__)=>_start=null;
            Closed+=(_,__)=>_stop.Cancel();
            InvalidateProof();
            ContentRendered+=async(_,__)=>await BuildAsync();
        }

        private Point Pixel(MouseEventArgs e)
        {
            Point p=e.GetPosition(_canvas);
            return new Point(Math.Max(0,Math.Min(_image.PixelWidth,Math.Round(p.X/_scale))),Math.Max(0,Math.Min(_image.PixelHeight,Math.Round(p.Y/_scale))));
        }

        private void Draw()
        {
            _canvas.Children.RemoveRange(1,_canvas.Children.Count-1);
            foreach(var item in _lines)Mark(item.Box,new Rectangle{Stroke=Brushes.LightGreen,IsHitTestVisible=false});
            if(!_bounds.IsEmpty)Mark(_bounds,_box);
            void Mark(Rect r,Rectangle box)
            {
                Canvas.SetLeft(box,r.Left*_scale);Canvas.SetTop(box,r.Top*_scale);
                box.Width=r.Width*_scale;box.Height=r.Height*_scale;box.StrokeThickness=2;
                _canvas.Children.Add(box);
            }
        }

        private void ReplaceLine()
        {
            if(_bounds.Width<2 || _bounds.Height<2 || String.IsNullOrWhiteSpace(_text.Text) || String.IsNullOrWhiteSpace(_font.Text))
                throw new ArgumentException("Выделите строку и укажите текст и шрифт.");
            if(_lines.Count>=256)throw new ArgumentException("Для разметки доступно до 256 строк.");
            _lines.Add(new PrintLine{Box=_bounds,Text=_text.Text.Trim(),Font=_font.Text.Trim(),Arc=_arc.IsChecked==true,
                Color=_white.IsChecked==true?Colors.White:Colors.Black,Inset=_bounds.Height*.07});
            _bounds=Rect.Empty;_text.Clear();Draw();InvalidateProof();
        }

        private void SaveLayout()
        {
            if(_lines.Count==0 || !String.IsNullOrWhiteSpace(_text.Text))
                throw new ArgumentException("Сначала добавьте строки кнопкой «Заменить».");
            var dialog=new SaveFileDialog{Filter="Разметка строк|*.txt",FileName="Строки принта.txt"};
            if(dialog.ShowDialog(this)!=true)return;
            PrintPhotoLayout.Save(dialog.FileName,_image.PixelWidth,_image.PixelHeight,_lines);
            _note.Text="Сохранены строки, шрифты и координаты. Используйте тот же кадр без изменения размера.";
        }

        private void LoadLayout()
        {
            var dialog=new OpenFileDialog{Filter="Разметка строк|*.txt"};
            if(dialog.ShowDialog(this)!=true)return;
            var loaded=PrintPhotoLayout.Load(dialog.FileName,_image.PixelWidth,_image.PixelHeight);
            if((_lines.Count>0 || !String.IsNullOrWhiteSpace(_text.Text)) &&
                MessageBox.Show(this,"Заменить текущую разметку и введённый текст?","Строки принта",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            _lines.Clear();_lines.AddRange(loaded);
            _text.Clear();_bounds=Rect.Empty;Draw();InvalidateProof();
        }

        private void InvalidateProof()
        {
            _svg=null;_proof.Source=null;_save.IsEnabled=_import.IsEnabled=false;
            _note.Text=(_lines.Count==0?"Надписи с изображения.":"Строк заменено: "+_lines.Count+".")+" Нажмите «Обновить превью».";
        }

        private async Task BuildAsync()
        {
            if(_busy)return;
            InvalidateProof();
            if(!double.TryParse(_mm.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double width))
            {_note.Text="Укажите ширину в мм.";return;}
            if(!String.IsNullOrWhiteSpace(_text.Text)){_note.Text="Нажмите «Заменить» или очистите поле строки.";return;}
            _inputs.IsEnabled=false;_busy=true;_note.Text="Строю кривые…";
            int count=(int)_palette.SelectedItem;
            bool whiteInk=_whiteInk.IsChecked==true;
            try
            {
                var token=_stop.Token;
                string result=await Task.Run(()=>PrintPhotoVector.Build(_image,_lines,count,width,token,whiteInk),token);
                if(token.IsCancellationRequested)return;
                _proof.Source=PrintPhotoVector.Preview(result,_image.PixelWidth,_image.PixelHeight,1200);
                _svg=result;_widthMm=width;_save.IsEnabled=true;_import.IsEnabled=_insert!=null;
                _note.Text="Сверьте надписи, просветы и цвета. SVG без фона, буквы в кривых."+(_lines.Count==0?"":" Заменённые буквы могут добавить цвет.");
            }
            catch(Exception e){_note.Text=e.Message;}
            finally{_busy=false;_inputs.IsEnabled=true;}
        }

        private void Export(bool import)
        {
            if(_svg==null)return;
            var dialog=new SaveFileDialog{Filter=import?"SVG|*.svg":"SVG|*.svg|PNG с прозрачностью · 300 ppi|*.png",
                FileName="Восстановленный принт"};
            if(dialog.ShowDialog(this)!=true)return;
            try
            {
                if(!import && dialog.FilterIndex==2)
                {
                    if(!String.Equals(System.IO.Path.GetExtension(dialog.FileName),".png",StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Для PNG укажите расширение .png.");
                    var png=PrintPhotoVector.PrintPng(_svg,_image.PixelWidth,_image.PixelHeight,_widthMm);
                    PrintRestorationImages.Save(png,dialog.FileName);
                    _note.Text=$"Сохранён прозрачный PNG · {png.PixelWidth} × {png.PixelHeight} px · 300 ppi.";
                    return;
                }
                if(!String.Equals(System.IO.Path.GetExtension(dialog.FileName),".svg",StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Для SVG укажите расширение .svg.");
                File.WriteAllText(dialog.FileName,_svg);
                if(import)
                {
                    var warning=_insert(dialog.FileName);
                    _note.Text=String.IsNullOrEmpty(warning)?"SVG сохранён и вставлен. Закройте мастер без повторной вставки растра.":warning;
                }
                else _note.Text="SVG сохранён.";
            }
            catch(Exception ex){_note.Text=ex.GetBaseException().Message;}
        }
    }
}
