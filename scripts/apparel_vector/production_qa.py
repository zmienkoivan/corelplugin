"""Independent checks of optical rings and paired seam-normal artwork.

This checker consumes geometry/metadata. It does not create the geometry it
checks, and absence of required data is a failure rather than a silent pass.
All coordinates and tolerances are physical millimetres.
"""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
import hashlib
import math
from pathlib import Path
import re
import xml.etree.ElementTree as ET

import numpy as np
from shapely.geometry import Polygon, Point, LineString, shape
from shapely.geometry.base import BaseGeometry
from shapely.ops import unary_union
from shapely import get_coordinates, points as geometry_points
from shapely.strtree import STRtree


def as_geometry(value, *, even_odd=False):
    if isinstance(value, BaseGeometry):
        return value
    if isinstance(value, dict):
        if "type" in value and "coordinates" in value:
            return shape(value)
        shell = value.get("exterior", value.get("shell", value.get("outer", value.get("points"))))
        if shell is None:
            raise ValueError("Polygon object needs exterior/shell/outer/points")
        return Polygon(shell, value.get("holes", value.get("interiors", [])))
    value = list(value)
    if not value:
        return Polygon()
    if isinstance(value[0], dict):
        return unary_union([as_geometry(p) for p in value])
    array = np.asarray(value, dtype=object)
    if array.ndim == 2 and array.shape[1] == 2:
        return Polygon(np.asarray(value, dtype=float))
    geometries = [as_geometry(p) for p in value]
    if even_odd:
        result = Polygon()
        for geometry in geometries:
            result = result.symmetric_difference(geometry)
        return result
    return unary_union(geometries)


def discrete_boundary_hausdorff(first, second):
    """The same vertex-to-segment discrete metric as GEOS, with an index.

    Both directions retain every boundary vertex and every nonzero segment;
    this is an acceleration, not a decimation or a weaker sample tolerance.
    """
    def segments(geometry):
        parts=list(geometry.geoms)if hasattr(geometry,'geoms')else[geometry]
        result=[]
        for part in parts:
            xy=np.asarray(part.coords,dtype=float)
            result.extend(LineString([a,b])for a,b in zip(xy,xy[1:])if np.linalg.norm(b-a)>0)
        return result
    def directed(a,b):
        xy=get_coordinates(a)
        lines=segments(b)
        if not len(xy)or not lines:return math.inf
        _,distance=STRtree(lines).query_nearest(geometry_points(xy),all_matches=False,return_distance=True)
        return float(np.max(distance))
    return max(directed(first,second),directed(second,first))


def audit_camera_ring(cut, ring, *, width_mm=4., distance_tolerance_mm=.02, area_tolerance_mm2=1e-5):
    cut = as_geometry(cut); ring = as_geometry(ring, even_odd=True)
    failures = []
    if not cut.is_valid or cut.is_empty or cut.area <= 0:
        return {"passed": False, "failures": ["Invalid or empty cut polygon"]}
    if not ring.is_valid or ring.is_empty:
        return {"passed": False, "failures": ["Invalid or empty camera ring"]}
    if not math.isfinite(width_mm) or abs(width_mm - 4.) > 1e-9:
        failures.append("Camera ring width is not the required4mm")
    expected = cut.buffer(4., quad_segs=64, join_style="round").difference(cut)
    intrusion = float(ring.intersection(cut).area)
    missing = float(expected.difference(ring).area)
    excess = float(ring.difference(expected).area)
    boundary_error = discrete_boundary_hausdorff(ring.boundary,expected.boundary)
    uncovered_inner_length = float(cut.boundary.difference(ring.buffer(distance_tolerance_mm)).length)
    if intrusion > area_tolerance_mm2:
        failures.append("Black ring intrudes inside the cut polygon")
    if boundary_error > distance_tolerance_mm:
        failures.append("Camera ring does not match the true external4mm offset")
    if uncovered_inner_length > distance_tolerance_mm:
        failures.append("Camera ring does not touch the entire cut boundary")
    return {"passed": not failures, "failures": failures, "width_mm": width_mm,
            "intrusion_area_mm2": intrusion, "missing_expected_area_mm2": missing,
            "excess_area_mm2": excess, "boundary_hausdorff_mm": boundary_error,
            "uncovered_cut_boundary_length_mm": uncovered_inner_length,
            "ring_area_mm2": float(ring.area), "expected_ring_area_mm2": float(expected.area)}


def _unit(value):
    vector = np.asarray(value, dtype=float)
    if vector.shape != (2,) or not np.isfinite(vector).all() or np.linalg.norm(vector) < 1e-12:
        raise ValueError("Expected a finite nonzero2D direction")
    return vector / np.linalg.norm(vector)


def audit_normal_crossing(crossing, *, cut=None, stitch=None, angle_tolerance_deg=.5, distance_tolerance_mm=.05):
    failures = []
    required = ("point_stitch_mm", "point_cut_mm", "tangent_stitch", "tangent_pattern")
    if any(key not in crossing for key in required):
        return {"passed": False, "failures": ["Missing required crossing geometry"]}
    try:
        p = np.asarray(crossing["point_stitch_mm"], dtype=float)
        q = np.asarray(crossing["point_cut_mm"], dtype=float)
        tangent = _unit(crossing["tangent_stitch"])
        pattern = _unit(crossing["tangent_pattern"])
        allowance = _unit(q - p)
        orthogonality = math.degrees(math.asin(min(1., abs(float(tangent @ pattern)))))
        allowance_orthogonality = math.degrees(math.asin(min(1., abs(float(tangent @ allowance)))))
        allowance_alignment = math.degrees(math.acos(min(1., abs(float(pattern @ allowance)))))
    except (ValueError, TypeError) as error:
        return {"passed": False, "failures": [str(error)]}
    if orthogonality > angle_tolerance_deg:
        failures.append("Pattern tangent is not perpendicular to stitch tangent")
    if allowance_orthogonality > angle_tolerance_deg or allowance_alignment > angle_tolerance_deg:
        failures.append("Allowance ray is not the straight continuation of the stitch normal")
    straightness = 0.
    if "normal_segment_mm" in crossing:
        points = np.asarray(crossing["normal_segment_mm"], dtype=float)
        if points.ndim != 2 or points.shape[1] != 2 or len(points) < 2 or not np.isfinite(points).all():
            failures.append("Invalid normal-segment polyline")
        else:
            delta = points - p
            straightness = float(np.max(np.abs(delta[:, 0] * allowance[1] - delta[:, 1] * allowance[0])))
            if straightness > distance_tolerance_mm:
                failures.append("Normal segment bends inside the seam allowance")
    cut_error = None; stitch_error = None
    if cut is not None:
        cut_error = float(as_geometry(cut).boundary.distance(Point(q)))
        if cut_error > distance_tolerance_mm:
            failures.append("Normal ray does not end on actual cut boundary")
    if stitch is not None:
        geometry = stitch if isinstance(stitch, BaseGeometry) else as_geometry(stitch).boundary
        stitch_error = float(geometry.distance(Point(p)))
        if stitch_error > distance_tolerance_mm:
            failures.append("Crossing is not on actual stitch geometry")
    return {"passed": not failures, "failures": failures,
            "normal_error_deg": orthogonality, "allowance_normal_error_deg": allowance_orthogonality,
            "allowance_alignment_error_deg": allowance_alignment, "allowance_length_mm": float(np.linalg.norm(q-p)),
            "normal_segment_straightness_error_mm": straightness,
            "cut_endpoint_distance_mm": cut_error, "stitch_endpoint_distance_mm": stitch_error}


def audit_paired_crossings(crossings, *, u_tolerance=1e-7):
    groups = defaultdict(list); failures = []
    for crossing in crossings:
        if not all(key in crossing for key in ("pair_id", "side", "u")):
            failures.append("Crossing lacks pair_id/side/u"); continue
        u = float(crossing["u"])
        if not math.isfinite(u) or u < -u_tolerance or u > 1 + u_tolerance:
            failures.append("Crossing has invalid common seam parameter"); continue
        identity = crossing.get("crossing_id", crossing.get("line_id", crossing.get("level", crossing.get("level_index"))))
        groups[(str(crossing["pair_id"]), str(identity))].append(crossing)
    pairs = []
    for key, items in groups.items():
        side_a = sorted([x for x in items if x["side"] == "a"], key=lambda x:x["u"])
        side_b = sorted([x for x in items if x["side"] == "b"], key=lambda x:x["u"])
        if len(side_a) != len(side_b) or len(side_a) * 2 != len(items):
            failures.append(f"Unpaired or invalid crossing sides for {key}")
            continue
        for a,b in zip(side_a, side_b):
            residual = abs(float(a["u"])-float(b["u"]))
            color_match = a.get("color") == b.get("color")
            width_match = abs(float(a.get("width_mm",0))-float(b.get("width_mm",0))) <= 1e-8
            pair_ok = residual <= u_tolerance and color_match and width_match
            if not pair_ok:
                failures.append(f"Paired crossing parameter/style mismatch for {key}")
            pairs.append({"pair_id":key[0],"line_id":key[1],"u_error":residual,
                          "color_match":color_match,"source_stroke_width_match":width_match,"passed":pair_ok})
    return {"passed":not failures,"failures":failures,"paired_crossings":len(pairs),"pairs":pairs}


def mapped_fraction(knots, fraction, from_side="a"):
    """Independent piecewise arc-length correspondence through exact notches."""
    knots = list(knots)
    if not knots:
        return float(fraction)
    source_key,target_key=("a_fraction","b_fraction") if from_side=="a" else("b_fraction","a_fraction")
    source=np.asarray([float(x[source_key])for x in knots]);target=np.asarray([float(x[target_key])for x in knots])
    if np.any(np.diff(source)<=0)or np.any(np.diff(target)<=0):
        raise ValueError("Seam knots must preserve ordered endpoints and notch correspondence")
    return float(np.interp(fraction,source,target))


def audit_seam_knots(seam, *, tolerance=1e-8):
    failures=[];knots=seam.get("knots",[])
    if len(knots)<2:
        return {"passed":False,"failures":["Seam lacks endpoint knots"]}
    try:
        for knot in knots:
            forward=mapped_fraction(knots,float(knot["a_fraction"]),"a")
            backward=mapped_fraction(knots,float(knot["b_fraction"]),"b")
            if abs(forward-float(knot["b_fraction"]))>tolerance or abs(backward-float(knot["a_fraction"]))>tolerance:
                failures.append("Notch knot is not preserved")
        if abs(knots[0]["a_fraction"])>tolerance or abs(knots[0]["b_fraction"])>tolerance or abs(knots[-1]["a_fraction"]-1)>tolerance or abs(knots[-1]["b_fraction"]-1)>tolerance:
            failures.append("Seam endpoint knots do not cover the full ordered arc")
    except (ValueError,KeyError,TypeError)as error:
        failures.append(str(error))
    length_a=float(seam.get("a",{}).get("length_mm",0));length_b=float(seam.get("b",{}).get("length_mm",0))
    reported=seam.get("ease_mm")
    if reported is not None and abs(float(reported)-(length_b-length_a))>.01:
        failures.append("Recorded ease does not match the actual side lengths")
    return {"passed":not failures,"failures":failures,"seam_id":seam.get("id"),
            "knots":len(knots),"length_a_mm":length_a,"length_b_mm":length_b,"length_b_minus_a_mm":length_b-length_a}


def svg_subpaths(data, *, curve_tolerance_mm=.0005):
    """Read the renderer's absolute M/L/C/Z subset and flatten adaptively."""
    tokens=re.findall(r'[A-Za-z]|[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?',data)
    # Exponent letters are consumed by the numeric alternative before this
    # check, because they occur inside an already matched numeric token.
    paths=[];current=None;start=None;points=[];segments=[];i=0
    def cubic_flat(a,b,c,d,depth=0):
        delta=d-a;length=np.linalg.norm(delta)
        cross1=delta[0]*(b-a)[1]-delta[1]*(b-a)[0]
        cross2=delta[0]*(c-a)[1]-delta[1]*(c-a)[0]
        flat=max(np.linalg.norm(b-a),np.linalg.norm(c-a))if length<1e-14 else max(abs(cross1),abs(cross2))/length
        if flat<=curve_tolerance_mm or depth>=24:return [d]
        ab=(a+b)/2;bc=(b+c)/2;cd=(c+d)/2;abc=(ab+bc)/2;bcd=(bc+cd)/2;mid=(abc+bcd)/2
        return cubic_flat(a,ab,abc,mid,depth+1)+cubic_flat(mid,bcd,cd,d,depth+1)
    def save(closed=False):
        if points:paths.append({'points':np.asarray(points),'segments':segments[:],'closed':closed})
    while i<len(tokens):
        command=tokens[i];i+=1
        if command not in ('M','L','C','Z'):raise ValueError(f'Unsupported serialized SVG command: {command}')
        if command=='Z':
            if start is not None and np.linalg.norm(current-start)>1e-12:
                segments.append({'kind':'L','start':current,'end':start});points.append(start)
            save(True);points=[];segments=[];current=start;continue
        count={'M':2,'L':2,'C':6}[command]
        values=np.asarray(list(map(float,tokens[i:i+count])));i+=count
        if len(values)!=count or not np.isfinite(values).all():raise ValueError('Invalid SVG coordinates')
        if command=='M':
            if points:save(False)
            current=values;start=values;points=[values];segments=[]
        elif command=='L':
            segments.append({'kind':'L','start':current,'end':values});points.append(values);current=values
        else:
            b,c,d=values[:2],values[2:4],values[4:]
            segments.append({'kind':'C','start':current,'control1':b,'control2':c,'end':d})
            points.extend(cubic_flat(current,b,c,d));current=d
    if points:save(False)
    return paths


def _svg_evenodd(data):
    result=Polygon()
    for subpath in svg_subpaths(data):
        if not subpath['closed']:raise ValueError('Ring or clip subpath is not closed')
        polygon=Polygon(subpath['points'])
        if not polygon.is_valid:raise ValueError('Invalid serialized polygon')
        result=result.symmetric_difference(polygon)
    return result


def _nearest_tangent(stitch,point):
    coordinates=np.asarray(stitch,dtype=float)
    if np.linalg.norm(coordinates[0]-coordinates[-1])>1e-12:coordinates=np.r_[coordinates,coordinates[:1]]
    a,b=coordinates[:-1],coordinates[1:];delta=b-a;denominator=np.sum(delta*delta,axis=1)
    t=np.clip(np.sum((point-a)*delta,axis=1)/np.maximum(denominator,1e-20),0,1)
    projected=a+t[:,None]*delta;index=np.argmin(np.linalg.norm(projected-point,axis=1))
    return _unit(delta[index])


def _segment_tangent(segment,at_end):
    if segment['kind']=='L':return _unit(segment['end']-segment['start'])
    return _unit(segment['end']-segment['control2'])if at_end else _unit(segment['control1']-segment['start'])


def audit_render_file(metadata_path, *, angle_tolerance_deg=.5, distance_tolerance_mm=.05):
    metadata_path=Path(metadata_path);metadata_bytes=metadata_path.read_bytes();meta=json.loads(metadata_bytes.decode('utf-8'))
    svg_path=metadata_path.with_name(metadata_path.name.removesuffix('.render.json')+'.print.svg')
    svg_bytes=svg_path.read_bytes();root=ET.fromstring(svg_bytes);elements={e.attrib['id']:e for e in root.iter()if'id'in e.attrib}
    failures=[];view=list(map(float,root.attrib['viewBox'].split()))
    width=float(root.attrib['width'].removesuffix('mm'));height=float(root.attrib['height'].removesuffix('mm'))
    physical_scale=[width/view[2],height/view[3]]
    if not root.attrib['width'].endswith('mm')or not root.attrib['height'].endswith('mm')or max(abs(x-1)for x in physical_scale)>1e-9:
        failures.append('Serialized SVG does not have1userunit=1mm')
    if any('transform'in e.attrib for e in root.iter()):failures.append('Unexpected serialized SVG transform')
    ring_element=elements.get('camera-ring');clip=elements.get('cut-clip')
    if ring_element is None or clip is None:
        return {'role':meta.get('role'),'passed':False,'failures':['Missing camera-ring or exact cut-clip SVG geometry']}
    black=ring_element.attrib.get('fill','').lower()in('#000000','#000','black')
    opaque=all(abs(float(ring_element.attrib.get(k,'1'))-1)<1e-12 for k in('opacity','fill-opacity'))
    no_stroke=ring_element.attrib.get('stroke','none')=='none'
    if not black or not opaque or not no_stroke:failures.append('Camera ring is not opaque filled solid black without a centred stroke')
    try:
        cut_path=next(e for e in clip.iter()if e.tag.endswith('path'))
        cut_svg=_svg_evenodd(cut_path.attrib['d']);ring_svg=_svg_evenodd(ring_element.attrib['d'])
        ring_check=audit_camera_ring(cut_svg,ring_svg,width_mm=float(meta.get('camera_ring_mm',4)))
    except(ValueError,StopIteration,KeyError)as error:
        return {'role':meta.get('role'),'passed':False,'failures':[str(error)]}
    metadata_ring=audit_camera_ring(meta['cut_polygon_mm'],meta.get('camera_ring_geometry_geojson',meta.get('camera_ring_polygons_mm')),
                                    width_mm=float(meta.get('camera_ring_mm',4)))
    crossing_checks=[];normalized_crossings=[];join_angles=[];connector_outside=[]
    for crossing in meta.get('crossings',[]):
        row=dict(crossing);style=row.get('style',{})
        row['color']=style.get('color',row.get('color'));row['width_mm']=style.get('width_mm',row.get('width_mm',0))
        normalized_crossings.append(row)
        element=elements.get(row.get('svg_id',''))
        if element is None:
            crossing_checks.append({'passed':False,'failures':['Missing serialized normal path'],'crossing_id':row.get('id')});continue
        traces=svg_subpaths(element.attrib.get('d',''))
        if len(traces)!=1 or len(traces[0]['segments'])!=1 or traces[0]['segments'][0]['kind']!='L':
            crossing_checks.append({'passed':False,'failures':['Normal allowance path is not a single straight serialized line'],'crossing_id':row.get('id')});continue
        points=traces[0]['points'];start,end=points[0],points[-1]
        row['normal_segment_mm']=points.tolist();row['tangent_pattern']=(end-start).tolist()
        row['tangent_stitch']=_nearest_tangent(meta['stitch_polygon_mm'],np.asarray(row['point_stitch_mm'])).tolist()
        check=audit_normal_crossing(row,cut=cut_svg,stitch=meta['stitch_polygon_mm'],angle_tolerance_deg=angle_tolerance_deg,distance_tolerance_mm=distance_tolerance_mm)
        endpoint_error=max(np.linalg.norm(start-crossing['inward_anchor_mm']),np.linalg.norm(end-crossing['point_cut_mm']))
        check['serialized_endpoint_error_mm']=float(endpoint_error)
        if endpoint_error>2e-5:check['failures'].append('Serialized normal endpoints differ from metadata');check['passed']=False
        if element.attrib.get('data-pair')!=crossing['pair_id']or element.attrib.get('data-side')!=crossing['side']or abs(float(element.attrib.get('data-u','nan'))-crossing['u'])>1e-9:
            check['failures'].append('Serialized pair/side/u differs from metadata');check['passed']=False
        if element.attrib.get('stroke','').lower()!=str(row['color']).lower()or abs(float(element.attrib.get('stroke-width','nan'))-float(row['width_mm']))>1e-8:
            check['failures'].append('Serialized normal stroke style differs from paired metadata');check['passed']=False
        path_index=crossing.get('interior_path_index');art=meta.get('artwork_paths',[])
        candidates=[p for p in art if crossing.get('id')in p.get('crossing_ids',[])]
        if not candidates and path_index is not None:
            candidates=[p for p in art if p.get('id')==f'art-line-{crossing.get("level_index")}-{path_index}']
        if len(candidates)==1:
            art_element=elements.get(candidates[0].get('id'))
            if art_element is None:check['failures'].append('Missing serialized interior artwork path');check['passed']=False
            else:
                art_trace=svg_subpaths(art_element.attrib['d'])[0];at_end=bool(crossing.get('end'))
                segment=art_trace['segments'][-1 if at_end else 0]
                join_point=art_trace['points'][-1 if at_end else 0]
                join_gap=float(np.linalg.norm(join_point-start));check['normal_interior_join_gap_mm']=join_gap
                if join_gap>2e-5:check['failures'].append('Interior curve is detached from the straight normal segment');check['passed']=False
                tangent=_segment_tangent(segment,at_end)
                if not at_end:tangent=-tangent
                angle=math.degrees(math.acos(np.clip(float(tangent@_unit(end-start)),-1,1)))
                check['normal_to_interior_join_angle_deg']=angle;join_angles.append(angle)
                if angle>angle_tolerance_deg:check['failures'].append('Interior connector does not join the normal line tangentially');check['passed']=False
                # The actual transition cubic, not a separately trusted tangent.
                connector=art_trace['segments'][-1 if at_end else 0]
                if connector['kind']=='C':
                    sub=LineString(art_trace['points'][-2:]if at_end else art_trace['points'][:2])
                    # Check all points of this exact serialized cubic explicitly.
                    a,b,c,d=(connector[k]for k in('start','control1','control2','end'))
                    t=np.linspace(0,1,129);q=1-t
                    pp=q[:,None]**3*a+3*(q*q*t)[:,None]*b+3*(q*t*t)[:,None]*c+t[:,None]**3*d
                    curve=LineString(pp);outside=float(curve.difference(as_geometry(meta['stitch_polygon_mm']).buffer(distance_tolerance_mm)).length)
                    check['connector_outside_stitch_mm']=outside;check['connector_is_simple']=bool(curve.is_simple);connector_outside.append(outside)
                    if outside>distance_tolerance_mm or not curve.is_simple:check['failures'].append('Interior connector loops or leaves the stitch interior');check['passed']=False
        crossing_checks.append(check)
    stable=metadata_bytes==metadata_path.read_bytes()and svg_bytes==svg_path.read_bytes()
    if not stable:failures.append('Export changed while independent QA was running')
    passed=not failures and ring_check['passed']and metadata_ring['passed']and all(c['passed']for c in crossing_checks)
    return {'role':meta.get('role'),'file':str(svg_path),'passed':passed,'failures':failures,'physical_scale_mm_per_svg_unit':physical_scale,
            'metadata_file':metadata_path.name,'metadata_sha256':hashlib.sha256(metadata_bytes).hexdigest(),
            'svg_file':svg_path.name,'svg_sha256':hashlib.sha256(svg_bytes).hexdigest(),'inputs_unchanged':stable,
            'solid_black':black,'opaque':opaque,'ring_check_actual_svg':ring_check,'ring_check_metadata':metadata_ring,
            'crossing_checks':crossing_checks,'crossings':normalized_crossings,
            'maximum_normal_interior_join_angle_deg':max(join_angles,default=0),
            'maximum_connector_outside_stitch_mm':max(connector_outside,default=0)}


def audit_render_directory(directory):
    files=sorted(Path(directory).glob('*.render.json'));pieces=[audit_render_file(p)for p in files]
    paired=audit_paired_crossings([c for piece in pieces for c in piece.get('crossings',[])])
    return {'schema':'apparel-independent-serialized-svg-qa/v1','passed':bool(pieces)and all(p['passed']for p in pieces)and paired['passed'],
            'checker_sha256':hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
            'manifest_sha256':hashlib.sha256((Path(directory)/'production-manifest.json').read_bytes()).hexdigest()if(Path(directory)/'production-manifest.json').exists()else None,
            'piece_checks':pieces,'paired_crossing_check':paired,'scope':'Actual serialized SVG geometry, physical mm, exact cut clip, original metadata and paired seam parameters'}


def audit_render_roots(roots, *, reuse_unchanged=True):
    """Audit complete role sets under one or more batch roots, with hashes."""
    expected={'front','back','sleeve_left','sleeve_right','neckband'};summary=[];incomplete=[]
    checker_hash=hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
    directories=set()
    for root in map(Path,roots):
        directories.update(p.parent for p in root.rglob('*.render.json'))
    for directory in sorted(directories):
        actual={p.name.removesuffix('.render.json')for p in directory.glob('*.render.json')}
        if actual!=expected or not(directory/'geometry-qa.json').exists():
            incomplete.append(str(directory));continue
        destination=directory/'independent-qa.json';report=None
        if reuse_unchanged and destination.exists():
            prior=json.loads(destination.read_text(encoding='utf-8'))
            unchanged=prior.get('checker_sha256')==checker_hash and prior.get('passed')is True
            manifest=directory/'production-manifest.json'
            manifest_hash=hashlib.sha256(manifest.read_bytes()).hexdigest()if manifest.exists()else None
            unchanged=unchanged and prior.get('manifest_sha256')==manifest_hash
            for piece in prior.get('piece_checks',[]):
                for kind in('metadata','svg'):
                    file=directory/piece.get(kind+'_file','missing')
                    unchanged=unchanged and file.is_file()and hashlib.sha256(file.read_bytes()).hexdigest()==piece.get(kind+'_sha256')
            if unchanged and len(prior.get('piece_checks',[]))==5:report=prior
        if report is None:
            report=audit_render_directory(directory)
            destination.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
        summary.append({'directory':str(directory),'passed':report['passed'],'pieces':len(report['piece_checks']),
                        'paired_crossings':report['paired_crossing_check']['paired_crossings'],
                        'maximum_ring_boundary_error_mm':max(p.get('ring_check_actual_svg',{}).get('boundary_hausdorff_mm',math.inf)for p in report['piece_checks']),
                        'maximum_ring_intrusion_area_mm2':max(p.get('ring_check_actual_svg',{}).get('intrusion_area_mm2',math.inf)for p in report['piece_checks'])})
        print(json.dumps(summary[-1],ensure_ascii=False),flush=True)
    return {'schema':'apparel-independent-batch-qa/v1','all_available_sets_passed':bool(summary)and all(x['passed']for x in summary),
            'complete_sets':len(summary),'incomplete_directories':incomplete,'checks':summary,'checker_sha256':checker_hash}


def audit_manifest(manifest, *, require_crossings=True):
    pieces=manifest.get("pieces",{});pieces=pieces.values()if isinstance(pieces,dict)else pieces
    result=[];all_crossings=[];failures=[]
    for piece in pieces:
        name=piece.get("role",piece.get("piece","unknown"))
        if "cut_polygon_mm"not in piece or "camera_ring_polygons_mm"not in piece:
            result.append({"piece":name,"passed":False,"failures":["Missing cut polygon or camera ring metadata"]});continue
        ring=audit_camera_ring(piece["cut_polygon_mm"],piece["camera_ring_polygons_mm"],width_mm=float(piece.get("camera_ring_mm",4)))
        crossings=[audit_normal_crossing(c,cut=piece["cut_polygon_mm"],stitch=piece.get("stitch_polygon_mm"))for c in piece.get("crossings",[])]
        all_crossings.extend(piece.get("crossings",[]))
        result.append({"piece":name,"passed":ring["passed"]and all(c["passed"]for c in crossings),"ring":ring,"crossings":crossings})
    if not result:failures.append("No piece metadata")
    if require_crossings and not all_crossings:failures.append("No seam crossing evidence")
    paired=audit_paired_crossings(all_crossings)
    seams=[audit_seam_knots(s)for s in manifest.get("seams",[])]
    passed=not failures and all(p["passed"]for p in result)and paired["passed"]and all(s["passed"]for s in seams)
    return {"schema":"apparel-independent-production-qa/v1","passed":passed,"failures":failures,
            "piece_checks":result,"paired_crossing_check":paired,"seam_knot_checks":seams,
            "scope":"Independent geometry/metadata audit; not camera hardware or fabric-fit validation"}


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__);source=parser.add_mutually_exclusive_group(required=True);source.add_argument("--manifest",type=Path);source.add_argument('--render-dir',type=Path);source.add_argument('--render-roots',type=Path,nargs='+');parser.add_argument("--out",type=Path,required=True)
    parser.add_argument("--allow-no-crossings",action="store_true")
    args=parser.parse_args(argv)
    if args.render_roots:
        report=audit_render_roots(args.render_roots);report['passed']=report['all_available_sets_passed']
    else:
        report=audit_render_directory(args.render_dir)if args.render_dir else audit_manifest(json.loads(args.manifest.read_text(encoding="utf-8")),require_crossings=not args.allow_no_crossings)
    args.out.parent.mkdir(parents=True,exist_ok=True);args.out.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")
    print(json.dumps({"passed":report["passed"],"complete_sets":report.get('complete_sets'),"pieces":len(report.get("piece_checks",[])),"crossing_pairs":report.get("paired_crossing_check",{}).get("paired_crossings")}))
    return 0 if report["passed"] else 1


if __name__=="__main__":
    raise SystemExit(main())
