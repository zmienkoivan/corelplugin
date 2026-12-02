Portable application runtime: Python 3.12.10, Windows x64.

Copy this entire directory as runtime/ next to the application's app/ folder.
The application launcher should use runtime/pythonw.exe. The interpreter reads
only its local standard library, local site-packages, and ../app. User and system
Python installations are not used. No venv, pip, installation, or network access
is needed to run the bundled application.

Tcl/Tk 8.6.15 and zlib1 1.3.1 were copied from the exact same CPython 3.12.10 x64
distribution. Tcl/Tk scripts are bundled under the relative tcl/ directory.
Automatic site/user-site initialization is disabled; the application launcher
sets process-local Tcl/Tk paths when using this runtime.
No registry, PATH, or globally installed Python files are changed.

Pinned application dependencies are recorded in requirements.lock.txt.
Original component licenses remain in LICENSE.txt, licenses/, tcl/ and each
Lib/site-packages/*.dist-info license directory. NumPy/SciPy binary-vendor
license notices are included in those wheel metadata directories.

verify_runtime.py checks imports and headless geometry/SVG rendering. It creates
only a Tcl language interpreter, never a Tk window. This does not claim that
the graphical application has been exercised interactively.

Unit-test trees, caches, and pip-generated console utilities are omitted from
this application runtime. Application library code and binary dependencies are
retained. Do not mix in libraries from another Python architecture/version.
