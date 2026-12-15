using System;
using System.IO;
using VanyaTools.Printing;

namespace VanyaTools.Native
{
    internal enum PrintIccMode { Preserve = 0, Remove = 1, Assign = 2 }

    internal sealed class PrintIccOptions
    {
        internal const string PreserveTitle = "Как есть";
        internal const string RemoveTitle = "Без профиля ICC";
        internal const string Help = "«Как есть» сохраняет профили, которые Corel записал в PDF. " +
            "RGB и CMYK могут оставаться в одном файле со своими профилями. «Без профиля ICC» удаляет профили без пересчёта каналов. " +
            "При сведении в общий растр цвет сначала переводится в выбранную модель RGB или CMYK.";
        public PrintIccMode Mode { get; set; }
        public string ProfilePath { get; set; } = "";
        internal PrintIccOptions Copy() => new PrintIccOptions { Mode = Mode, ProfilePath = ProfilePath ?? "" };
        internal void Validate()
        {
            if (!Enum.IsDefined(typeof(PrintIccMode), Mode)) throw new InvalidOperationException("Выберите режим ICC.");
            if (Mode != PrintIccMode.Assign) return;
            string path = PrintExportSettings.NormalizeFolder(ProfilePath);
            IccProfileFile.Read(path); ProfilePath = path;
        }
        internal string Description
        {
            get
            {
                if (Mode == PrintIccMode.Remove) return RemoveTitle;
                if (Mode != PrintIccMode.Assign) return "Профили ICC · как есть";
                try { return "ICC входной: " + Path.GetFileName(ProfilePath ?? ""); }
                catch { return "ICC входной: проверьте путь в настройках"; }
            }
        }
    }
}
