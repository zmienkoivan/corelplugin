"""Pattern-derived local-mm geometry and inferred anatomical sewing graphs.

Only two observed, structurally validated shirt topologies have default profiles.
Profiles contain semantic vertex indices, never customer coordinates. Source
geometry is retained verbatim in provenance and transformed without scaling.
An unknown topology requires an explicit override profile; it is not guessed.
"""
from __future__ import annotations

import argparse
import copy
import functools
import hashlib
import importlib.util
import json
import math
from pathlib import Path

_SPEC = importlib.util.spec_from_file_location("apparel_source_cubics", Path(__file__).parents[1] / "dsn_natural_chord.py")
_CURVES = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(_CURVES)

SCHEMA = "apparel-pattern-family/v1"
ROLES = ("front", "back", "sleeve_left", "sleeve_right", "neckband")

# Each side is named anatomically. In a front view the wearer's left is on
# the drawing's right; a back view has the opposite screen convention.
PROFILES = {
    "set_in_38_40_22": {
        "id": "set_in_38_40_22", "label": "Observed set-in sleeve topology",
        "signature": {"front": [38, 60], "back": [40, 54], "sleeve": [22, 33], "neckband": [10, 10]},
        "notch_vertices": {"front": [5,15,16,32,33], "back": [9,24,31], "sleeve": [4,8,12,13], "neckband": [2,3,4,7,8,9]},
        "front": {"left": [12,10,20,23,15,16], "right": [36,0,28,25,33,32], "neck": [0,10,1], "hem": [23,25,1], "neck_center": 5, "hem_center": 24},
        "back": {"left": [12,14,4,1,9], "right": [28,26,36,39,31], "neck": [14,26,1], "hem": [39,1,1], "neck_center": 20, "hem_center": 0, "neckband_join": 24},
        "directions": {"front_left": [1,-1,1], "front_right": [-1,1,-1], "back_left": [-1,1,-1], "back_right": [1,-1,1]},
        "neckband": {"end_a": [0,1,1], "end_b": [6,5,-1], "long_a": [1,5,1], "long_b": [0,6,-1]},
        "sleeve": {"apex": 8, "front_underarm": 16, "back_underarm": 0, "front_hem": 18, "back_hem": 20, "hem_center": 19,
                   "front_notches": [12,13], "back_notches": [4], "front_cap_direction": 1, "back_cap_direction": -1,
                   "front_under_direction": 1, "back_under_direction": -1, "hem": [18,20,1]},
    },
    "drop_shoulder_42_42_11": {
        "id": "drop_shoulder_42_42_11", "label": "Observed dropped-shoulder sleeve topology",
        "signature": {"front": [42,60], "back": [42,55], "sleeve": [11,20], "neckband": [10,10]},
        "notch_vertices": {"front": [5,6,22,23,35], "back": [4,11,31], "sleeve": [2,3,4,5], "neckband": [2,3,4,7,8,9]},
        "front": {"left": [2,0,9,13,5,6], "right": [26,28,19,15,23,22], "neck": [28,0,1], "hem": [13,15,1], "neck_center": 35, "hem_center": 14},
        "back": {"left": [34,36,26,22,31], "right": [8,6,16,20,11], "neck": [36,6,1], "hem": [20,22,1], "neck_center": 0, "hem_center": 21, "neckband_join": 4},
        "directions": {"front_left": [1,-1,1], "front_right": [-1,1,-1], "back_left": [-1,1,-1], "back_right": [1,-1,1]},
        "neckband": {"end_a": [0,1,1], "end_b": [6,5,-1], "long_a": [1,5,1], "long_b": [0,6,-1]},
        "sleeve": {"apex": 3, "front_underarm": 7, "back_underarm": 0, "front_hem": 8, "back_hem": 10, "hem_center": 9,
                   "front_notches": [4,5], "back_notches": [2], "front_cap_direction": 1, "back_cap_direction": -1,
                   "front_under_direction": 1, "back_under_direction": -1, "hem": [8,10,1]},
    },
}


def cubic_point(segment, t):
    u = 1-t
    return [u*u*u*segment["start"][i] + 3*u*u*t*segment["control1"][i] +
            3*u*t*t*segment["control2"][i] + t*t*t*segment["end"][i] for i in (0,1)]


def cubic_tangent(segment, t):
    u = 1-t
    tangent = [3*u*u*(segment["control1"][i]-segment["start"][i]) +
               6*u*t*(segment["control2"][i]-segment["control1"][i]) +
               3*t*t*(segment["end"][i]-segment["control2"][i]) for i in (0,1)]
    length = math.hypot(*tangent)
    if length < 1e-10:
        tangent = [segment["end"][i]-segment["start"][i] for i in (0,1)]
        length = math.hypot(*tangent)
    if length < 1e-10:
        raise ValueError("Degenerate source cubic tangent")
    return [v/length for v in tangent]


def cubic_length(segment):
    return _CURVES.bezier_metrics([segment])["perimeterCm"]*10


def _reverse(segment):
    value = copy.deepcopy(segment)
    value.update(start=segment["end"], control1=segment["control2"], control2=segment["control1"], end=segment["start"])
    return value


@functools.lru_cache(maxsize=4096)
def _arc_table(controls):
    segment = dict(zip(("start","control1","control2","end"), [list(controls[i:i+2]) for i in range(0,8,2)]))
    points = [cubic_point(segment, i/256) for i in range(257)]
    lengths = [0.0]
    for a,b in zip(points,points[1:]):
        lengths.append(lengths[-1]+math.dist(a,b))
    return tuple(lengths)


def sample_path(path, fraction):
    """Return local-mm point, tangent and anatomical inward normal along a path.

    Fraction is arc length along THIS side. Paired correspondence must use the
    seam's knots; unequal lengths are never silently equated geometrically.
    """
    import bisect
    distance = min(1,max(0,float(fraction)))*path["length_mm"]
    step = next((s for s in path["segments"] if distance <= s["start_length_mm"]+s["length_mm"]+1e-9),path["segments"][-1])
    local = min(step["length_mm"],max(0,distance-step["start_length_mm"]))
    segment = step["bezier"]
    controls = tuple(v for key in ("start","control1","control2","end") for v in segment[key])
    table = _arc_table(controls)
    target = local/step["length_mm"]*table[-1]
    index = min(256,max(1,bisect.bisect_left(table,target)))
    span = table[index]-table[index-1]
    t = ((index-1)+(target-table[index-1])/span)/256 if span else index/256
    tangent = cubic_tangent(segment,t)
    sign = path["contour_orientation"]*path["direction"]
    return dict(point=cubic_point(segment,t), tangent=tangent,
                inward=[-tangent[1]*sign,tangent[0]*sign], length_mm=distance,
                source_start_index=step["source_start_index"], t=t,source_t=1-t if step["reverse"] else t)


def paired_fraction(seam, fraction, from_side="a"):
    """Monotone knot-to-knot correspondence, with explicit ease on intervals."""
    if from_side not in ("a","b"):
        raise ValueError("from_side must be a or b")
    other = "b" if from_side == "a" else "a"
    key, target = from_side+"_fraction", other+"_fraction"
    value = min(1,max(0,float(fraction)))
    knots = seam["knots"]
    for lo,hi in zip(knots,knots[1:]):
        if value <= hi[key]+1e-12:
            return lo[target]+(value-lo[key])/(hi[key]-lo[key])*(hi[target]-lo[target])
    return 1.0


def _semantic_role(name, overrides):
    if name in overrides:
        return overrides[name]
    normalized = name.casefold().replace("_"," ").strip()
    for prefix,role in (("перед","front"),("front","front"),("спинка","back"),("back","back"),
                        ("рукав","sleeve"),("sleeve","sleeve"),("планка","neckband"),("neckband","neckband")):
        if normalized.startswith(prefix):
            return role
    if normalized.startswith(("квадрат","square","calibration")):
        return "calibration"
    raise ValueError("Unknown garment role; provide role_map override: "+name)


def _contour(record, all_marks, transform):
    def place(point):
        return [sum(transform[axis][i]*point[i] for i in (0,1))+transform[axis][2] for axis in (0,1)]
    source_segments = record.get("spline",{}).get("segments")
    if not source_segments:
        raise ValueError("Inspection must contain audited cubic source segments")
    points = [place(p["xyMm"]) for p in record["points"]]
    segments = []
    for original in source_segments:
        value = copy.deepcopy(original)
        for key in ("start","control1","control2","end"):
            value[key] = place(original[key])
        value["length_mm"] = cubic_length(value)
        segments.append(value)
    if sorted(s["sourceStartIndex"] for s in segments) != list(range(len(points))):
        raise ValueError("Cubic contour does not cover every source vertex exactly once")
    area = sum(a[0]*b[1]-b[0]*a[1] for a,b in zip(points,points[1:]+points[:1]))/2
    if abs(area)<1:
        raise ValueError("Degenerate source contour")
    occurrences = {}
    marks = []
    for original in sorted((m for m in all_marks if m["contourRecordOffset"]==record["offset"]),key=lambda m:m["offset"]):
        index = original["contourVertexIndex"]
        occurrence = occurrences.get(index,0); occurrences[index]=occurrence+1
        if not 0 <= index < len(points):
            raise ValueError("Notch refers to a missing source vertex")
        marks.append(dict(baseMm=place(original["baseMm"]),tipMm=place(original["tipMm"]),
                          contourVertexIndex=index,occurrence=occurrence,source_index=len(marks),
                          stable_key=f"v{index}:{occurrence}",source_notch_offset=original["offset"],
                          source_contour_offset=record["offset"],source=copy.deepcopy(original)))
    return dict(points=points,segments=segments,notches=marks,vertex_flags=[p["flags"][:] for p in record["points"]],
                source_vertex_ids=[p.get("pointId") for p in record["points"]],source_record_offset=record["offset"],
                source_world_points=[p["xyMm"][:] for p in record["points"]],
                source_world_segments=copy.deepcopy(source_segments),orientation=1 if area>0 else -1,
                length_mm=sum(s["length_mm"] for s in segments),source_name=record["name"])


def _piece(pattern, role, size, model_id, all_marks, mirror=False):
    bounds = pattern["outer"]["spline"]["boundsMm"]
    left,bottom,right,top = bounds
    matrix = [[-1.0,0.0,right],[0.0,-1.0,top]] if mirror else [[1.0,0.0,-left],[0.0,-1.0,top]]
    return dict(role=role,size=size,model_id=model_id,quantity=1,
                source_quantity=pattern["quantity"],source_name=pattern["name"],
                mirrored_anatomical_instance=mirror,source_transform=matrix,
                source_transform_description="World-mm to local cut-bounds XY-down; translation/reflection only, no scaling",
                cut=_contour(pattern["outer"],all_marks,matrix),stitch=_contour(pattern["inner"],all_marks,matrix),
                width_mm=right-left,height_mm=top-bottom,landmarks={},free_edges={})


def make_path(piece, start, end, direction, label=None):
    """A directed anatomical arc on the original stitch contour."""
    contour = piece["stitch"]
    count = len(contour["points"])
    if direction not in (-1,1) or not 0 <= start < count or not 0 <= end < count or start==end:
        raise ValueError("Invalid semantic path endpoints")
    source = {s["sourceStartIndex"]:s for s in contour["segments"]}
    current,length,steps,vertices = start,0.0,[],[start]
    while current != end:
        index = current if direction == 1 else (current-1)%count
        original = source[index]
        bezier = copy.deepcopy(original) if direction==1 else _reverse(original)
        steps.append(dict(source_start_index=index,source_end_index=original["sourceEndIndex"],
                          reverse=direction==-1,reverseBezier=direction==-1,start_length_mm=length,
                          length_mm=original["length_mm"],bezier=bezier))
        length += original["length_mm"]
        current = (current+direction)%count
        vertices.append(current)
        if len(steps)>count:
            raise ValueError("Semantic arc failed to reach its endpoint")
    return dict(piece=piece["role"],surface="stitch",start_vertex=start,end_vertex=end,direction=direction,
                length_mm=length,segments=steps,vertex_indices=vertices,label=label,
                source_record_offset=contour["source_record_offset"],contour_orientation=contour["orientation"])


def _landmark(piece, label, index):
    contour = piece["stitch"]
    marks = [n for n in contour["notches"] if n["contourVertexIndex"]==index]
    value = dict(vertex_index=index,point=contour["points"][index][:],surface="stitch",
                 source_record_offset=contour["source_record_offset"],source_notch_offsets=[n["source_notch_offset"] for n in marks])
    piece["landmarks"][label] = value
    return value


def _anchor(path, piece, vertex, require_notch=False):
    if vertex not in path["vertex_indices"]:
        raise ValueError("A seam knot is outside its semantic arc")
    marks = [n for n in piece["stitch"]["notches"] if n["contourVertexIndex"]==vertex]
    if require_notch and len(marks)!=1:
        raise ValueError("Expected exactly one original notch at this seam knot")
    # Observed profiles use notches placed exactly on their indexed source
    # vertices. Refuse an unproven offset rather than silently discarding it.
    point = piece["stitch"]["points"][vertex]
    if marks and math.dist(marks[0]["baseMm"],point)>.001:
        raise ValueError("Offset notch requires an explicit fractional-knot override")
    index = path["vertex_indices"].index(vertex)
    distance = sum(s["length_mm"] for s in path["segments"][:index])
    return dict(fraction=distance/path["length_mm"],length_mm=distance,vertex_index=vertex,
                source_notch_offsets=[n["source_notch_offset"] for n in marks])


def _seam(pieces, identifier, kind, side, a, b, intermediates=(), joints=None):
    paths = [make_path(pieces[spec[0]],*spec[1:]) for spec in (a,b)]
    knot_specs = [("start",a[1],b[1],False)] + list(intermediates) + [("end",a[2],b[2],False)]
    knots = []
    for index,(label,va,vb,required) in enumerate(knot_specs):
        aa,bb = _anchor(paths[0],pieces[a[0]],va,required),_anchor(paths[1],pieces[b[0]],vb,required)
        knots.append(dict(label=label,a_fraction=aa["fraction"],b_fraction=bb["fraction"],
                          a_length_mm=aa["length_mm"],b_length_mm=bb["length_mm"],
                          a_vertex=va,b_vertex=vb,a_source_notch_offsets=aa["source_notch_offsets"],
                          b_source_notch_offsets=bb["source_notch_offsets"],
                          joint_id=(joints[0] if index==0 else joints[1] if index==len(knot_specs)-1 else identifier+":"+label) if joints else identifier+":"+label))
    for lo,hi in zip(knots,knots[1:]):
        if not lo["a_fraction"]<hi["a_fraction"] or not lo["b_fraction"]<hi["b_fraction"]:
            raise ValueError("Nonmonotone original notch correspondence")
    intervals = [dict(from_label=lo["label"],to_label=hi["label"],a_length_mm=hi["a_length_mm"]-lo["a_length_mm"],
                      b_length_mm=hi["b_length_mm"]-lo["b_length_mm"],
                      ease_mm=(hi["b_length_mm"]-lo["b_length_mm"])-(hi["a_length_mm"]-lo["a_length_mm"])) for lo,hi in zip(knots,knots[1:])]
    ease = paths[1]["length_mm"]-paths[0]["length_mm"]
    if kind in ("shoulder","side","undersleeve","neckband_end") and abs(ease)>max(2,paths[0]["length_mm"]*.03):
        raise ValueError("Nominal equal-length seam mismatch; override profile required")
    if abs(ease)>max(paths[0]["length_mm"],paths[1]["length_mm"])*.15:
        raise ValueError("Seam ease is too large for the observed default profile")
    return dict(id=identifier,kind=kind,anatomical_side=side,a=paths[0],b=paths[1],knots=knots,intervals=intervals,
                ease_mm=ease,relative_ease=ease/paths[0]["length_mm"],inferred=True,
                status="inferred_geometry_and_original_notches",mapping="piecewise arc-length correspondence between original notch knots; source geometry is not scaled")


def _build_graph(pieces, profile):
    seams=[]
    for role in ("front","back"):
        cfg=profile[role]
        for key in ("neck_center","hem_center"):
            _landmark(pieces[role],key,cfg[key])
        if "neckband_join" in cfg:
            _landmark(pieces[role],"neckband_join",cfg["neckband_join"])
        for side in ("left","right"):
            arm,neck,under,hem=cfg[side][:4]
            for label,index in (("shoulder_arm",arm),("shoulder_neck",neck),("underarm",under),("hem_side",hem)):
                _landmark(pieces[role],label+"_"+side,index)
        for name in ("neck","hem"):
            pieces[role]["free_edges"]["neckline" if name=="neck" else name]=make_path(pieces[role],*cfg[name],label=name)
    for side in ("left","right"):
        f,b,s=profile["front"][side],profile["back"][side],profile["sleeve"]
        fd,bd=profile["directions"]["front_"+side],profile["directions"]["back_"+side]
        sleeve="sleeve_"+side
        seams.append(_seam(pieces,"shoulder_"+side,"shoulder",side,("front",f[0],f[1],fd[1]),("back",b[0],b[1],bd[1]),
                           joints=("shoulder_arm_"+side,"neck_shoulder_"+side)))
        seams.append(_seam(pieces,"side_"+side,"side",side,("front",f[2],f[3],fd[2]),("back",b[2],b[3],bd[2]),
                           joints=("underarm_"+side,"hem_side_"+side)))
        inter=[("double_shoulderward",f[4],s["front_notches"][0],True),("double_underarmward",f[5],s["front_notches"][1],True)]
        seams.append(_seam(pieces,"cap_front_"+side,"cap_front",side,("front",f[0],f[2],fd[0]),
                           (sleeve,s["apex"],s["front_underarm"],s["front_cap_direction"]),inter,
                           joints=("shoulder_arm_"+side,"underarm_"+side)))
        seams.append(_seam(pieces,"cap_back_"+side,"cap_back",side,("back",b[0],b[2],bd[0]),
                           (sleeve,s["apex"],s["back_underarm"],s["back_cap_direction"]),
                           [("single_back",b[4],s["back_notches"][0],True)],joints=("shoulder_arm_"+side,"underarm_"+side)))
        seams.append(_seam(pieces,"undersleeve_"+side,"undersleeve",side,
                           (sleeve,s["back_underarm"],s["back_hem"],s["back_under_direction"]),
                           (sleeve,s["front_underarm"],s["front_hem"],s["front_under_direction"]),
                           joints=("underarm_"+side,"cuff_under_"+side)))
        for label in ("apex","front_underarm","back_underarm","front_hem","back_hem","hem_center"):
            _landmark(pieces[sleeve],"cap_apex" if label=="apex" else label,s[label])
        pieces[sleeve]["free_edges"]["hem"]=make_path(pieces[sleeve],*s["hem"],label="hem")
    band=profile["neckband"]
    seams.append(_seam(pieces,"neckband_end","neckband_end",None,("neckband",*band["end_a"]),("neckband",*band["end_b"])))
    pieces["neckband"]["free_edges"]["band_long_a"]=make_path(pieces["neckband"],*band["long_a"])
    pieces["neckband"]["free_edges"]["band_long_b"]=make_path(pieces["neckband"],*band["long_b"])
    nodes={}
    for seam in seams:
        for knot in seam["knots"]:
            node=nodes.setdefault(knot["joint_id"],dict(id=knot["joint_id"],members=[]))
            for side in ("a","b"):
                member=dict(piece=seam[side]["piece"],vertex_index=knot[side+"_vertex"],
                            point=pieces[seam[side]["piece"]]["stitch"]["points"][knot[side+"_vertex"]][:])
                if member not in node["members"]:
                    node["members"].append(member)
    body_neck=sum(pieces[r]["free_edges"]["neckline"]["length_mm"] for r in ("front","back"))
    band_length=pieces["neckband"]["free_edges"]["band_long_a"]["length_mm"]
    return seams,dict(nodes=nodes,neck_attachment=dict(inferred=True,automatic_pairing=False,
        body_neck_length_mm=body_neck,band_sewing_length_mm=band_length,required_stretch_ratio=body_neck/band_length,
        requires_construction_choice=True,reason="Collar folding/second-edge attachment is not decoded; original band retained separately"))


def load_family(inspection_path, model_id=None, overrides=None):
    """Load audited inspection.json into normalized anatomical per-size graphs.

    overrides may be a dict or JSON path, with role_map and a full profile dict
    (same semantic schema as PROFILES). No original inspection file is changed.
    """
    path=Path(inspection_path)
    data=json.loads(path.read_text(encoding="utf-8-sig"))
    if overrides is None:
        overrides={}
    elif not isinstance(overrides,dict):
        overrides=json.loads(Path(overrides).read_text(encoding="utf-8-sig"))
    model_id=model_id or ("pattern-"+data["sourceSha256"][:12])
    size_order=[s["name"] for s in data["sizes"]]
    if not size_order or len(set(size_order))!=len(size_order):
        raise ValueError("Ambiguous source size table")
    source_patterns={}
    for pattern in data["patterns"]:
        role=_semantic_role(pattern["name"],overrides.get("role_map",{}))
        if role=="calibration":
            continue
        size=pattern.get("sizeName",size_order[0] if len(size_order)==1 else None)
        if size not in size_order or (size,role) in source_patterns:
            raise ValueError("Ambiguous source role/size identity")
        source_patterns[(size,role)]=pattern
    expected={(size,role) for size in size_order for role in ("front","back","sleeve","neckband")}
    if set(source_patterns)!=expected:
        raise ValueError("Family must contain front/back/sleeve/neckband for each named size")
    signatures=[]
    for size in size_order:
        signatures.append({role:[len(source_patterns[(size,role)][kind]["points"]) for kind in ("inner","outer")]
                           for role in ("front","back","sleeve","neckband")})
    if any(signature!=signatures[0] for signature in signatures):
        raise ValueError("Cross-size source topology changed; an explicit correspondence override is required")
    profile=overrides.get("profile")
    if profile is None:
        matches=[p for p in PROFILES.values() if p["signature"]==signatures[0]]
        if len(matches)!=1:
            raise ValueError("Unknown or ambiguous shirt topology; provide an explicit semantic profile override")
        profile=copy.deepcopy(matches[0])
    elif profile.get("signature")!=signatures[0]:
        raise ValueError("Override profile does not match the source topology")
    family=dict(schema=SCHEMA,model_id=model_id,size_order=size_order,sizes={},profile=profile,
                base_size=data.get("baseSizeName",size_order[0] if len(size_order)==1 else None),
                source=dict(inspection_path=str(path.resolve()),inspection_sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                            source_name=data["sourceName"],source_sha256=data["sourceSha256"],units="mm",source_modified=False,
                            inspection_experimental=data.get("experimental",True),inspection_warnings=data.get("warnings",[]),
                            geometry_provenance="Cached contour vertices and audited reconstructed cubic controls from the supplied inspection; no new smoothing or scaling"),
                anatomical_convention="front view: wearer left is drawing right; back view: wearer left is drawing left. Left sleeve reflected from source prototype, right sleeve unreflected.",
                inference="Seam profile inferred from topology, lengths and original notches; original cross-piece sewing instructions were not decoded")
    stable_keys={}
    for size in size_order:
        pieces={}
        for role in ROLES:
            source_role="sleeve" if role.startswith("sleeve_") else role
            pattern=source_patterns[(size,source_role)]
            piece=_piece(pattern,role,size,model_id,data["cachedNotches"],mirror=role=="sleeve_left")
            required=sorted(profile["notch_vertices"][source_role])
            actual=sorted(n["contourVertexIndex"] for n in piece["stitch"]["notches"])
            if required!=actual:
                raise ValueError("Original notch topology does not match semantic profile: "+role+" "+size)
            for kind in ("cut","stitch"):
                keys=[n["stable_key"] for n in piece[kind]["notches"]]
                if (role,kind) in stable_keys and stable_keys[(role,kind)]!=keys:
                    raise ValueError("Cross-size notch ordering changed; do not guess warp correspondence")
                stable_keys[(role,kind)]=keys
            pieces[role]=piece
        seams,graph=_build_graph(pieces,profile)
        family["sizes"][size]=dict(name=size,pieces=pieces,seams=seams,graph=graph,
                                  validation=dict(profile_signature_matches=True,original_notch_keys_match=True,
                                                  source_geometry_scaled=False,seam_lengths_and_monotonic_knots_checked=True))
    return family


def save_family(family, output):
    output=Path(output);output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps(family,ensure_ascii=False,indent=2),encoding="utf-8")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("inspection",type=Path);parser.add_argument("output",type=Path)
    parser.add_argument("--model-id");parser.add_argument("--overrides",type=Path)
    args=parser.parse_args();value=load_family(args.inspection,args.model_id,args.overrides);save_family(value,args.output)
    print(json.dumps(dict(model_id=value["model_id"],sizes=value["size_order"],profile=value["profile"]["id"],
                          seams_per_size={s:len(v["seams"]) for s,v in value["sizes"].items()}),ensure_ascii=False))
