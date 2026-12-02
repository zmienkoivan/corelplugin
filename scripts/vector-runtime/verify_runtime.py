"""Headless runtime verification. This script never creates a Tk window."""
import argparse
import importlib.metadata
import io
import json
from pathlib import Path
import sys

import numpy as np
import scipy
from scipy.spatial import Delaunay
import shapely
from shapely.geometry import Polygon
import contourpy
import PIL
from PIL import Image, ImageTk
import resvg_py
import tkinter
import tkinter.filedialog
import tkinter.messagebox


def verify():
    runtime = Path(sys.executable).resolve().parent
    assert Path(sys.prefix).resolve() == runtime
    assert sys.flags.isolated == 1 and sys.flags.no_site == 1
    for module in (np, scipy, shapely, contourpy, PIL, resvg_py, tkinter):
        assert Path(module.__file__).resolve().is_relative_to(runtime), module.__name__
    for entry in sys.path:
        assert Path(entry).resolve().is_relative_to(runtime) or Path(entry).resolve() == runtime.parent / 'app'
    assert abs(float(np.linalg.det([[2., 1.], [1., 2.]])) - 3) < 1e-12
    mesh = Delaunay([[0., 0.], [10., 0.], [10., 10.], [0., 10.]])
    assert mesh.find_simplex([[5., 5.]])[0] >= 0
    assert abs(Polygon([[0, 0], [10, 0], [10, 10], [0, 10]]).buffer(1).area - 143.1365484905459) < 1e-8
    x, y = np.meshgrid(np.linspace(-1, 1, 9), np.linspace(-1, 1, 9))
    generator = contourpy.contour_generator(x=x, y=y, z=x*x+y*y)
    assert len(generator.lines(0.5)) > 0
    png = resvg_py.svg_to_bytes(svg_string='<svg xmlns="http://www.w3.org/2000/svg" width="32" height="24"><rect width="32" height="24" fill="#127ab3"/></svg>', skip_system_fonts=True)
    image = Image.open(io.BytesIO(png))
    assert image.size == (32, 24) and image.convert('RGB').getpixel((16, 12)) == (18, 122, 179)
    # Tcl creates a language interpreter only. The Tk GUI package is neither
    # required nor loaded; no Tk()/Toplevel()/PhotoImage() is instantiated.
    import os
    os.environ['TCL_LIBRARY'] = str(runtime / 'tcl' / 'tcl8.6')
    os.environ['TK_LIBRARY'] = str(runtime / 'tcl' / 'tk8.6')
    interpreter = tkinter.Tcl()
    assert interpreter.eval('info exists tk_version') == '0'
    assert Path(interpreter.eval('info library')).resolve().is_relative_to(runtime)
    result = {
        'passed': True, 'python': sys.version.split()[0], 'isolated': bool(sys.flags.isolated),
        'runtime': str(runtime), 'tkWindowCreated': False, 'tclVersion': interpreter.eval('info patchlevel'),
        'dependencies': {name: importlib.metadata.version(name) for name in ('numpy', 'scipy', 'shapely', 'contourpy', 'Pillow', 'resvg_py')},
        'checks': ['isolated imports', 'numpy linear algebra', 'scipy triangulation', 'GEOS polygon buffer', 'vector contour extraction', 'resvg PNG pixel', 'Pillow decoder', 'headless Tcl', 'Tk/ImageTk module imports'],
    }
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--report', type=Path)
    options = parser.parse_args()
    result = verify()
    content = json.dumps(result, indent=2)
    if options.report:
        options.report.write_text(content, encoding='utf-8')
    if sys.stdout is not None:
        print(content)
