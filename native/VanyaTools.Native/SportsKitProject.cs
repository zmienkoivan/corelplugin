using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VanyaTools.Native
{
    internal sealed class SportsKitMark
    {
        public string File {get;set;}
        public string Preview {get;set;}
        public string Name {get;set;}
        public bool Sponsor {get;set;}
    }
    internal sealed class SportsKitRun
    {
        public string File {get;set;}
        public string Prompt {get;set;}
        public string Model {get;set;}
        public string Size {get;set;}
        public string Quality {get;set;}
        public SportsKitPart Part {get;set;}
        public int Variant {get;set;}
        public string Error {get;set;}
        public bool BakedMarks {get;set;}
        public bool Authorized {get;set;}
    }
    internal sealed class SportsKitProject
    {
        public int Version {get;set;}=1;
        public SportsKitOptions Options {get;set;}=new SportsKitOptions();
        public SportsKitOptions Overlay {get;set;}=new SportsKitOptions();
        public List<string> References {get;set;}=new List<string>();
        public List<SportsKitMark> Marks {get;set;}=new List<SportsKitMark>();
        public List<SportsKitRun> Variants {get;set;}=new List<SportsKitRun>();
        public List<SportsKitRun> Parts {get;set;}=new List<SportsKitRun>();
        public List<SportsKitPart> SelectedParts {get;set;}=new List<SportsKitPart>();
        public List<string> CurrentBatch {get;set;}=new List<string>();
        public int Approved {get;set;}=-1;
        internal string DirectoryPath;
        internal string Resolve(string file)
        {
            if(String.IsNullOrWhiteSpace(file)||file.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Path.IsPathRooted(file)||Path.GetFileName(file)!=file||file=="."||file=="..")throw new InvalidDataException("Недопустимый путь проекта формы.");
            return Path.Combine(DirectoryPath,file);
        }
        internal void Save()
        {
            string file=Path.Combine(DirectoryPath,"project.json"),tmp=file+".tmp";File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this));if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }
        internal List<SportsKitRun> PlanParts(IEnumerable<SportsKitPart> parts,string model,string quality)
        {
            if(Approved<0||Approved>=Variants.Count||!File.Exists(Resolve(Variants[Approved].File)))throw new InvalidOperationException("Сначала выберите готовый вариант формы.");
            SportsKitModels.Find(model);if(quality!="medium"&&quality!="high")throw new InvalidOperationException("Выберите качество.");var rows=parts.ToList();var selected=rows.Where(p=>p.Selected).ToList();if(selected.Count==0)throw new InvalidOperationException("Отметьте хотя бы одну деталь.");
            foreach(var row in rows)row.Validate();var json=new JavaScriptSerializer();SelectedParts=json.Deserialize<List<SportsKitPart>>(json.Serialize(rows));
            string sourceHash;using(var sha=SHA256.Create())using(var stream=File.OpenRead(Resolve(Variants[Approved].File)))sourceHash=Convert.ToBase64String(sha.ComputeHash(stream));
            var result=new List<SportsKitRun>();foreach(var part in selected)
            {
                part.Validate();string prompt=part.Prompt(Options),size=SportsKitModels.Size(part.Width,part.Height,true),id;
                if(!SportsKitModels.OpenAi(model))try{SublimationModels.Plan(model,part.Width,part.Height);}catch(InvalidOperationException){throw new InvalidOperationException("Выбранная модель не поддерживает пропорции детали «"+part.Name+"». Выберите GPT Image или измените размеры.");}
                using(var sha=SHA256.Create())id=String.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(sourceHash+model+quality+prompt+size)).Take(9).Select(b=>b.ToString("x2")));
                string file="panel-"+id+".png";var existing=Parts.FirstOrDefault(p=>p.File==file);
                if(existing==null){existing=new SportsKitRun{File=file,Prompt=prompt,Model=model,Quality=quality,Size=size,Part=new JavaScriptSerializer().Deserialize<SportsKitPart>(new JavaScriptSerializer().Serialize(part)),Variant=Approved};Parts.Add(existing);}result.Add(existing);
            }
            Save();return result;
        }
        internal void Authorize(IEnumerable<SportsKitRun> runs)
        {
            var list=runs.ToList();foreach(var run in list)run.Authorized=true;CurrentBatch=list.Select(r=>r.File).ToList();Save();
        }
        internal List<SportsKitRun> Batch()=>CurrentBatch.Select(file=>Variants.Concat(Parts).First(r=>r.File==file)).Where(r=>r.Authorized).ToList();
    }
    internal sealed class SportsKitStore
    {
        internal readonly string Root;
        internal SportsKitStore(string root=null){Root=Path.GetFullPath(root??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VanyaTools","sports-kit"));}
        internal SportsKitProject Create(SportsKitOptions options,IEnumerable<string> references,bool imported=false)
        {
            options.Validate();string[] paths=references.ToArray();if(paths.Length<1||paths.Length>8)throw new InvalidOperationException("Добавьте от 1 до 8 референсов формы.");
            string dir=Path.Combine(Root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);var json=new JavaScriptSerializer();
            var project=new SportsKitProject{DirectoryPath=dir,Options=json.Deserialize<SportsKitOptions>(json.Serialize(options)),Overlay=json.Deserialize<SportsKitOptions>(json.Serialize(options))};
            for(int i=0;i<paths.Length;i++)
            {
                string file="reference-"+(i+1)+".png";BitmapSource image=EmbroideryImages.Load(paths[i]);double scale=Math.Min(1,2048d/Math.Max(image.PixelWidth,image.PixelHeight));if(scale<1)image=new TransformedBitmap(image,new ScaleTransform(scale,scale));EmbroideryImages.Save(image,project.Resolve(file));project.References.Add(file);
            }
            for(int i=0;i<options.Variants;i++)project.Variants.Add(new SportsKitRun{File="variant-"+(i+1)+".png",Prompt=imported?"":options.DesignPrompt(i+1),Model=options.Model,Quality=options.Quality,Size="2048x1536",Variant=i,BakedMarks=imported});
            if(!imported)project.Authorize(project.Variants);else project.Save();File.WriteAllText(Path.Combine(Root,"last.txt"),Path.GetFileName(dir));return project;
        }
        internal SportsKitProject Last()
        {string pointer=Path.Combine(Root,"last.txt");if(!File.Exists(pointer))return null;string id=File.ReadAllText(pointer).Trim();if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Повреждён указатель проекта формы.");return Load(Path.Combine(Root,id,"project.json"));}
        internal SportsKitProject Load(string file)
        {
            if(new FileInfo(file).Length>2000000)throw new InvalidDataException("Файл проекта формы слишком большой.");
            var project=new JavaScriptSerializer().Deserialize<SportsKitProject>(File.ReadAllText(file));if(project==null||project.Version!=1||project.Options==null||project.Overlay==null)throw new InvalidDataException("Неизвестный формат проекта формы.");project.DirectoryPath=Path.GetDirectoryName(Path.GetFullPath(file));project.Options.Validate();project.Overlay.Validate();
            if(project.References==null||project.References.Count<1||project.References.Count>8||project.Variants==null||project.Variants.Count>4||project.Parts==null||project.Parts.Count>500||project.Marks==null||project.Marks.Count>10)throw new InvalidDataException("Повреждён состав проекта формы.");
            if(project.Approved< -1||project.Approved>=project.Variants.Count||project.SelectedParts==null||project.SelectedParts.Count>14||project.CurrentBatch==null||project.CurrentBatch.Count>14)throw new InvalidDataException("Повреждена очередь проекта формы.");
            var all=project.Variants.Concat(project.Parts).ToList();if(all.Select(r=>r.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=all.Count)throw new InvalidDataException("Повтор файла в проекте формы.");
            foreach(string path in project.References)project.Resolve(path);foreach(var run in all){project.Resolve(run.File);SportsKitModels.Find(run.Model);run.Part?.Validate();if(run.Variant<0||run.Variant>=project.Variants.Count||run.Prompt==null||run.Prompt.Length>20000||(run.Quality!="medium"&&run.Quality!="high"))throw new InvalidDataException("Повреждены параметры задания формы.");}
            foreach(var run in project.Parts)if(run.Part==null)throw new InvalidDataException("Не указана деталь формы.");foreach(var part in project.SelectedParts)part.Validate();foreach(string path in project.CurrentBatch)if(!all.Any(r=>r.File==path&&r.Authorized))throw new InvalidDataException("Не подтверждён запуск очереди.");
            foreach(var mark in project.Marks){project.Resolve(mark.File);if(!String.IsNullOrEmpty(mark.Preview))project.Resolve(mark.Preview);}
            return project;
        }
    }
    internal delegate void SportsKitImageWorker(SportsKitRun run,string[] references,string key,string output,bool resume,Action<string> progress,CancellationToken cancel);
    internal static class SportsKitGeneration
    {
        internal static void Run(SportsKitProject project,IEnumerable<SportsKitRun> runs,string openAiKey,string replicateKey,Action<string> progress,CancellationToken cancel,SportsKitImageWorker worker=null)
        {
            foreach(var run in runs)
            {
                cancel.ThrowIfCancellationRequested();string output=project.Resolve(run.File);if(File.Exists(output)&&new FileInfo(output).Length>0)continue;
                if(!run.Authorized)throw new InvalidOperationException("Генерация этой детали ещё не подтверждена.");
                string key=SportsKitModels.OpenAi(run.Model)?openAiKey:replicateKey;if(String.IsNullOrWhiteSpace(key))throw new InvalidOperationException(SportsKitModels.OpenAi(run.Model)?"Сохраните ключ OpenAI в настройках ИИ.":"Сохраните ключ Replicate в настройках ИИ.");
                string[] references=(run.Part==null?project.References:new List<string>{project.Variants[run.Variant].File}).Select(project.Resolve).ToArray();
                string marker=output+".started";bool resume=File.Exists(marker);File.WriteAllText(marker,DateTime.UtcNow.ToString("O"));
                progress?.Invoke(run.Part==null?"Вариант "+(run.Variant+1)+" / "+project.Variants.Count:run.Part.Name);
                try{(worker??Predict)(run,references,key,output,resume,progress,cancel);run.Error=null;project.Save();}
                catch(Exception error){run.Error=error.GetBaseException().Message;project.Save();throw;}
            }
        }
        private static void Predict(SportsKitRun run,string[] references,string key,string output,bool resume,Action<string> progress,CancellationToken cancel)
        {
            if(SportsKitModels.OpenAi(run.Model)){OpenAiImageWorkerClient.RunMany(run.Model.Substring("openai:".Length),key,run.Prompt,references,output,run.Size,run.Quality,progress,cancel);return;}
            var copies=new List<string>();try
            {
                foreach(string reference in references){string file=Path.Combine(Path.GetDirectoryName(output),"upload-"+Guid.NewGuid().ToString("N").Substring(0,8)+".png");File.Copy(reference,file);copies.Add(file);}
                string[] size=run.Size.Split('x');int w=Int32.Parse(size[0]),h=Int32.Parse(size[1]);var input=SublimationModels.Input(run.Model,"replicate-file:"+copies[0],run.Prompt,w,h);input["image_input"]=copies.Select(p=>"replicate-file:"+p).ToArray();input["resolution"]=run.Part==null?"2K":"4K";
                // A local .started marker can precede connection/upload failures.
                // Only the helper's pre-POST marker or saved prediction implies a
                // possibly billable job. The helper still guards ambiguous POSTs.
                ReplicateWorkerClient.Run(run.Model,key,input,output,progress,cancel,ReplicateContinuation(output));
            }
            finally{foreach(string file in copies)try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        internal static bool ReplicateContinuation(string output)=>File.Exists(output+".submitted")||File.Exists(output+".prediction.json");
    }
}
