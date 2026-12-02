# Portable vector tool runtime

`Build-VectorApparelTool.ps1` prepares only a generated tool directory. The default is `addon/VanyaToolsNative/VectorApparelTool`; QA outputs must remain below the repository's `release` directory. Cache files also remain below `release`. Existing source directories, Git metadata and junction/symlink targets are rejected.

The application is copied from an explicit production-module whitelist. Four named DSN helpers are included beside the package. `uv_preview.py`, experimental 3D modules, tests, customer files and example geometry are excluded. The only copied application JSON is the explicitly selected background-only `DesignSource`, saved as `app/master-design.json`. If omitted, the known source path is `scripts/apparel_vector/master-design.json`.

Local reuse:

```powershell
powershell.exe -NoProfile -File scripts/Build-VectorApparelTool.ps1 -RuntimeSource PATH_TO_VERIFIED_RUNTIME -DesignSource PATH_TO_GENERIC_MASTER_JSON
```

Clean CI build:

```powershell
powershell.exe -NoProfile -File scripts/Build-VectorApparelTool.ps1 -Python python -TkPython python -DesignSource PATH_TO_GENERIC_MASTER_JSON
```

The build interpreter and the full-distribution Tk donor must be CPython 3.12.10 x64. In CI, configure that exact version with `actions/setup-python` before building. The clean branch downloads the official embedded Python archive, validates the pinned SHA256, copies matching `_tkinter.pyd`/Tcl/Tk/zlib binaries after hash checks, and copies their matching Tcl scripts and Python `tkinter` package. Dependencies are installed with `pip --isolated --target ... --require-hashes --no-deps --only-binary=:all:`. No global installation, registry or PATH changes are performed.

For an offline clean-build check, `PythonArchive` may point to a local copy of the same official ZIP and `Wheelhouse` to cached pinned wheels. The same archive and wheel hashes remain mandatory. Supplying these files does not enable `RuntimeSource` reuse; extraction and dependency installation are still exercised.

`python312._pth` lists only the local standard library, local site-packages and `../app`. It intentionally omits `import site`, so automatic global/user site initialization stays disabled. `-B` is used during verification and by the launcher. Component licenses and Python provenance records are retained. The generated runtime manifest and SHA256 list describe the actual runtime files.

The builder checks isolated imports, geometry libraries, SVG rendering, Pillow decoding, a headless Tcl interpreter, the production CLI's `--help`, and imports every production/QA module. It never constructs a Tk window or launches CorelDRAW. `Test-VectorApparel.ps1` runs the synthetic DSN, grading, launcher, renderer and source-provenance suites using this isolated interpreter. The installer/runtime check does not claim an interactive GUI test.

Layout:

```text
VectorApparelTool/
  Launch-ApparelVector.bat
  app/
    master-design.json
    apparel_vector/
    dsn_natural_chord.py
    inspect-optitex-dsn.py
    inspect-optitex-dsn-multisize.py
    decode-optitex-dsn-grading.py
  runtime/
    python.exe
    pythonw.exe
    python312._pth
    Lib/site-packages/
    Lib/tkinter/
    tcl/
    licenses/
    runtime-manifest.json
    runtime-check.json
    runtime.sha256
```
