using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace VanyaTools.Updater
{
    internal sealed class OpenAiImageReceipt
    {
        public int Version {get;set;}=1;
        public string Fingerprint {get;set;}
        public string Status {get;set;}
        public string SentUtc {get;set;}
        public string RequestId {get;set;}
        internal static string PathFor(string output)=>output+".openai-receipt.json";
        internal static string Hash(string model,string prompt,string size,string quality,string[] paths)
        {
            using(var sha=SHA256.Create())
            {
                var files=new List<string>();foreach(string path in paths)using(var stream=File.OpenRead(path))files.Add(Convert.ToBase64String(sha.ComputeHash(stream)));
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new object[]{model,prompt,size,quality,files}))));
            }
        }
        internal static OpenAiImageReceipt Before(string output,string fingerprint)
        {
            string file=PathFor(output);
            if(File.Exists(file))
            {
                if(new FileInfo(file).Length>32000)throw new InvalidDataException("Повреждена квитанция OpenAI. Автоматический новый запрос не отправлен.");
                var old=new JavaScriptSerializer().Deserialize<OpenAiImageReceipt>(File.ReadAllText(file));
                if(old==null||old.Version!=1||old.Fingerprint!=fingerprint)throw new InvalidDataException("Параметры запроса OpenAI изменились. Создайте новое задание; сохранённый запуск не повторялся.");
                if(old.Status!="rejected")throw new InvalidOperationException("Ответ предыдущего запроса OpenAI не сохранён. Повтор может списать оплату ещё раз, поэтому автоматическая отправка заблокирована. Создайте новое задание для явного повторного запуска.");
            }
            var receipt=new OpenAiImageReceipt{Fingerprint=fingerprint,Status="sending",SentUtc=DateTime.UtcNow.ToString("O")};receipt.Save(output);return receipt;
        }
        internal void Save(string output)
        {
            string file=PathFor(output),tmp=file+".tmp";File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this));if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }
        internal static bool Rejected(int status)=>status==400||status==401||status==403||status==404||status==413||status==422||status==429;
    }
}
