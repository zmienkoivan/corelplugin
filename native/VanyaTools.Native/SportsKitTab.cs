using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace VanyaTools.Native
{
    internal sealed class SportsKitTab : UserControl
    {
        private sealed class DraftMark{internal string File,Preview,Name;internal bool Sponsor;}
        private readonly Func<SublimationCapture> _capture;
        private readonly Func<string> _replicate,_openAi;
        private readonly Action<string,bool> _status;
        private readonly SportsKitStore _store;
        private readonly SportsKitImageWorker _worker;
        private readonly Action<SportsKitProject,SportsKitRun> _insert;
        private readonly Func<string,bool> _confirm;
        private readonly TabControl _steps=new TabControl();
        private readonly ComboBox _count,_outfit,_model,_quality,_partModel,_sponsors;
        private readonly CheckBox _colors,_pattern,_composition,_placement,_shorts,_frontNumber;
        private readonly TextBox _brief,_team,_surname,_number,_font,_textColor;
        private readonly StackPanel _refsPanel=new StackPanel(),_marksPanel=new StackPanel(),_variants=new StackPanel(),_results=new StackPanel(),_design;
        private readonly TextBlock _activity;
        private readonly ProgressBar _progress;
        private readonly Button _cancel,_generate,_resume,_panels;
        private readonly DataGrid _parts;
        private readonly List<string> _references=new List<string>();
        private readonly List<DraftMark> _marks=new List<DraftMark>();
        private readonly string _draft;
        private SportsKitProject _project;
        private List<SportsKitPart> _rows=new List<SportsKitPart>();
        private List<SportsKitRun> _pending;
        private CancellationTokenSource _cancellation;
        private bool _busy,_loaded;
        internal SportsKitTab(Func<SublimationCapture> capture,Func<string> replicate,Func<string> openAi,Action<string,bool> status,SportsKitStore store=null,SportsKitImageWorker worker=null,Action<SportsKitProject,SportsKitRun> insert=null,Func<string,bool> confirm=null)
        {
            _capture=capture;_replicate=replicate;_openAi=openAi;_status=status;_store=store??new SportsKitStore();_worker=worker;_insert=insert??SportsKitCorel.Insert;_confirm=confirm??(text=>MessageBox.Show(text,"Форма · платная генерация",MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes);
            _draft=Path.Combine(_store.Root,"draft-"+Guid.NewGuid().ToString("N"));
            var root=new DockPanel{Margin=new Thickness(5)};Content=root;
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            _activity=Note("Добавьте референсы и отметьте, что можно менять.");footer.Children.Add(_activity);
            _progress=new ProgressBar{Height=6,IsIndeterminate=true,Visibility=Visibility.Collapsed};footer.Children.Add(_progress);
            _cancel=Button("Остановить",()=>_cancellation?.Cancel());_cancel.Visibility=Visibility.Collapsed;footer.Children.Add(_cancel);
            _resume=Button("Продолжить сохранённый запуск",async()=>await Continue());footer.Children.Add(_resume);
            var projects=new UniformGrid{Columns=2};projects.Children.Add(Button("Открыть проект…",Open));projects.Children.Add(Button("Сохранить проект…",SaveCopy));footer.Children.Add(projects);
            root.Children.Add(_steps);
            _design=new StackPanel{Margin=new Thickness(5)};Step("1. Дизайн",_design);
            _design.Children.Add(Note("Референсы → варианты → выбранные детали. ИИ рисует фон; надписи и исходные логотипы добавляются отдельными объектами Corel."));
            var sources=new UniformGrid{Columns=2};sources.Children.Add(Button("Референс из Corel",Capture));sources.Children.Add(Button("Референсы из файлов…",Files));_design.Children.Add(sources);_design.Children.Add(_refsPanel);
            _design.Children.Add(Note("Состав комплекта"));_outfit=Choice(new[]{"Мужская футболка","Женская майка без рукавов","Мужской и женский комплекты"});_design.Children.Add(_outfit);
            _shorts=Check("Добавить шорты",true);_design.Children.Add(_shorts);
            var options=new UniformGrid{Columns=2};var n=new StackPanel();n.Children.Add(Note("Вариантов"));_count=new ComboBox{ItemsSource=new[]{1,2,3,4},SelectedItem=2};n.Children.Add(_count);options.Children.Add(n);
            var q=new StackPanel();q.Children.Add(Note("Качество"));_quality=Choice(new[]{"Высокое","Черновик"});q.Children.Add(_quality);options.Children.Add(q);_design.Children.Add(options);
            _design.Children.Add(Note("Что разрешено менять"));var changes=new UniformGrid{Columns=2};_colors=Check("Цвета",true);_pattern=Check("Паттерн",true);_composition=Check("Композицию",false);_placement=Check("Места нанесений",false);foreach(var box in new[]{_colors,_pattern,_composition,_placement})changes.Children.Add(box);_design.Children.Add(changes);
            _design.Children.Add(Note("Пожелания: цвета, стиль, что сохранить"));_brief=new TextBox{AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=65,MaxHeight=125,MaxLength=4000,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};_design.Children.Add(_brief);
            _model=ModelChoice();_design.Children.Add(_model);
            _design.Children.Add(Note("Каждый вариант и каждая деталь — отдельный запрос. Готовые файлы используются повторно без генерации. Ключ OpenAI: Настройки → ИИ · OpenAI API."));
            var editable=new StackPanel();editable.Children.Add(Note("Эти элементы не запекаются в фон. В Corel фамилия/номер — живой текст, логотип — отдельный исходный объект. Растровый исходник логотипа остаётся растром."));
            _team=Field(editable,"Команда, если нет логотипа","");_surname=Field(editable,"Фамилия","ФАМИЛИЯ");_number=Field(editable,"Номер","7");_frontNumber=Check("Маленький номер на груди",true);editable.Children.Add(_frontNumber);
            _sponsors=Choice(new[]{"Спонсоры на груди","Спонсоры под номером на спине","Главный на груди, остальные на спине","На рукавах / груди майки"});_sponsors.SelectedIndex=1;editable.Children.Add(_sponsors);
            _font=Field(editable,"Шрифт надписей","Arial");_textColor=Field(editable,"Цвет текста · #RRGGBB","#FFFFFF");
            editable.Children.Add(Note("Логотип из Corel сохраняется с превью. Для файла SVG / PDF / CDR точный вид будет виден после вставки в Corel."));
            var logoActions=new UniformGrid{Columns=2};logoActions.Children.Add(Button("Лого из Corel",()=>Logo(false)));logoActions.Children.Add(Button("Спонсор из Corel",()=>Logo(true)));editable.Children.Add(logoActions);
            editable.Children.Add(Button("Логотип из SVG / PDF / CDR…",LogoFile));editable.Children.Add(_marksPanel);editable.Children.Add(Button("Обновить нанесения в превью",RefreshOverlays));
            _design.Children.Add(new Expander{Header="Редактируемые надписи и логотипы",Content=editable,IsExpanded=false});
            _generate=DockerTheme.Primary(Button("Создать варианты",async()=>await Generate()));_design.Children.Add(_generate);_design.Children.Add(Button("У меня уже есть готовый мокап…",Existing));
            Step("2. Варианты",_variants);
            var panel=new StackPanel{Margin=new Thickness(5)};Step("3. Детали",panel);panel.Children.Add(Note("Выберите готовый вариант на шаге 2. Отметьте нужные детали и задайте размер прямоугольника каждой, мм. Стороны — со стороны человека."));
            _parts=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,MinHeight=180,MaxHeight=430,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionUnit=DataGridSelectionUnit.FullRow};
            _parts.Columns.Add(new DataGridCheckBoxColumn{Header="✓",Binding=new Binding("Selected"),Width=30});_parts.Columns.Add(new DataGridTextColumn{Header="Деталь",Binding=new Binding("Name"),IsReadOnly=true,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});_parts.Columns.Add(new DataGridTextColumn{Header="Ш",Binding=new Binding("Width"),Width=48});_parts.Columns.Add(new DataGridTextColumn{Header="В",Binding=new Binding("Height"),Width=48});panel.Children.Add(_parts);
            var pick=new UniformGrid{Columns=2};pick.Children.Add(Button("Все детали",()=>SelectParts(true)));pick.Children.Add(Button("Снять отметки",()=>SelectParts(false)));panel.Children.Add(pick);
            _partModel=ModelChoice();panel.Children.Add(_partModel);panel.Children.Add(Note("Фон под лекало, без надписей и номеров. Лекало накладывается в Corel. Реальное разрешение зависит от размера файла ИИ; фиктивное увеличение до 300 DPI не добавляется."));
            _panels=DockerTheme.Primary(Button("Получить отмеченные детали",async()=>await Panels()));panel.Children.Add(_panels);panel.Children.Add(Button("Вставить все готовые детали в Corel",InsertAll));panel.Children.Add(_results);
            _count.SelectionChanged+=(_,__)=>_generate.Content="Создать "+_count.SelectedItem+" варианта";
            Loaded+=(_,__)=>{if(_loaded)return;_loaded=true;try{var project=_store.Last();if(project!=null)Use(project);}catch(Exception error){Report(error.Message,true);}};
            State();
        }
        private void Step(string name,StackPanel panel)=>_steps.Items.Add(new TabItem{Header=name,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}});
        private static TextBlock Note(string text)=>new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,4,2,4),FontSize=11};
        private static Button Button(string text,Action action){var b=new Button{Content=text,Margin=new Thickness(2,3,2,3),MinHeight=28};b.Click+=(_,__)=>{try{action();}catch(Exception error){MessageBox.Show(error.GetBaseException().Message,"Форма");}};return b;}
        private static CheckBox Check(string text,bool value)=>new CheckBox{Content=text,IsChecked=value,Margin=new Thickness(3,4,3,4)};
        private static ComboBox Choice(string[] names)=>new ComboBox{ItemsSource=names,SelectedIndex=0,Margin=new Thickness(1,3,1,4)};
        private static ComboBox ModelChoice()=>new ComboBox{ItemsSource=SportsKitModels.All,SelectedIndex=0,Margin=new Thickness(1,6,1,4)};
        private static TextBox Field(Panel panel,string label,string text){panel.Children.Add(Note(label));var box=new TextBox{Text=text,MaxLength=120};panel.Children.Add(box);return box;}
        private SportsKitOptions Read()=>new SportsKitOptions{Variants=(int)_count.SelectedItem,Outfit=_outfit.SelectedIndex,Shorts=_shorts.IsChecked==true,ChangeColors=_colors.IsChecked==true,ChangePattern=_pattern.IsChecked==true,ChangeComposition=_composition.IsChecked==true,MoveMarks=_placement.IsChecked==true,Brief=_brief.Text.Trim(),Model=((SportsKitModels.Choice)_model.SelectedItem).Id,Quality=_quality.SelectedIndex==0?"high":"medium",Team=_team.Text.Trim(),Surname=_surname.Text.Trim(),Number=_number.Text.Trim(),FrontNumber=_frontNumber.IsChecked==true,SponsorLayout=_sponsors.SelectedIndex,Font=_font.Text.Trim(),TextColor=_textColor.Text.Trim()};
        private void Capture(){if(_busy)return;var selected=_capture();_references.Add(selected.Path);RefreshReferences();}
        private void Files(){var dialog=new OpenFileDialog{Filter="Изображения|*.png;*.jpg;*.jpeg;*.webp;*.bmp",Multiselect=true};if(dialog.ShowDialog()==true){_references.AddRange(dialog.FileNames);RefreshReferences();}}
        private void RefreshReferences()
        {
            _refsPanel.Children.Clear();for(int i=0;i<_references.Count;i++){int at=i;var row=new DockPanel();var remove=Button("×",()=>{_references.RemoveAt(at);RefreshReferences();});DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);row.Children.Add(Note((i==0?"Главный: ":"Референс: ")+Path.GetFileName(_references[i])));_refsPanel.Children.Add(row);}
        }
        private void Logo(bool sponsor)
        {
            Directory.CreateDirectory(_draft);var mark=SportsKitCorel.CaptureLogo(_draft,sponsor);if(!sponsor)_marks.RemoveAll(m=>!m.Sponsor);_marks.Add(new DraftMark{File=Path.Combine(_draft,mark.File),Preview=Path.Combine(_draft,mark.Preview),Name=mark.Name,Sponsor=sponsor});RefreshMarks();RefreshOverlays();
        }
        private void LogoFile()
        {
            var dialog=new OpenFileDialog{Filter="Векторные логотипы|*.svg;*.pdf;*.cdr"};if(dialog.ShowDialog()!=true)return;Directory.CreateDirectory(_draft);string file=Path.Combine(_draft,"mark-"+Guid.NewGuid().ToString("N").Substring(0,8)+Path.GetExtension(dialog.FileName));File.Copy(dialog.FileName,file);_marks.Add(new DraftMark{File=file,Name=Path.GetFileNameWithoutExtension(dialog.FileName),Sponsor=_marks.Any(m=>!m.Sponsor)});RefreshMarks();RefreshOverlays();
        }
        private void RefreshMarks()
        {_marksPanel.Children.Clear();foreach(var mark in _marks.ToArray()){var row=new DockPanel();var remove=Button("×",()=>{_marks.Remove(mark);RefreshMarks();RefreshOverlays();});DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);row.Children.Add(Note((mark.Sponsor?"Спонсор: ":"Команда: ")+mark.Name));_marksPanel.Children.Add(row);}}
        private void CopyMarks(SportsKitProject project)
        {
            if(_marks.Count>10)throw new InvalidOperationException("Оставьте не больше 10 логотипов.");project.Marks.Clear();foreach(var mark in _marks)
            {
                string file=Path.GetFileName(mark.File),preview=mark.Preview==null?null:Path.GetFileName(mark.Preview);Copy(mark.File,project.Resolve(file));if(preview!=null)Copy(mark.Preview,project.Resolve(preview));project.Marks.Add(new SportsKitMark{File=file,Preview=preview,Name=mark.Name,Sponsor=mark.Sponsor});
            }
            void Copy(string source,string target){if(!String.Equals(Path.GetFullPath(source),Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase)&&!File.Exists(target))File.Copy(source,target);}
        }
        private void SyncOverlays(){if(_project==null)return;if(!_parts.CommitEdit(DataGridEditingUnit.Cell,true)||!_parts.CommitEdit(DataGridEditingUnit.Row,true))throw new InvalidOperationException("Проверьте размеры деталей.");var options=Read();options.Validate();_project.Overlay=options;if(_rows.Count>0){foreach(var row in _rows)row.Validate();var json=new System.Web.Script.Serialization.JavaScriptSerializer();_project.SelectedParts=json.Deserialize<List<SportsKitPart>>(json.Serialize(_rows));}CopyMarks(_project);_project.Save();}
        private void RefreshOverlays(){SyncOverlays();RefreshOutputs();}
        private async Task Generate()
        {
            if(_busy)return;try{var options=Read();options.Validate();options.DesignPrompt(1);if(_references.Count==0)throw new InvalidOperationException("Добавьте референс формы.");CheckKey(options.Model);if(!_confirm("Создать "+options.Variants+" варианта? Каждый вариант — отдельный платный запрос "+SportsKitModels.Find(options.Model).Name+". Тексты и логотипы будут отдельными объектами Corel."))return;
                _project=_store.Create(options,_references);CopyMarks(_project);_project.Save();_rows.Clear();_pending=_project.Variants;await Execute(_pending);_steps.SelectedIndex=1;
            }catch(Exception error){Report(error.GetBaseException().Message,true);}
        }
        private async Task Continue(){if(_busy||_project==null)return;try{await Execute(_project.Batch());}catch(Exception error){Report(error.GetBaseException().Message,true);}}
        private async Task Panels()
        {
            if(_busy||_project==null)return;try{if(!_parts.CommitEdit(DataGridEditingUnit.Cell,true)||!_parts.CommitEdit(DataGridEditingUnit.Row,true))throw new InvalidOperationException("Проверьте размеры деталей.");string model=((SportsKitModels.Choice)_partModel.SelectedItem).Id;SyncOverlays();var runs=_project.PlanParts(_rows,model,_quality.SelectedIndex==0?"high":"medium");int count=runs.Count(r=>!File.Exists(_project.Resolve(r.File)));if(count>0){CheckKey(model);if(!_confirm("Получить "+runs.Count+" отмеченных деталей? Новых платных запросов: "+count+" · "+SportsKitModels.Find(model).Name+". Готовые детали будут использованы повторно."))return;}_project.Authorize(runs);_pending=runs;await Execute(runs);}catch(Exception error){Report(error.GetBaseException().Message,true);}
        }
        private void CheckKey(string model){string key=SportsKitModels.OpenAi(model)?_openAi():_replicate();if(String.IsNullOrWhiteSpace(key)||key.Length<8)throw new InvalidOperationException(SportsKitModels.OpenAi(model)?"Сохраните API-ключ: Настройки → ИИ · OpenAI API.":"Сохраните ключ Replicate в настройках.");}
        private async Task Execute(IEnumerable<SportsKitRun> runs)
        {
            _busy=true;_cancellation=new CancellationTokenSource();State();var project=_project;var snapshot=runs.ToList();var token=_cancellation.Token;
            try{string openAi=_openAi(),replicate=_replicate();await Task.Run(()=>SportsKitGeneration.Run(project,snapshot,openAi,replicate,Progress,token,_worker),token);Report("Готово. Выберите результат; повторная вставка не вызывает ИИ.",false);}
            catch(OperationCanceledException){Report("Запуск остановлен. Готовые файлы сохранены.",false);}
            catch(Exception error){Report(error.GetBaseException().Message,true);}
            finally{_busy=false;_cancellation.Dispose();_cancellation=null;RefreshOutputs();State();}
        }
        private void Approve(int index)
        {
            if(_project==null)return;_project.Approved=index;_project.Save();_rows=_project.SelectedParts.Count>0?_project.SelectedParts:SportsKitPart.Create(_project.Options);_parts.ItemsSource=_rows;_partModel.SelectedItem=SportsKitModels.Find(_project.Options.Model);_steps.SelectedIndex=2;State();Report("Вариант "+(index+1)+" выбран. Отметьте детали для развёртки.",false);
        }
        private void SelectParts(bool selected){foreach(var row in _rows)row.Selected=selected;_parts.Items.Refresh();}
        private void RefreshOutputs()
        {
            _variants.Children.Clear();_results.Children.Clear();if(_project==null){_variants.Children.Add(Note("Здесь появятся варианты формы."));return;}
            foreach(var run in _project.Variants)
            {
                if(!File.Exists(_project.Resolve(run.File))){_variants.Children.Add(Note("Вариант "+(run.Variant+1)+": "+(run.Error??"ещё не создан")));continue;}
                Card(_variants,run,"Вариант "+(run.Variant+1));int index=run.Variant;_variants.Children.Add(DockerTheme.Primary(Button("Этот вариант → детали",()=>Approve(index))));
            }
            foreach(var run in _project.Parts.Where(r=>r.Variant==_project.Approved&&File.Exists(_project.Resolve(r.File))))Card(_results,run,run.Part.Name+" · "+run.Part.Width+" × "+run.Part.Height+" мм");
        }
        private void Card(Panel panel,SportsKitRun run,string caption)
        {
            panel.Children.Add(Note(caption));try{panel.Children.Add(new Image{Source=SportsKitOverlays.Preview(_project,run),Height=run.Part==null?235:130,Stretch=Stretch.Uniform});}catch(Exception error){panel.Children.Add(Note("Превью недоступно: "+error.Message));}
            if(run.BakedMarks)panel.Children.Add(Note("Исходный мокап может содержать запечённые надписи. В развёртках они будут исключены, а затем добавлены редактируемыми объектами."));
            var actions=new UniformGrid{Columns=2};actions.Children.Add(Button("В Corel · редактируемо",()=>Insert(run)));actions.Children.Add(Button("Фон PNG ↗",()=>Process.Start(new ProcessStartInfo(_project.Resolve(run.File)){UseShellExecute=true})));panel.Children.Add(actions);
        }
        private void Insert(SportsKitRun run){SyncOverlays();try{_insert(_project,run);Report("Вставлены фон и отдельные редактируемые нанесения. Их можно двигать и менять в Corel.",false);}catch(Exception error){Report("Вставка не завершена: "+error.GetBaseException().Message+". Готовый фон сохранён; повтор ИИ не требуется.",true);}}
        private void InsertAll(){if(_project==null)return;SyncOverlays();var runs=_project.Batch().Where(r=>r.Part!=null&&r.Variant==_project.Approved&&File.Exists(_project.Resolve(r.File))).ToList();if(runs.Count==0)throw new InvalidOperationException("Сначала получите отмеченные детали.");foreach(var run in runs)_insert(_project,run);Report("Готовые детали вставлены в Corel с отдельными нанесениями.",false);}
        private void Existing()
        {
            var dialog=new OpenFileDialog{Filter="Готовый мокап|*.png;*.jpg;*.jpeg;*.bmp"};if(dialog.ShowDialog()!=true)return;var options=Read();options.Variants=1;_project=_store.Create(options,new[]{dialog.FileName},true);EmbroideryImages.Save(EmbroideryImages.Load(dialog.FileName),_project.Resolve(_project.Variants[0].File));CopyMarks(_project);_project.Save();RefreshOutputs();Approve(0);
        }
        private void Use(SportsKitProject project)
        {
            _project=project;var o=project.Options;var text=project.Overlay;_outfit.SelectedIndex=o.Outfit;_shorts.IsChecked=o.Shorts;_count.SelectedItem=o.Variants;_model.SelectedItem=SportsKitModels.Find(o.Model);_quality.SelectedIndex=o.Quality=="medium"?1:0;_colors.IsChecked=o.ChangeColors;_pattern.IsChecked=o.ChangePattern;_composition.IsChecked=o.ChangeComposition;_placement.IsChecked=o.MoveMarks;_brief.Text=o.Brief;
            _team.Text=text.Team;_surname.Text=text.Surname;_number.Text=text.Number;_frontNumber.IsChecked=text.FrontNumber;_sponsors.SelectedIndex=text.SponsorLayout;_font.Text=text.Font;_textColor.Text=text.TextColor;
            _references.Clear();_references.AddRange(project.References.Select(project.Resolve));_marks.Clear();foreach(var mark in project.Marks)_marks.Add(new DraftMark{File=project.Resolve(mark.File),Preview=mark.Preview==null?null:project.Resolve(mark.Preview),Name=mark.Name,Sponsor=mark.Sponsor});RefreshReferences();RefreshMarks();RefreshOutputs();if(project.Approved>=0&&project.Approved<project.Variants.Count)Approve(project.Approved);_pending=project.Batch();State();
        }
        private void Open(){if(_busy)return;var dialog=new OpenFileDialog{Filter="Проект формы|project.json"};if(dialog.ShowDialog()==true)Use(_store.Load(dialog.FileName));}
        private void SaveCopy()
        {
            if(_busy)return;if(_project==null)throw new InvalidOperationException("Сначала создайте или откройте проект.");SyncOverlays();using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="Папка для копии проекта формы"}){if(dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;string dest=Path.Combine(dialog.SelectedPath,"Форма-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,4));Directory.CreateDirectory(dest);foreach(string file in Directory.GetFiles(_project.DirectoryPath))File.Copy(file,Path.Combine(dest,Path.GetFileName(file)));Report("Проект сохранён: "+dest+". Открывается через project.json.",false);}
        }
        private void Progress(string text){if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>_activity.Text=text));}
        private void Report(string text,bool error){_activity.Text=text;_status?.Invoke(text,error);}
        private void State(){_steps.IsEnabled=!_busy;_cancel.Visibility=_busy?Visibility.Visible:Visibility.Collapsed;_progress.Visibility=_busy?Visibility.Visible:Visibility.Collapsed;_resume.IsEnabled=!_busy;_resume.Visibility=_project!=null&&_project.Batch().Any(r=>!File.Exists(_project.Resolve(r.File)))?Visibility.Visible:Visibility.Collapsed;_panels.IsEnabled=!_busy&&_project?.Approved>=0;}
    }
}
