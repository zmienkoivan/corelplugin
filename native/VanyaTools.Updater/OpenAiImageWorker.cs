using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace VanyaTools.Updater
{
    // Keep API credentials and network requests out of the CorelDRAW process.
    internal static class OpenAiImageWorker
    {
        public static int Run()=>Run(null);
        internal static int Run(Func<HttpWebRequest> createRequest,TextReader input=null)
        {
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = Encoding.UTF8;
            var serializer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            string cancelPath = null;
            OpenAiImageReceipt receipt=null;string outputPath=null;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var job = serializer.Deserialize<Dictionary<string, object>>(
                    Encoding.UTF8.GetString(Convert.FromBase64String((input??Console.In).ReadToEnd().Trim())));
                if (job == null) throw new InvalidDataException("Пустой запрос OpenAI.");
                string token = Required(job, "token");
                string model = Required(job, "model");
                string prompt = Required(job, "prompt");
                outputPath = Required(job, "output_path");
                cancelPath = Required(job, "cancel_path");
                if (File.Exists(outputPath) && new FileInfo(outputPath).Length > 0)
                { Reply(serializer, true, null, false); return 0; }
                string[] paths;
                if(job.TryGetValue("image_paths",out object many)&&many is IList list)paths=list.Cast<object>().Select(Convert.ToString).ToArray();
                else paths=new[]{Required(job,"image_path"),job.ContainsKey("style_path")?Convert.ToString(job["style_path"]):null}.Where(p=>!String.IsNullOrWhiteSpace(p)).ToArray();
                string size=job.ContainsKey("size")?Convert.ToString(job["size"]):"auto",quality=job.ContainsKey("quality")?Convert.ToString(job["quality"]):"high";
                Validate(paths,size,quality);
                CheckCancelled(cancelPath);
                receipt=OpenAiImageReceipt.Before(outputPath,OpenAiImageReceipt.Hash(model,prompt,size,quality,paths));
                Console.Error.WriteLine("PROGRESS:sending");
                var request = createRequest!=null?createRequest():(HttpWebRequest)WebRequest.Create("https://api.openai.com/v1/images/edits");
                request.Method = "POST";
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
                request.Timeout = 10 * 60 * 1000;
                request.ReadWriteTimeout = 10 * 60 * 1000;
                string boundary = "VanyaTools" + Guid.NewGuid().ToString("N");
                request.ContentType = "multipart/form-data; boundary=" + boundary;
                using (var cancelTimer = new Timer(_ =>
                    { if (File.Exists(cancelPath)) request.Abort(); }, null, 500, 500))
                {
                    using (Stream body = request.GetRequestStream())
                    {
                        Field(body, boundary, "model", model);
                        Field(body, boundary, "prompt", prompt);
                        Field(body, boundary, "quality", quality);
                        Field(body, boundary, "size", size);
                        Field(body, boundary, "n", "1");
                        Field(body, boundary, "output_format", "png");
                        for(int index=0;index<paths.Length;index++)Image(body,boundary,paths[index],"reference-"+(index+1)+".png");
                        Write(body, "--" + boundary + "--\r\n");
                    }
                    CheckCancelled(cancelPath);
                    Console.Error.WriteLine("PROGRESS:processing");
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = reader.ReadToEnd();
                        var data = serializer.Deserialize<Dictionary<string, object>>(json);
                        var images = data != null && data.ContainsKey("data") ? data["data"] as IList : null;
                        var image = images != null && images.Count > 0 ? images[0] as Dictionary<string, object> : null;
                        string encoded = image != null && image.ContainsKey("b64_json")
                            ? Convert.ToString(image["b64_json"]) : null;
                        if (String.IsNullOrWhiteSpace(encoded))
                            throw new InvalidDataException("OpenAI не вернул изображение.");
                        Console.Error.WriteLine("PROGRESS:downloading");
                        byte[] bytes = Convert.FromBase64String(encoded);
                        if (bytes.Length < 8 || !bytes.Take(8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})) throw new InvalidDataException("OpenAI не вернул корректный PNG.");
                        File.WriteAllBytes(outputPath + ".part", bytes);
                        if (File.Exists(outputPath)) File.Replace(outputPath + ".part", outputPath, null);
                        else File.Move(outputPath + ".part", outputPath);
                        receipt.Status="complete";receipt.RequestId=response.Headers["x-request-id"];receipt.Save(outputPath);
                    }
                }
                Reply(serializer, true, null, false);
                return 0;
            }
            catch (Exception ex)
            {
                if(receipt!=null&&outputPath!=null)
                {
                    var response=(ex as WebException)?.Response as HttpWebResponse;
                    if(response!=null&&OpenAiImageReceipt.Rejected((int)response.StatusCode))receipt.Status="rejected";
                    else receipt.Status="unknown";
                    try{receipt.Save(outputPath);}catch(IOException){}catch(UnauthorizedAccessException){}
                }
                bool cancelled = !String.IsNullOrEmpty(cancelPath) && File.Exists(cancelPath);
                string message = cancelled ? "Операция отменена." : ApiError(ex);
                Reply(serializer, false, message, cancelled);
                return 1;
            }
        }

        internal static void Validate(string[] paths,string size,string quality)
        {
            if(paths==null||paths.Length<1||paths.Length>16)throw new InvalidDataException("Нужно от 1 до 16 референсов OpenAI.");
            long total=0;foreach(string path in paths){var file=new FileInfo(path);if(!file.Exists||file.Length==0||file.Length>50L*1024*1024)throw new InvalidDataException("Не найден референс или его размер превышает 50 МБ.");total+=file.Length;}
            if(total>100L*1024*1024)throw new InvalidDataException("Суммарный размер референсов больше 100 МБ.");
            if(!new[]{"low","medium","high","xhigh","max","auto"}.Contains(quality))throw new InvalidDataException("Неверное качество OpenAI.");
            if(size=="auto")return;var match=System.Text.RegularExpressions.Regex.Match(size??"",@"^(\d{3,4})x(\d{3,4})$");
            if(!match.Success)throw new InvalidDataException("Неверный размер OpenAI.");
            int w=Int32.Parse(match.Groups[1].Value),h=Int32.Parse(match.Groups[2].Value);long pixels=(long)w*h;
            if(w%16!=0||h%16!=0||w>3840||h>3840||w>h*3||h>w*3||pixels<655360||pixels>8294400)throw new InvalidDataException("Размер OpenAI должен быть кратен 16, до 3840 px по стороне и до 8,29 Мп.");
        }

        private static string Required(Dictionary<string, object> values, string key)
        {
            string value = values.ContainsKey(key) ? Convert.ToString(values[key]) : null;
            if (String.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Не заполнено поле " + key + ".");
            return value;
        }

        private static void CheckCancelled(string path)
        {
            if (File.Exists(path)) throw new OperationCanceledException("Операция отменена.");
        }

        private static string ApiError(Exception error)
        {
            var web = error as WebException;
            if (web == null || web.Response == null) return error.Message;
            try
            {
                using (var reader = new StreamReader(web.Response.GetResponseStream(), Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    var parsed = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                    var details = parsed != null && parsed.ContainsKey("error")
                        ? parsed["error"] as Dictionary<string, object> : null;
                    string message = details != null && details.ContainsKey("message")
                        ? Convert.ToString(details["message"]) : web.Message;
                    var response = web.Response as HttpWebResponse;
                    return "OpenAI HTTP " + (response == null ? "ошибка" : ((int)response.StatusCode).ToString()) + ": " + message;
                }
            }
            catch { return web.Message; }
        }

        private static void Field(Stream stream, string boundary, string name, string value)
        {
            Write(stream, "--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + name +
                "\"\r\n\r\n" + value + "\r\n");
        }

        private static void Image(Stream stream, string boundary, string path, string filename)
        {
            Write(stream, "--" + boundary + "\r\nContent-Disposition: form-data; name=\"image[]\"; filename=\"" + filename + "\"\r\n" +
                "Content-Type: image/png\r\n\r\n");
            using (var file = File.OpenRead(path)) file.CopyTo(stream);
            Write(stream, "\r\n");
        }

        private static void Write(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void Reply(JavaScriptSerializer serializer, bool ok, string error, bool cancelled)
        {
            string payload = serializer.Serialize(new Dictionary<string, object>
                { ["ok"] = ok, ["error"] = error, ["cancelled"] = cancelled });
            Console.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)));
        }
    }
}
