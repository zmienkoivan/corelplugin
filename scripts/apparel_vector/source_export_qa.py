"""Independently join final SVG cut controls back to saved source families."""
from __future__ import annotations
import argparse
import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET
import numpy as np
from shapely.geometry import LineString

try:
    from . import design
    from .production_qa import svg_subpaths, discrete_boundary_hausdorff
    from .curve_audit import nearest_curve
except ImportError:
    import design
    from production_qa import svg_subpaths, discrete_boundary_hausdorff
    from curve_audit import nearest_curve


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def compare_controls(svg_data, source_segments, tolerance_mm=1e-6):
    paths=svg_subpaths(svg_data)
    failures=[]
    if len(paths)!=1 or not paths[0]['closed']:
        return {'passed':False,'failures':['Cut must be one closed source contour']}
    actual=paths[0]['segments'];curves=[s for s in actual if s['kind']=='C']
    if len(curves)!=len(source_segments):
        return {'passed':False,'failures':['Cubic segment count changed'],'actual_segments':len(curves),'source_segments':len(source_segments)}
    errors=[float(np.linalg.norm(np.asarray(a[k])-b[k]))for a,b in zip(curves,source_segments)
            for k in ('start','control1','control2','end')]
    maximum=max(errors,default=0)
    if maximum>tolerance_mm:failures.append('Serialized cut controls differ from source')
    if any(s['kind']!='C' and np.linalg.norm(s['end']-s['start'])>tolerance_mm for s in actual):
        failures.append('Unexpected extra linear cut edge')
    return {'passed':not failures,'failures':failures,'maximum_control_error_mm':maximum,
            'actual_segments':len(curves),'source_segments':len(source_segments)}


def _source_path(contour):
    segments=contour['segments'];first=segments[0]['start']
    commands=['M'+','.join(map(str,first))]
    for s in segments:
        commands.append('C'+' '.join(','.join(map(str,s[k]))for k in ('control1','control2','end')))
    return ' '.join(commands)+' Z'


def compare_source_normal(normal_points,stitch_point,source_segments):
    """Use the original analytical cubic derivative, not a sampled chord."""
    p=np.asarray(normal_points,dtype=float);point=np.asarray(stitch_point,dtype=float)
    vector=p[-1]-p[0];length=float(np.linalg.norm(vector))
    if length<=1e-10:return {'passed':False,'failure':'Zero normal segment'}
    tangent=nearest_curve(point,source_segments)
    cosine=np.clip(abs(float(tangent['tangent']@(vector/length))),0,1)
    error=float(np.degrees(np.arcsin(cosine)))
    unit=vector/length;delta=point-p[0]
    offset=float(abs(unit[0]*delta[1]-unit[1]*delta[0]))
    return {'passed':error<=.001 and tangent['distance_mm']<=1e-6 and offset<=2e-5,
            'error_from_90_deg':error,'distance_to_analytical_stitch_mm':tangent['distance_mm'],
            'distance_of_stitch_point_to_serialized_normal_mm':offset}


def audit_root(root, selected_design=None):
    root=Path(root);family_bytes=(root/'family.json').read_bytes();family=json.loads(family_bytes)
    config=design.load_design(root/'master-design.json')
    # A descriptive title has no effect on the generated field or geometry.
    functional={k:v for k,v in config.items()if k!='name'}
    selected=design.load_design(selected_design)if selected_design else None
    design_match=selected is None or functional=={k:v for k,v in selected.items()if k!='name'}
    rows=[]
    for manifest_path in sorted(root.glob('*/*/production-manifest.json')):
        directory=manifest_path.parent
        if not(directory/'geometry-qa.json').is_file():continue
        manifest_bytes=manifest_path.read_bytes();manifest=json.loads(manifest_bytes)
        size=manifest['size'];pieces=family['sizes'][size]['pieces']
        for role,source in pieces.items():
            svg_path=directory/(role+'.print.svg');meta_path=directory/(role+'.render.json')
            svg_bytes=svg_path.read_bytes();meta_bytes=meta_path.read_bytes();meta=json.loads(meta_bytes)
            element=ET.fromstring(svg_bytes)
            clip=next(e for e in element.iter()if e.attrib.get('id')=='cut-clip')
            cut=next(e for e in clip.iter()if e.tag.endswith('path'))
            comparison=compare_controls(cut.attrib['d'],source['cut']['segments'])
            elements={e.attrib['id']:e for e in element.iter()if'id'in e.attrib}
            normal_checks=[]
            for crossing in meta.get('crossings',[]):
                serialized=svg_subpaths(elements[crossing['svg_id']].attrib['d'])
                normal_checks.append(compare_source_normal(serialized[0]['points'],crossing['point_stitch_mm'],source['stitch']['segments']))
            errors={}
            for surface in ('cut','stitch'):
                # This independent adaptive flattening is not the renderer's
                # arclength-step sampler; keep every resulting point/segment.
                expected=LineString(svg_subpaths(_source_path(source[surface]))[0]['points'])
                actual=LineString(meta[surface+'_polygon_mm'])
                errors[surface]=discrete_boundary_hausdorff(expected,actual)
            stable=(svg_bytes==svg_path.read_bytes()and meta_bytes==meta_path.read_bytes()
                    and manifest_bytes==manifest_path.read_bytes())
            rows.append({'directory':str(directory),'size':size,'role':role,
                         'passed':comparison['passed']and all(c['passed']for c in normal_checks)and max(errors.values())<=.01 and stable,
                         'controls':comparison,'metadata_boundary_hausdorff_mm':errors,
                         'analytical_source_normal_checks':normal_checks,
                         'svg_sha256':sha256(svg_bytes),'metadata_sha256':sha256(meta_bytes),
                         'manifest_sha256':sha256(manifest_bytes),'inputs_unchanged':stable})
    family_unchanged=family_bytes==(root/'family.json').read_bytes()
    return {'schema':'apparel-source-export-qa/v1','root':str(root),
            'passed':bool(rows)and family_unchanged and design_match and all(r['passed']for r in rows),
            'selected_design_parameters_match':design_match,'family_sha256':sha256(family_bytes),
            'family_unchanged':family_unchanged,
            'functional_design_sha256':sha256(json.dumps(functional,sort_keys=True).encode()),
            'checker_sha256':sha256(Path(__file__).read_bytes()),'pieces':rows,
            'scope':'Final serialized cubic controls and metadata boundaries versus saved source family; family provenance is audited separately.'}


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--roots',type=Path,nargs='+',required=True)
    parser.add_argument('--selected-design',type=Path)
    parser.add_argument('--out',type=Path,required=True)
    args=parser.parse_args(argv);reports=[]
    for root in args.roots:
        report=audit_root(root,args.selected_design);reports.append(report)
        (root/'independent-source-export-qa.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
        print(json.dumps({'root':str(root),'passed':report['passed'],'pieces':len(report['pieces'])}),flush=True)
    summary={'schema':'apparel-source-export-batch-qa/v1','passed':all(r['passed']for r in reports),'roots':reports}
    args.out.write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8')
    return 0 if summary['passed']else 1


if __name__=='__main__':
    raise SystemExit(main())
