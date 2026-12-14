using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace VanyaTools.Printing
{
    // Shared by Corel and the disposable network worker. Only validated PDFs
    // reach this journal; retries do not enter Corel or prepare a PDF again.
    internal sealed class PrintDeliveryJob
    {
        public int Schema { get; set; } = 1;
        public string Id { get; set; }
        public string Name { get; set; }
        public string Folder { get; set; }
        public long Bytes { get; set; }
        public string Sha256 { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public int SortedCutContours { get; set; }
        public string Warning { get; set; }
        public string State { get; set; } = PrintDeliveryOutbox.Ready;
        public string UpdatedUtc { get; set; }
        public string LastError { get; set; }
        public int Attempts { get; set; }
    }

    internal static class PrintDeliveryOutbox
    {
        internal const string Ready = "Ready", Copying = "Copying", Publishing = "Publishing", Delivered = "Delivered";
        internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VanyaTools", "PrintOutbox");
        internal static string Payload(string manifest) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest)), "payload.pdf");
        internal static string Target(PrintDeliveryJob job) => Path.Combine(job.Folder, job.Name);

        internal static string Create(string root, string id, string source, string name, string folder,
            double widthMm, double heightMm, int sortedCutContours, string warning)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Некорректный номер задания печати.");
            string directory = Path.Combine(Path.GetFullPath(root), id);
            if (Directory.Exists(directory)) throw new IOException("Задание печати уже существует.");
            var job = new PrintDeliveryJob { Id = id, Name = name, Folder = Path.GetFullPath(folder),
                WidthMm = widthMm, HeightMm = heightMm, SortedCutContours = sortedCutContours, Warning = warning };
            Validate(job);
            Directory.CreateDirectory(directory);
            string manifest = Path.Combine(directory, "job.json"), payload = Payload(manifest), temporary = payload + ".tmp";
            CopiedPayload copied = CopyFlushed(source, temporary);
            job.Bytes = copied.Bytes;
            if (job.Bytes <= 0) throw new InvalidDataException("Готовый PDF пуст.");
            job.Sha256 = copied.Sha256;
            File.Move(temporary, payload);
            Save(manifest, job);
            return manifest;
        }

        internal static PrintDeliveryJob Load(string manifest)
        {
            var info = new FileInfo(manifest);
            if (info.Length > 65536) throw new InvalidDataException("Повреждён журнал отправки PDF.");
            var job = new JavaScriptSerializer().Deserialize<PrintDeliveryJob>(File.ReadAllText(manifest, Encoding.UTF8));
            Validate(job);
            if (job.Bytes <= 0 || job.Sha256 == null || job.Sha256.Length != 64 || job.Sha256.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("Повреждены сведения о готовом PDF.");
            if (!String.Equals(new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(manifest))).Name, job.Id, StringComparison.Ordinal))
                throw new InvalidDataException("Номер задания не совпадает с папкой сохранённого PDF.");
            return job;
        }

        private static void Validate(PrintDeliveryJob job)
        {
            if (job == null || job.Schema != 1 || !Guid.TryParseExact(job.Id, "N", out _) ||
                String.IsNullOrWhiteSpace(job.Name) || Path.GetFileName(job.Name) != job.Name ||
                job.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !job.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                String.IsNullOrWhiteSpace(job.Folder) || !Path.IsPathRooted(job.Folder) ||
                !(job.WidthMm > 0) || Double.IsInfinity(job.WidthMm) || !(job.HeightMm > 0) || Double.IsInfinity(job.HeightMm) ||
                (job.State != Ready && job.State != Copying && job.State != Publishing && job.State != Delivered))
                throw new InvalidDataException("Повреждены параметры сохранённого задания печати.");
        }

        internal static void Save(string manifest, PrintDeliveryJob job)
        {
            job.UpdatedUtc = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            string temporary = manifest + ".tmp";
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(job));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(data, 0, data.Length); stream.Flush(true); }
            if (File.Exists(manifest)) File.Replace(temporary, manifest, null);
            else File.Move(temporary, manifest);
        }

        internal static string LatestPending(string root)
        {
            if (!Directory.Exists(root)) return null;
            string latest = null, time = "";
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                string path = Path.Combine(directory, "job.json");
                try
                {
                    PrintDeliveryJob job = Load(path);
                    if (job.State != Delivered && String.CompareOrdinal(job.UpdatedUtc, time) > 0)
                    { latest = path; time = job.UpdatedUtc; }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is InvalidOperationException) { }
            }
            return latest;
        }

        internal static PrintDeliveryJob Deliver(string manifest, Action<string> progress = null, Action<string> checkpoint = null)
        {
            // A second worker may not touch even a partial copy of this job.
            using (var gate = new FileStream(manifest + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                PrintDeliveryJob job = Load(manifest);
                if (job.State == Delivered) { RemoveDeliveredPayload(manifest); return job; } // RIP may already have consumed the PDF.
                try
                {
                    string target = Target(job);
                    if (MatchesTarget(target, job)) return Complete(manifest, job);
                    if (job.State == Publishing)
                        throw new IOException("Результат отправки неизвестен: PDF мог быть принят очередью. Проверьте очередь принтера. Автоматический повтор остановлен; готовый PDF сохранён.");
                    string source = Payload(manifest);
                    if (!Directory.Exists(job.Folder)) throw new IOException("Папка печати недоступна: " + job.Folder);
                    string staging = Path.Combine(job.Folder, ".Vanya-print-" + job.Id + ".partial");
                    job.State = Copying; job.Attempts++; job.LastError = null; Save(manifest, job);
                    progress?.Invoke("PDF готов. Передаю в папку печати…"); checkpoint?.Invoke("copying");
                    // Hash/count the local bytes as they are written. Reading the
                    // complete fresh NAS copy back would double network traffic.
                    CopiedPayload copied = CopyFlushed(source, staging);
                    checkpoint?.Invoke("copied");
                    if (copied.Bytes != job.Bytes || copied.Sha256 != job.Sha256)
                        throw new InvalidDataException("Сохранённый PDF изменён или скопирован не полностью. Отправка остановлена.");
                    // This commit precedes the only operation visible to the RIP.
                    // If the process dies afterwards, absence of target is NOT
                    // proof of failure: the RIP may have consumed it already.
                    job.State = Publishing; Save(manifest, job); checkpoint?.Invoke("publishing");
                    File.Move(staging, target);
                    checkpoint?.Invoke("published");
                    return Complete(manifest, job);
                }
                catch (Exception error)
                {
                    job.LastError = error.GetBaseException().Message;
                    try { Save(manifest, job); } catch { /* Never hide the original delivery error. */ }
                    throw;
                }
            }
        }

        private static PrintDeliveryJob Complete(string manifest, PrintDeliveryJob job)
        {
            job.State = Delivered; job.LastError = null; Save(manifest, job);
            // Keep the small receipt for idempotent retries, not every successful
            // print's large PDF. Failed/uncertain jobs always retain their PDF.
            RemoveDeliveredPayload(manifest);
            return job;
        }

        private static void RemoveDeliveredPayload(string manifest)
        {
            try { File.Delete(Payload(manifest)); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
        }

        private static bool MatchesTarget(string target, PrintDeliveryJob job)
        {
            // File.Exists hides access/network errors. Only genuine absence is
            // considered absent; failures must never trigger a blind new copy.
            try
            {
                using (var input = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length != job.Bytes || Hash(input) != job.Sha256)
                        throw new IOException("В папке печати уже есть другой PDF с этим именем. Повторная копия не создана.");
                    return true;
                }
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private struct CopiedPayload
        {
            internal long Bytes;
            internal string Sha256;
        }

        private static CopiedPayload CopyFlushed(string source, string destination)
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[1024 * 1024];
                long bytes = 0; int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    hash.TransformBlock(buffer, 0, count, buffer, 0);
                    output.Write(buffer, 0, count); bytes += count;
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                output.Flush(true);
                return new CopiedPayload { Bytes = bytes, Sha256 = Hex(hash.Hash) };
            }
        }

        private static string Hex(byte[] value) => BitConverter.ToString(value).Replace("-", "").ToLowerInvariant();
        private static string Hash(Stream input)
        { using (var hash = SHA256.Create()) return Hex(hash.ComputeHash(input)); }
    }
}
