using System;
using System.IO;

namespace VanyaTools.Native
{
    // One export has exactly one destination. Only queue jobs go into the
    // persistent outbox, which may be retried after Corel has been restarted.
    internal sealed class PrintPdfDestination
    {
        internal string QueueFolder { get; }
        internal string FilePath { get; }
        internal bool IsFile => FilePath != null;
        private readonly DateTime? _lastWriteUtc;
        private readonly long _size;

        private PrintPdfDestination(string queueFolder, FileInfo file)
        {
            QueueFolder = queueFolder;
            FilePath = file?.FullName;
            if (file != null && file.Exists)
            {
                _lastWriteUtc = file.LastWriteTimeUtc;
                _size = file.Length;
            }
        }

        internal static PrintPdfDestination Queue(string folder)
        {
            if (String.IsNullOrWhiteSpace(folder))
                throw new InvalidOperationException("Укажите папку этой кнопки в настройках печати.");
            return new PrintPdfDestination(folder, null);
        }

        // Called only after SaveFileDialog has confirmed the name and any overwrite.
        internal static PrintPdfDestination SaveAs(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !String.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Укажите имя файла с расширением .pdf.");
            return new PrintPdfDestination(null, new FileInfo(path));
        }

        internal long SaveValidatedPdf(string source)
        {
            if (!IsFile) throw new InvalidOperationException("Для сохранения нужен путь к PDF.");
            string temporary = Path.Combine(Path.GetDirectoryName(FilePath),
                ".Vanya-save-" + Guid.NewGuid().ToString("N") + ".partial");
            try
            {
                File.Copy(source, temporary);
                long bytes = new FileInfo(temporary).Length;
                if (_lastWriteUtc.HasValue)
                {
                    var existing = new FileInfo(FilePath);
                    if (!existing.Exists || existing.LastWriteTimeUtc != _lastWriteUtc.Value || existing.Length != _size)
                        throw new IOException("Файл изменился во время экспорта. Выберите имя для сохранения ещё раз.");
                    File.Replace(temporary, FilePath, null);
                }
                else File.Move(temporary, FilePath); // Never overwrite a file that appeared after the dialog.
                return bytes;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
