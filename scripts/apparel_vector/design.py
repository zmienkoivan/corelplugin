"""Reusable vector-print art direction, without names, flags, numbers or logos.

u is periodic circumference (front centre0, back centre0.5); v is garment
height from hem0 to shoulder1. Values and colours are shared by every piece.
"""
import copy
import json
import math
import re
from pathlib import Path
import numpy as np

DEFAULT = {
    "schema": "apparel-master-design/v1", "name": "Топографический фон · синий и зелёный",
    "centre_u": .75, "centre_v": .87, "horizontal_radius": .30, "vertical_radius": .73,
    "wave_amplitude": .045, "body_curl": .45, "hem_depth": .8,
    "contour_min": -1.32, "contour_max": .94, "contour_step": .115,
    "line_width_mm": .95, "accent_width_mm": 1.15, "camera_ring_mm": 4.0,
    "normal_band_mm": 14.0, "transition_band_mm": 20.0,
    "background_bands": 160,
    "palette": [[-1.6,"#003488"],[-.9,"#0052a7"],[-.3,"#008fca"],[.28,"#00b3d6"],[.52,"#43c965"],[1.05,"#77d836"]],
    "line_colors": ["#b0faff", "#eaffff", "#dcf900", "#63e8f4", "#e8ffff", "#7ceef5"],
    "trim_color": "#e8f500", "cuff_band_mm": 20.0,
    "overlays": [],
}


def load_design(path=None):
    value = copy.deepcopy(DEFAULT)
    if path:
        value.update(json.loads(Path(path).read_text(encoding="utf-8-sig")))
    if value.get("schema") != DEFAULT["schema"] or value.get("overlays"):
        raise ValueError("Unsupported design schema or overlays: this master contains the background only")
    if not 0 < float(value["line_width_mm"]) <= 5 or float(value["camera_ring_mm"]) != 4:
        raise ValueError("Line width must be physical mm and camera ring must be the agreed4mm")
    limits={'centre_u':(-2,2),'centre_v':(-.5,2),'horizontal_radius':(.05,2),'vertical_radius':(.05,2),
            'wave_amplitude':(0,.3),'body_curl':(0,1.5),'hem_depth':(0,2),'green_lobe_strength':(0,1),
            'shoulder_peak_separation':(0,.5),'normal_band_mm':(3,30),'transition_band_mm':(5,80),
            'cuff_band_mm':(0,50),'line_width_mm':(.2,5),'accent_width_mm':(.2,5),
            'contour_min':(-3,1),'contour_max':(-1,2),'contour_step':(.04,.5)}
    for key,(low,high) in limits.items():
        if key not in value:continue
        number=float(value[key])
        if not math.isfinite(number) or not low<=number<=high:raise ValueError('Invalid design parameter: '+key)
    if not isinstance(value['background_bands'],int) or not 32<=value['background_bands']<=256:
        raise ValueError('Background vector-band budget must be32..256')
    if not value['contour_min']<value['contour_max'] or (value['contour_max']-value['contour_min'])/value['contour_step']>100:
        raise ValueError('Invalid contour-level budget')
    colors=[stop[1] for stop in value['palette']]+list(value['line_colors'])+[value['trim_color']]
    if not 2<=len(value['palette'])<=32 or not 2<=len(value['line_colors'])<=16 or any(re.fullmatch(r'#[0-9a-fA-F]{6}',c) is None for c in colors):
        raise ValueError('Use finite RGB colour palettes in#RRGGBB format')
    stops=[float(stop[0]) for stop in value['palette']]
    if not all(math.isfinite(x) for x in stops) or any(b<=a for a,b in zip(stops,stops[1:])):
        raise ValueError('Palette positions must be finite and strictly increasing')
    return value


def potential(u, v, config=None):
    """Smooth periodic scalar field; its level lines form the vector artwork."""
    c = config or DEFAULT
    u, v = np.broadcast_arrays(np.asarray(u, dtype=float), np.asarray(v, dtype=float))
    delta = u - c["centre_u"]
    dx = np.sin(np.pi * delta) / np.pi
    centre_v = c["centre_v"] + .045 * np.sin(2 * np.pi * delta)
    radius = np.sqrt((dx / c["horizontal_radius"]) ** 2 + ((v - centre_v) / c["vertical_radius"]) ** 2 + .0012)
    separation=c.get('shoulder_peak_separation',0.)
    if separation:
        peaks=[]
        for centre in (c['centre_u']-separation/2,c['centre_u']+separation/2):
            delta2=u-centre;dx2=np.sin(np.pi*delta2)/np.pi
            peaks.append(np.sqrt((dx2/c['horizontal_radius'])**2+((v-c['centre_v'])/c['vertical_radius'])**2+.0012))
        minimum=np.minimum(*peaks)
        radius=minimum-.07*np.log(np.exp(-(peaks[0]-minimum)/.07)+np.exp(-(peaks[1]-minimum)/.07))
    wave = c["wave_amplitude"] * np.sin(6 * np.pi * u + 5.2 * v) * (.25 + .75 * np.clip(v, 0, 1))
    field=1 - radius - c["hem_depth"] * (1 - v) ** 2 + c["body_curl"] * (1-v) * np.cos(4*np.pi*u) + wave
    strength=c.get('green_lobe_strength',0.)
    for centre in (.65,.85):
        horizontal=np.sin(np.pi*(u-centre))/np.pi
        field+=strength*np.exp(-(horizontal/.075)**2-((v-.52)/.16)**2)
    return field


def _hex_rgb(value):
    return np.array([int(value[i:i + 2], 16) for i in (1, 3, 5)], dtype=float)


def rgb(value, config=None):
    c = config or DEFAULT
    value = np.asarray(value, dtype=float)
    stops = sorted(c["palette"], key=lambda stop: stop[0])
    x = np.array([p[0] for p in stops]); colors = np.array([_hex_rgb(p[1]) for p in stops])
    return np.stack([np.interp(value, x, colors[:, axis]) for axis in range(3)], axis=-1)


def color(value, config=None):
    return "#" + "".join(f"{int(np.clip(round(channel),0,255)):02x}" for channel in rgb(value, config))


def contour_levels(config=None):
    c = config or DEFAULT
    values=np.arange(c["contour_min"], c["contour_max"] + c["contour_step"] * .1, c["contour_step"]).tolist()
    if values[-1]<c['contour_max']-1e-8:values.append(c['contour_max'])
    return values


def line_style(index, config=None):
    c = config or DEFAULT
    colors = c["line_colors"]
    chosen='#dcf900' if index==len(contour_levels(c))-1 else colors[index%len(colors)]
    return {"color": chosen,
            "width_mm": c["accent_width_mm"] if chosen == "#dcf900" else c["line_width_mm"]}


def piece_uv(role, xy, stitch_bounds):
    """Semantic initial composition; seam-conditioned fields refine this map."""
    xy = np.asarray(xy, dtype=float)
    left, top, right, bottom = stitch_bounds
    x = (xy[..., 0] - left) / max(right - left, 1e-8)
    y = (xy[..., 1] - top) / max(bottom - top, 1e-8)
    if role == "front":
        return -.25 + .5 * x, 1 - y
    if role == "back":
        return .25 + .5 * x, 1 - y
    centre = .75 if role == "sleeve_right" else .25
    return centre + .15 * np.sin(2 * np.pi * x), .97 - .29 * y


def piece_potential(role, xy, stitch_bounds, config=None):
    return potential(*piece_uv(role, xy, stitch_bounds), config)


def save_design(path, config=None):
    Path(path).write_text(json.dumps(config or DEFAULT, ensure_ascii=False, indent=2), encoding="utf-8")
