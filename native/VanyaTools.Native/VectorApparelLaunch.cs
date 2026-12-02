using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace VanyaTools.Native
{
    // Path/preflight logic is independent of WPF and Corel. Building a command
    // never starts a process, imports a document, or downloads dependencies.
    internal static class VectorApparelLaunch
    {
        internal static readonly string[] RequiredFiles =
        {
            "runtime/pythonw.exe", "runtime/python.exe", "runtime/python312.dll", "runtime/python312.zip",
            "runtime/python312._pth", "runtime/_tkinter.pyd", "runtime/tcl86t.dll", "runtime/tk86t.dll", "runtime/zlib1.dll",
            "runtime/tcl/tcl8.6/init.tcl", "runtime/tcl/tk8.6/tk.tcl", "runtime/Lib/tkinter/__init__.py",
            "runtime/Lib/site-packages/numpy/__init__.py", "runtime/Lib/site-packages/scipy/__init__.py",
            "runtime/Lib/site-packages/shapely/__init__.py", "runtime/Lib/site-packages/contourpy/__init__.py",
            "runtime/Lib/site-packages/PIL/__init__.py", "runtime/Lib/site-packages/resvg_py/__init__.py",
            "app/apparel_vector/__init__.py", "app/apparel_vector/__main__.py", "app/apparel_vector/launcher.py",
            "app/master-design.json"
        };

        internal static ProcessStartInfo CreateStartInfo(string addonDirectory)
        {
            if (String.IsNullOrWhiteSpace(addonDirectory)) throw new ArgumentException("Не найдена папка аддона.", nameof(addonDirectory));
            string tool = Path.Combine(Path.GetFullPath(addonDirectory), "VectorApparelTool");
            var missing = new List<string>();
            foreach (string relative in RequiredFiles)
                if (!File.Exists(Path.Combine(tool, relative.Replace('/', Path.DirectorySeparatorChar)))) missing.Add(relative);
            if (missing.Count != 0)
                throw new InvalidOperationException("Пакет векторного принта неполный: " + missing[0] +
                    (missing.Count > 1 ? " (и ещё " + (missing.Count - 1) + ")" : "") +
                    ". Переустановите Vanya Tools из полного архива установщика.");
            string runtime = Path.Combine(tool, "runtime"), app = Path.Combine(tool, "app");
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(runtime, "pythonw.exe"), Arguments = "-B -X utf8 -m apparel_vector.launcher",
                WorkingDirectory = app, UseShellExecute = false, CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Normal
            };
            info.EnvironmentVariables["PYTHONPATH"] = app;
            info.EnvironmentVariables.Remove("PYTHONHOME");
            info.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"] = "1";
            info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            info.EnvironmentVariables["TCL_LIBRARY"] = Path.Combine(runtime, "tcl", "tcl8.6");
            info.EnvironmentVariables["TK_LIBRARY"] = Path.Combine(runtime, "tcl", "tk8.6");
            return info;
        }

        internal static string SvgPath(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !String.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выберите готовый файл SVG.", nameof(path));
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException("Готовый SVG не найден.", full);
            return full;
        }
    }
}
