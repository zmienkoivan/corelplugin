using System;
using System.IO;
using System.Linq;
using VanyaTools.Native;

internal static class Program
{
    private static int _checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); _checks++; }
    private static void Reject(Action action, string message)
    { try { action(); } catch (ArgumentException) { _checks++; return; } catch (InvalidOperationException) { _checks++; return; } catch (FileNotFoundException) { _checks++; return; } throw new Exception(message); }
    private static int Main()
    {
        string fixture = Path.Combine(Directory.GetCurrentDirectory(), "release", "vlc-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            string addon = Path.Combine(fixture, "Кириллица и пробел & знак", "VanyaToolsNative");
            Directory.CreateDirectory(addon);
            Reject(() => VectorApparelLaunch.CreateStartInfo(null), "Missing addon path accepted");
            Reject(() => VectorApparelLaunch.CreateStartInfo(addon), "Missing portable tool fell back to global Python");
            string tool = Path.Combine(addon, "VectorApparelTool");
            foreach (string relative in VectorApparelLaunch.RequiredFiles)
            { string file = Path.Combine(tool, relative.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(file)); File.WriteAllText(file, "synthetic fixture only"); }
            var command = VectorApparelLaunch.CreateStartInfo(addon);
            Check(command.FileName == Path.Combine(tool, "runtime", "pythonw.exe"), "Executable is not the local portable pythonw");
            Check(command.WorkingDirectory == Path.Combine(tool, "app"), "App working directory was lost");
            Check(command.Arguments == "-B -X utf8 -m apparel_vector.launcher", "Unexpected shell text/user paths in arguments");
            Check(!command.UseShellExecute && command.CreateNoWindow, "Launch must use an argv process without console/shell");
            Check(command.EnvironmentVariables["PYTHONPATH"] == command.WorkingDirectory, "Child module path not local");
            Check(command.EnvironmentVariables["TCL_LIBRARY"] == Path.Combine(tool, "runtime", "tcl", "tcl8.6"), "Tcl path not portable");
            Check(command.EnvironmentVariables["TK_LIBRARY"] == Path.Combine(tool, "runtime", "tcl", "tk8.6"), "Tk path not portable");
            Check(command.EnvironmentVariables["PYTHONHOME"] == null, "Inherited global Python home retained");
            foreach (string component in new[] { "numpy", "scipy", "shapely", "contourpy", "PIL", "resvg_py" })
            {
                string dependency = Path.Combine(tool, "runtime", "Lib", "site-packages", component, "__init__.py");
                File.Delete(dependency);
                Reject(() => VectorApparelLaunch.CreateStartInfo(addon), "Missing dependency accepted: " + component);
                File.WriteAllText(dependency, "synthetic fixture only");
            }
            foreach (string relative in new[] { "runtime/pythonw.exe", "runtime/_tkinter.pyd", "app/apparel_vector/launcher.py", "app/master-design.json" })
            {
                string file = Path.Combine(tool, relative.Replace('/', Path.DirectorySeparatorChar)); File.Delete(file);
                Reject(() => VectorApparelLaunch.CreateStartInfo(addon), "Incomplete tool accepted: " + relative);
                File.WriteAllText(file, "synthetic fixture only");
            }
            string svg = Path.Combine(fixture, "готовая деталь & print.SVG"); File.WriteAllText(svg, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
            Check(VectorApparelLaunch.SvgPath(svg) == Path.GetFullPath(svg), "SVG path not preserved");
            Reject(() => VectorApparelLaunch.SvgPath(Path.ChangeExtension(svg, ".png")), "Non-SVG accepted");
            Reject(() => VectorApparelLaunch.SvgPath(Path.Combine(fixture, "missing.svg")), "Missing SVG accepted");
            Check(!Directory.EnumerateFiles(fixture, "*.log", SearchOption.AllDirectories).Any(), "Command construction produced unexpected process output");
            Console.WriteLine("Vector apparel launch checks passed: " + _checks + ". No WPF, GUI, processes, Corel or COM were created.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            string temp = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "release")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string target = Path.GetFullPath(fixture);
            if (target.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("vlc-", StringComparison.Ordinal) && Directory.Exists(target)) Directory.Delete(target, true);
        }
    }
}
