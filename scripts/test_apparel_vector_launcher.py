"""Headless launcher tests: no Tk window, OS opener, real build or CAD session."""
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

from apparel_vector.launcher import (BuildRequest, build_command, child_environment,
                                    discover_sizes, find_control_preview, launch_process,configure_bundled_tcl)


class LauncherChecks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name) / "Пример с пробелами & literal"
        self.root.mkdir()
        self.source = self.root / "лекала & sizes.dsn"
        self.source.write_bytes(b"\x0b\r\n@ Begin\0\r\n-S XS 1\r\n-S 2XL 1\r\n@ End")
        self.design = self.root / "master & design.json"
        self.design.write_text(json.dumps({"schema": "synthetic-design/v1"}), encoding="utf-8")
        self.profile = self.root / "профиль & seams.json"
        self.profile.write_text("{}", encoding="utf-8")
        self.output = self.root / "result & output"

    def test_command_preserves_spaces_ampersands_and_unicode_as_one_argument(self):
        request = BuildRequest(self.source, self.output, self.design, self.profile, "both", "XS, 2XL")
        command = build_command(request, python_executable="C:/runtime with spaces/python.exe")
        self.assertEqual(command[:8], ["C:/runtime with spaces/python.exe", "-B", "-X", "utf8", "-u", "-m", "apparel_vector", "build"])
        for flag, value in [("--source", self.source), ("--design", self.design), ("--profile", self.profile), ("--output", self.output)]:
            self.assertEqual(command[command.index(flag)+1], str(value.resolve()))
        self.assertEqual(command[command.index("--sizes")+1], "XS,2XL")
        self.assertNotIn("&&", command)
        self.assertFalse(self.output.exists(), "Command construction must not create output folders")

    def test_optional_profile_is_omitted_and_all_sizes_supported(self):
        command = build_command(BuildRequest(self.source, self.output, self.design, method="semantic", sizes="ALL"))
        self.assertNotIn("--profile", command)
        self.assertEqual(command[command.index("--sizes")+1], "all")

    def test_missing_source_and_design_rejected_before_process_launch(self):
        for request in [BuildRequest("", self.output, self.design),
                        BuildRequest(self.root/"missing.dsn", self.output, self.design),
                        BuildRequest(self.source, self.output, self.root/"missing.json")]:
            with self.subTest(request=request), mock.patch("subprocess.Popen") as popen:
                with self.assertRaises(ValueError):
                    build_command(request)
                popen.assert_not_called()

    def test_invalid_json_method_output_and_duplicate_sizes_rejected(self):
        broken = self.root / "broken.json"
        broken.write_text("not JSON", encoding="utf-8")
        occupied = self.root / "output-file"
        occupied.write_text("keep", encoding="utf-8")
        for request in [BuildRequest(self.source, self.output, broken),
                        BuildRequest(self.source, occupied, self.design),
                        BuildRequest(self.source, self.output, self.design, method="unknown"),
                        BuildRequest(self.source, self.output, self.design, sizes="XS,XS"),
                        BuildRequest(self.source, self.output, self.design, sizes="")]:
            with self.subTest(request=request), self.assertRaises(ValueError):
                build_command(request)
        self.assertEqual(occupied.read_text(encoding="utf-8"), "keep")

    def test_discover_dsn_and_json_sizes_is_read_only(self):
        before = self.source.read_bytes()
        self.assertEqual(discover_sizes(self.source), ["XS", "2XL"])
        inspection = self.root / "inspection.json"
        inspection.write_text(json.dumps({"sizes": [{"name": "M"}, {"name": "L"}]}), encoding="utf-8")
        self.assertEqual(discover_sizes(inspection), ["M", "L"])
        self.assertEqual(self.source.read_bytes(), before)

    def test_relocated_package_env_preserves_parent_environment(self):
        package = self.root / "relocated & package" / "apparel_vector"
        original = {"PYTHONPATH": "existing-library", "KEEP": "value"}
        value = child_environment(package, original)
        self.assertEqual(value["PYTHONPATH"], str(package.parent.resolve()) + os.pathsep + "existing-library")
        self.assertEqual(value["KEEP"], "value")
        self.assertEqual(original, {"PYTHONPATH": "existing-library", "KEEP": "value"})

    def test_process_uses_argument_list_no_shell_and_redirected_logs(self):
        command = build_command(BuildRequest(self.source, self.output, self.design))
        package = self.root / "relocated" / "apparel_vector"
        with mock.patch("subprocess.Popen") as popen:
            launch_process(command, package)
        args, keywords = popen.call_args
        self.assertEqual(args[0], command)
        self.assertIs(keywords["shell"], False)
        self.assertEqual(keywords["cwd"], str(package.parent.resolve()))
        self.assertEqual(keywords["encoding"], "utf-8")
        self.assertIn(str(package.parent.resolve()), keywords["env"]["PYTHONPATH"])

    def test_preview_discovery_never_opens_application(self):
        self.output.mkdir()
        nested = self.output / "semantic" / "M"
        nested.mkdir(parents=True)
        preview = nested / "control-preview.png"
        preview.write_bytes(b"synthetic-only")
        with mock.patch("subprocess.Popen") as popen:
            self.assertEqual(find_control_preview(self.output), preview.resolve())
            self.assertIsNone(find_control_preview(self.root/"absent"))
            popen.assert_not_called()

    def test_import_did_not_load_tkinter_or_create_a_window(self):
        self.assertNotIn("tkinter", sys.modules)

    def test_bundled_tcl_overrides_process_local_environment_only_when_present(self):
        runtime = self.root / "runtime"
        (runtime / "tcl" / "tcl8.6").mkdir(parents=True)
        (runtime / "tcl" / "tk8.6").mkdir(parents=True)
        environment = {"TCL_LIBRARY": "foreign", "TK_LIBRARY": "foreign", "KEEP": "same"}
        changes = configure_bundled_tcl(runtime / "pythonw.exe", environment)
        self.assertEqual(environment["TCL_LIBRARY"], str(runtime.resolve() / "tcl" / "tcl8.6"))
        self.assertEqual(environment["TK_LIBRARY"], str(runtime.resolve() / "tcl" / "tk8.6"))
        self.assertEqual(environment["KEEP"], "same")
        self.assertEqual(len(changes), 2)
        self.assertEqual(configure_bundled_tcl(self.root / "other" / "python.exe", environment), {})


if __name__ == "__main__":
    unittest.main()
