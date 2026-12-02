"""User-operated file launcher; importing this module never creates a window.

CLI execution always uses an argument list and shell=False. All OS opening
actions are confined to explicit GUI button callbacks after a successful build.
"""
from __future__ import annotations

from dataclasses import dataclass
import json
import os
from pathlib import Path
import queue
import re
import subprocess
import sys
import threading

PACKAGE_DIRECTORY = Path(__file__).resolve().parent
METHODS = ("graded", "semantic", "both")
METHOD_LABELS = {"graded": "База → размеры", "semantic": "Каждый размер отдельно", "both": "Оба способа для сравнения"}


def configure_bundled_tcl(python_executable=None, environment=None):
    """Use bundled Tcl/Tk scripts for this process only, before importing Tk."""
    runtime = Path(python_executable or sys.executable).resolve().parent
    target = os.environ if environment is None else environment
    changes = {}
    for key, folder in (("TCL_LIBRARY", "tcl8.6"), ("TK_LIBRARY", "tk8.6")):
        candidate = runtime / "tcl" / folder
        if candidate.is_dir():
            target[key] = str(candidate)
            changes[key] = str(candidate)
    return changes


@dataclass(frozen=True)
class BuildRequest:
    source: str | Path
    output: str | Path
    design: str | Path
    profile: str | Path | None = None
    method: str = "both"
    sizes: str = "all"


def _file(value, label, extensions):
    if value is None or not str(value).strip():
        raise ValueError("Выберите " + label + ".")
    path = Path(value).expanduser().resolve()
    if not path.is_file():
        raise ValueError("Файл не найден: " + str(path))
    if path.suffix.casefold() not in extensions:
        raise ValueError("Неподдерживаемый тип файла: " + str(path))
    return path


def _json_file(value, label):
    path = _file(value, label, (".json",))
    try:
        document = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise ValueError("Не удалось прочитать JSON: " + str(path) + ". " + str(error)) from error
    if not isinstance(document, dict):
        raise ValueError("JSON должен содержать объект: " + str(path))
    return path


def normalise_request(request):
    source = _file(request.source, "лекала DSN или inspection JSON", (".dsn", ".json"))
    if source.suffix.casefold() == ".json":
        _json_file(source, "лекала JSON")
    design = _json_file(request.design, "JSON рисунка")
    profile = _json_file(request.profile, "профиль швов") if request.profile and str(request.profile).strip() else None
    if request.output is None or not str(request.output).strip():
        raise ValueError("Выберите папку результата.")
    output = Path(request.output).expanduser().resolve()
    if output.exists() and not output.is_dir():
        raise ValueError("Путь результата занят файлом: " + str(output))
    if request.method not in METHODS:
        raise ValueError("Выберите способ построения.")
    sizes = str(request.sizes).strip()
    if not sizes:
        raise ValueError("Выберите хотя бы один размер или all.")
    if sizes.casefold() == "all":
        sizes = "all"
    else:
        names = [name.strip() for name in sizes.split(",")]
        if any(not name or any(c in name for c in "\r\n\x00") for name in names) or len(set(names)) != len(names):
            raise ValueError("Размеры задаются неповторяющимися названиями через запятую.")
        sizes = ",".join(names)
    return BuildRequest(source, output, design, profile, request.method, sizes)


def build_command(request, python_executable=None):
    """Validated argv, suitable for Popen(..., shell=False); never shell text."""
    value = normalise_request(request)
    executable = str(python_executable or sys.executable)
    command = [executable, "-B", "-X", "utf8", "-u", "-m", "apparel_vector", "build", "--source", str(value.source),
               "--output", str(value.output), "--method", value.method, "--sizes", value.sizes,
               "--design", str(value.design)]
    if value.profile:
        command.extend(["--profile", str(value.profile)])
    return command


def child_environment(package_directory=None, parent_environment=None):
    """Relocatable module discovery, independent of the current working folder."""
    package = Path(package_directory or PACKAGE_DIRECTORY).resolve()
    environment = dict(os.environ if parent_environment is None else parent_environment)
    previous = environment.get("PYTHONPATH", "")
    environment["PYTHONPATH"] = str(package.parent) + (os.pathsep + previous if previous else "")
    environment["PYTHONIOENCODING"] = "utf-8"
    environment["PYTHONUNBUFFERED"] = "1"
    return environment


def launch_process(command, package_directory=None):
    """Start only the requested CLI child. This helper never opens a GUI."""
    package = Path(package_directory or PACKAGE_DIRECTORY).resolve()
    options = dict(cwd=str(package.parent), env=child_environment(package), shell=False,
                   stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                   text=True, encoding="utf-8", errors="replace", bufsize=1)
    if os.name == "nt":
        options["creationflags"] = subprocess.CREATE_NO_WINDOW
    return subprocess.Popen(list(command), **options)


def discover_sizes(source):
    """Metadata-only discovery for a future user selection, without CAD or UI."""
    path = _file(source, "лекала DSN или inspection JSON", (".dsn", ".json"))
    if path.suffix.casefold() == ".json":
        document = json.loads(path.read_text(encoding="utf-8-sig"))
        values = document.get("sizes", document.get("size_order", []))
        if isinstance(values, dict):
            result = list(values)
        else:
            result = [value["name"] if isinstance(value, dict) else str(value) for value in values]
    else:
        with path.open("rb") as stream:
            raw = stream.read(8 * 1024 * 1024)
        end = raw.find(b"@ End")
        if end < 0:
            raise ValueError("Список размеров DSN не распознан. Можно оставить all и проверить журнал сборки.")
        header = raw[:end].decode("cp1251")
        result = re.findall(r"^-S\s+(\S+)\s+\d+\s*$", header, flags=re.MULTILINE)
    if not result or len(set(result)) != len(result) or not all(isinstance(s, str) and s.strip() for s in result):
        raise ValueError("Однозначный список размеров в файле не найден.")
    return result


def find_control_preview(output):
    """Return a local preview path; discovering it never opens any application."""
    folder = Path(output).resolve()
    if not folder.is_dir():
        return None
    for name in ("control-preview.png", "overview.png", "comparison.png", "build-preview.png"):
        candidate = folder / name
        if candidate.is_file():
            return candidate
    candidates = []
    for path in folder.rglob("*.png"):
        stem = path.stem.casefold()
        rank = next((i for i, word in enumerate(("control", "comparison", "overview", "proof", "preview")) if word in stem), None)
        if rank is not None:
            candidates.append((rank, len(path.parts), str(path).casefold(), path))
    return min(candidates)[-1] if candidates else None


def _open_local_path(path):
    # Called only by the user's explicit Open Folder / Open Preview buttons.
    value = str(Path(path).resolve())
    if os.name == "nt":
        os.startfile(value)
    elif sys.platform == "darwin":
        subprocess.Popen(["open", value], shell=False)
    else:
        subprocess.Popen(["xdg-open", value], shell=False)


class LauncherApp:
    def __init__(self, window):
        import tkinter as tk
        from tkinter import ttk
        from tkinter.scrolledtext import ScrolledText

        self.window, self.tk, self.ttk = window, tk, ttk
        self.messages = queue.Queue()
        self.process = None
        self.running = False
        self.stop_requested = threading.Event()
        self.last_output = None
        self.last_preview = None
        self.size_names = []
        self.settings_file = Path(os.environ.get("LOCALAPPDATA", Path.home() / ".local" / "share")) / "VanyaTools" / "apparel-vector" / "launcher.json"
        settings = {}
        try:
            settings = json.loads(self.settings_file.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            pass
        if not isinstance(settings, dict):
            settings = {}
        default_design = next((p for p in (PACKAGE_DIRECTORY / "master-design.json", PACKAGE_DIRECTORY.parent / "master-design.json",
                                          PACKAGE_DIRECTORY / "presets" / "ural-master.json") if p.is_file()), None)
        self.source = tk.StringVar(value=settings.get("source", ""))
        self.design = tk.StringVar(value=settings.get("design", str(default_design) if default_design else ""))
        self.profile = tk.StringVar(value=settings.get("profile", ""))
        self.output = tk.StringVar(value=settings.get("output", ""))
        initial_method = settings.get("method", "both")
        self.method = tk.StringVar(value=METHOD_LABELS.get(initial_method, METHOD_LABELS["both"]))
        self.sizes = tk.StringVar(value=settings.get("sizes", "all"))
        self.status = tk.StringVar(value="Выберите лекала, рисунок и папку результата.")
        window.title("Векторный принт по лекалам")
        window.geometry("1040x800")
        window.minsize(860, 680)
        window.protocol("WM_DELETE_WINDOW", self.close)
        outer = ttk.Frame(window, padding=14)
        outer.pack(fill="both", expand=True)
        outer.columnconfigure(1, weight=1)
        self.input_controls = []
        self._file_row(outer, 0, "Лекала DSN / inspection JSON", self.source, self.choose_source)
        self._file_row(outer, 1, "Рисунок — master-design JSON", self.design, self.choose_design)
        self._file_row(outer, 2, "Профиль швов JSON (необязательно)", self.profile, self.choose_profile)
        self._file_row(outer, 3, "Папка результата", self.output, self.choose_output)
        preset = ttk.Button(outer, text="Сохранить исходный рисунок Урал…", command=self.save_default_design)
        preset.grid(row=4, column=1, sticky="w", pady=(0, 8))
        self.input_controls.append(preset)
        ttk.Label(outer, text="Способ").grid(row=5, column=0, sticky="w", pady=5)
        method = ttk.Combobox(outer, textvariable=self.method, values=list(METHOD_LABELS.values()), state="readonly")
        method.grid(row=5, column=1, columnspan=2, sticky="ew", pady=5)
        self.method_control = method
        ttk.Label(outer, text="Размеры: all или через запятую").grid(row=6, column=0, sticky="w", pady=5)
        sizes = ttk.Entry(outer, textvariable=self.sizes)
        sizes.grid(row=6, column=1, sticky="ew", pady=5)
        self.input_controls.append(sizes)
        refresh = ttk.Button(outer, text="Прочитать размеры", command=self.refresh_sizes)
        refresh.grid(row=6, column=2, padx=(8, 0))
        self.input_controls.append(refresh)
        selection = ttk.Frame(outer)
        selection.grid(row=7, column=1, columnspan=2, sticky="ew")
        self.size_list = tk.Listbox(selection, selectmode="multiple", height=4, exportselection=False)
        self.size_list.pack(side="left", fill="x", expand=True)
        buttons = ttk.Frame(selection)
        buttons.pack(side="left", padx=(8, 0))
        self.use_sizes_button = ttk.Button(buttons, text="Взять выделенные", command=self.use_selected_sizes)
        self.use_sizes_button.pack(fill="x", pady=2)
        self.all_sizes_button = ttk.Button(buttons, text="Все размеры", command=self.use_all_sizes)
        self.all_sizes_button.pack(fill="x", pady=2)
        self.input_controls.extend([self.use_sizes_button, self.all_sizes_button])
        actions = ttk.Frame(outer)
        actions.grid(row=8, column=0, columnspan=3, sticky="ew", pady=12)
        self.start_button = ttk.Button(actions, text="Создать комплект", command=self.start)
        self.start_button.pack(side="left")
        self.stop_button = ttk.Button(actions, text="Остановить", command=self.stop, state="disabled")
        self.stop_button.pack(side="left", padx=8)
        self.folder_button = ttk.Button(actions, text="Открыть папку результата", command=self.open_output, state="disabled")
        self.folder_button.pack(side="left", padx=8)
        self.preview_button = ttk.Button(actions, text="Открыть контрольное превью", command=self.open_preview, state="disabled")
        self.preview_button.pack(side="left")
        ttk.Label(outer, textvariable=self.status, wraplength=950).grid(row=9, column=0, columnspan=3, sticky="w", pady=(0, 8))
        self.log = ScrolledText(outer, height=18, state="disabled", wrap="word")
        self.log.grid(row=10, column=0, columnspan=3, sticky="nsew")
        outer.rowconfigure(10, weight=1)
        ttk.Label(outer, text="Результат: SVG и контрольные изображения для выбранной модели. Исходные лекала сохраняются.").grid(row=11, column=0, columnspan=3, sticky="w", pady=(8, 0))
        window.after(100, self.drain_messages)

    def _file_row(self, parent, row, label, variable, command):
        self.ttk.Label(parent, text=label).grid(row=row, column=0, sticky="w", padx=(0, 12), pady=5)
        entry = self.ttk.Entry(parent, textvariable=variable)
        entry.grid(row=row, column=1, sticky="ew", pady=5)
        button = self.ttk.Button(parent, text="Выбрать…", command=command)
        button.grid(row=row, column=2, padx=(8, 0), pady=5)
        self.input_controls.extend([entry, button])

    def choose_source(self):
        from tkinter import filedialog
        value = filedialog.askopenfilename(parent=self.window, title="Лекала", filetypes=[("DSN / inspection JSON", "*.dsn *.DSN *.json"), ("Все файлы", "*.*")])
        if value:
            self.source.set(value)
            self.refresh_sizes()

    def choose_design(self):
        self._choose_json(self.design, "Рисунок")

    def choose_profile(self):
        self._choose_json(self.profile, "Профиль швов")

    def _choose_json(self, variable, title):
        from tkinter import filedialog
        value = filedialog.askopenfilename(parent=self.window, title=title, filetypes=[("JSON", "*.json")])
        if value:
            variable.set(value)

    def choose_output(self):
        from tkinter import filedialog
        value = filedialog.askdirectory(parent=self.window, title="Папка результата", mustexist=False)
        if value:
            self.output.set(value)

    def save_default_design(self):
        from tkinter import filedialog, messagebox
        value = filedialog.asksaveasfilename(parent=self.window, title="Сохранить рисунок", initialfile="master-design.json", defaultextension=".json", filetypes=[("JSON", "*.json")])
        if value:
            try:
                from .design import save_design
                save_design(value)
                self.design.set(value)
            except Exception as error:
                messagebox.showerror("Рисунок", str(error), parent=self.window)

    def refresh_sizes(self):
        from tkinter import messagebox
        try:
            self.size_names = discover_sizes(self.source.get())
        except (ValueError, OSError, UnicodeError, json.JSONDecodeError) as error:
            messagebox.showerror("Размеры", str(error), parent=self.window)
            return
        self.size_list.delete(0, "end")
        for size in self.size_names:
            self.size_list.insert("end", size)
        selected = set(self.sizes.get().split(","))
        for index, name in enumerate(self.size_names):
            if self.sizes.get() == "all" or name in selected:
                self.size_list.selection_set(index)
        self.status.set("Размеры в источнике: " + ", ".join(self.size_names))

    def use_selected_sizes(self):
        values = [self.size_names[index] for index in self.size_list.curselection()]
        self.sizes.set(",".join(values))

    def use_all_sizes(self):
        self.sizes.set("all")
        self.size_list.selection_set(0, "end")

    def append_log(self, text):
        self.log.configure(state="normal")
        self.log.insert("end", text if text.endswith("\n") else text + "\n")
        self.log.see("end")
        self.log.configure(state="disabled")

    def _set_running(self, value):
        self.running = value
        for control in self.input_controls:
            control.configure(state="disabled" if value else "normal")
        self.method_control.configure(state="disabled" if value else "readonly")
        self.size_list.configure(state="disabled" if value else "normal")
        self.start_button.configure(state="disabled" if value else "normal")
        self.stop_button.configure(state="normal" if value else "disabled")

    def start(self):
        from tkinter import messagebox
        if self.running:
            return
        method = next((key for key, label in METHOD_LABELS.items() if label == self.method.get()), "both")
        request = BuildRequest(self.source.get(), self.output.get(), self.design.get(), self.profile.get() or None, method, self.sizes.get())
        try:
            request = normalise_request(request)
            command = build_command(request)
        except (ValueError, OSError) as error:
            messagebox.showerror("Проверьте файлы", str(error), parent=self.window)
            return
        self.last_output = request.output
        self.last_preview = None
        self.folder_button.configure(state="disabled")
        self.preview_button.configure(state="disabled")
        self._set_running(True)
        self.stop_requested.clear()
        self.status.set("Создаётся комплект. Ход работы показан в журнале.")
        self.append_log("\nЗапуск: " + subprocess.list2cmdline(command))
        try:
            self.settings_file.parent.mkdir(parents=True, exist_ok=True)
            self.settings_file.write_text(json.dumps({key: str(getattr(request, key) or "") for key in ("source", "output", "design", "profile", "method", "sizes")}, ensure_ascii=False, indent=2), encoding="utf-8")
        except OSError as error:
            self.append_log("Не удалось запомнить параметры: " + str(error))
        threading.Thread(target=self.worker, args=(command,), daemon=True).start()

    def worker(self, command):
        try:
            if self.stop_requested.is_set():
                self.messages.put(("finished", -2))
                return
            self.process = launch_process(command)
            if self.stop_requested.is_set():
                self.process.terminate()
            with self.process.stdout:
                for line in self.process.stdout:
                    self.messages.put(("log", line))
            code = self.process.wait()
        except Exception as error:
            self.messages.put(("log", "Не удалось запустить сборку: " + str(error)))
            code = -1
        self.messages.put(("finished", code))

    def drain_messages(self):
        try:
            while True:
                kind, value = self.messages.get_nowait()
                if kind == "log":
                    self.append_log(value)
                else:
                    self.process = None
                    self._set_running(False)
                    if value == 0:
                        self.status.set("Комплект готов. Откройте папку результата и контрольное превью.")
                        if self.last_output and self.last_output.is_dir():
                            self.folder_button.configure(state="normal")
                            self.last_preview = find_control_preview(self.last_output)
                            self.preview_button.configure(state="normal" if self.last_preview else "disabled")
                    else:
                        self.status.set("Сборка остановлена или завершилась с ошибкой. Подробности — в журнале; исходные файлы сохранены.")
        except queue.Empty:
            pass
        self.window.after(100, self.drain_messages)

    def stop(self):
        self.stop_requested.set()
        if self.process is not None and self.process.poll() is None:
            self.process.terminate()
            self.status.set("Остановка сборки…")

    def open_output(self):
        if not self.running and self.last_output and self.last_output.is_dir():
            _open_local_path(self.last_output)

    def open_preview(self):
        if not self.running and self.last_preview and self.last_preview.is_file():
            _open_local_path(self.last_preview)

    def close(self):
        from tkinter import messagebox
        if self.running:
            if not messagebox.askyesno("Закрыть", "Остановить текущую сборку и закрыть окно?", parent=self.window):
                return
            self.stop()
        self.window.destroy()


def main():
    # The only Tk() call in this module: explicitly running the launcher.
    configure_bundled_tcl()
    import tkinter as tk
    window = tk.Tk()
    LauncherApp(window)
    window.mainloop()


if __name__ == "__main__":
    main()
