"""Render the actual final SVG to PNG without opening an application."""
from pathlib import Path
import sys


def svg_to_png(source,destination,width=1100):
    try:
        import resvg_py
    except ModuleNotFoundError:
        # Development and portable-package locations, never system install.
        candidates=[Path(__file__).parents[1]/'_vendor',Path(__file__).parents[2]/'release'/'vector-runtime']
        for path in candidates:
            if path.exists():sys.path.insert(0,str(path))
        import resvg_py
    png=resvg_py.svg_to_bytes(svg_path=str(Path(source).resolve()),width=width,dpi=96,background='#ffffff',skip_system_fonts=True)
    Path(destination).write_bytes(png)
    return Path(destination)
