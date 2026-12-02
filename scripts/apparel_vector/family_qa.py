"""Independent provenance, mirrored-frame and notch/seam checks of a family."""
from __future__ import annotations
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import numpy as np


def _point(segment,t):
    t=np.asarray(t,dtype=float);u=1-t
    a,b,c,d=(np.asarray(segment[k],dtype=float)for k in('start','control1','control2','end'))
    return u[...,None]**3*a+3*(u*u*t)[...,None]*b+3*(u*t*t)[...,None]*c+t[...,None]**3*d


def path_point(path,fraction):
    distance=float(np.clip(fraction,0,1))*path['length_mm']
    step=next((x for x in path['segments']if distance<=x['start_length_mm']+x['length_mm']+1e-10),path['segments'][-1])
    local=np.clip((distance-step['start_length_mm'])/step['length_mm'],0,1)
    t=np.linspace(0,1,1025);p=_point(step['bezier'],t)
    lengths=np.r_[0,np.cumsum(np.linalg.norm(np.diff(p,axis=0),axis=1))]
    return _point(step['bezier'],float(np.interp(local*lengths[-1],lengths,t)))


def audit_family(family_path,inspection_path=None,tolerance_mm=1e-7):
    family_path=Path(family_path);family_bytes=family_path.read_bytes();family=json.loads(family_bytes.decode('utf-8'))
    source_path=Path(inspection_path or family['source']['inspection_path'])
    source_bytes=source_path.read_bytes();source=json.loads(source_bytes.decode('utf-8'))
    records={int(r['offset']):r for r in source['contourRecords']};marks={int(n['offset']):n for n in source['cachedNotches']}
    failures=[];warnings=[];piece_checks=[];seam_checks=[];joint_checks=[]
    actual_source_hash=hashlib.sha256(source_bytes).hexdigest()
    if family['source'].get('inspection_sha256')!=actual_source_hash:warnings.append('Inspection JSON hash changed; raw geometry is checked independently below')
    if family['source'].get('source_sha256')!=source.get('sourceSha256'):failures.append('Raw source fingerprint does not match the family')
    for size,garment in family['sizes'].items():
        quantities=defaultdict(int);source_quantity={}
        for role,piece in garment['pieces'].items():
            matrix=np.asarray(piece['source_transform'],dtype=float);linear=matrix[:,:2]
            rigid_error=float(np.max(np.abs(linear@linear.T-np.eye(2))))
            if rigid_error>1e-12 or abs(abs(np.linalg.det(linear))-1)>1e-12:failures.append(f'{size}/{role}: source frame scales or shears geometry')
            errors=[];curve_errors=[];notch_errors=[];flags_match=True
            for boundary in('cut','stitch'):
                contour=piece[boundary];record=records[int(contour['source_record_offset'])]
                raw=np.asarray([p['xyMm']for p in record['points']]);expected=raw@linear.T+matrix[:,2]
                observed=np.asarray(contour['points'])
                if observed.shape!=expected.shape:failures.append(f'{size}/{role}/{boundary}: source vertex count differs');continue
                errors.extend(np.linalg.norm(expected-observed,axis=1).tolist())
                if contour['vertex_flags']!=[p['flags']for p in record['points']]:flags_match=False
                source_segments={s['sourceStartIndex']:s for s in record['spline']['segments']}
                if len(contour['segments'])!=len(source_segments):failures.append(f'{size}/{role}/{boundary}: cubic segment coverage differs')
                for segment in contour['segments']:
                    original=source_segments[segment['sourceStartIndex']]
                    controls=np.asarray([original[k]for k in('start','control1','control2','end')])@linear.T+matrix[:,2]
                    target=np.asarray([segment[k]for k in('start','control1','control2','end')])
                    curve_errors.extend(np.linalg.norm(controls-target,axis=1).tolist())
                expected_marks={i for i,n in marks.items()if n['contourRecordOffset']==record['offset']}
                observed_marks={int(n['source_notch_offset'])for n in contour['notches']}
                if expected_marks!=observed_marks:failures.append(f'{size}/{role}/{boundary}: original notch set differs')
                for notch in contour['notches']:
                    original=marks[int(notch['source_notch_offset'])]
                    controls=np.asarray([original['baseMm'],original['tipMm']])@linear.T+matrix[:,2]
                    target=np.asarray([notch['baseMm'],notch['tipMm']])
                    notch_errors.extend(np.linalg.norm(controls-target,axis=1).tolist())
                    if notch['contourVertexIndex']!=original['contourVertexIndex']:failures.append(f'{size}/{role}: notch source vertex changed')
            result={'size':size,'role':role,'rigid_frame_error':rigid_error,'maximum_source_vertex_error_mm':max(errors,default=0),
                    'maximum_source_cubic_control_error_mm':max(curve_errors,default=0),'maximum_source_notch_error_mm':max(notch_errors,default=0),'source_flags_preserved':flags_match}
            result['passed']=max(result[k]for k in('maximum_source_vertex_error_mm','maximum_source_cubic_control_error_mm','maximum_source_notch_error_mm'))<=tolerance_mm and flags_match
            piece_checks.append(result)
            if not result['passed']:failures.append(f'{size}/{role}: original geometry/provenance changed')
            key=piece['stitch']['source_record_offset'];quantities[key]+=int(piece['quantity']);source_quantity[key]=int(piece['source_quantity'])
        if any(quantities[k]!=v for k,v in source_quantity.items()):failures.append(f'{size}: source manufacturing quantity was not preserved')
        nodes=garment.get('graph',{}).get('nodes',{})
        for seam in garment['seams']:
            own=[];maximum_anchor_error=0.;maximum_path_control_error=0.
            la,lb=seam['a']['length_mm'],seam['b']['length_mm']
            if abs(seam['ease_mm']-(lb-la))>1e-6:own.append('Ease sign or length differs from source arcs')
            if abs(sum(x['ease_mm']for x in seam.get('intervals',[]))-(lb-la))>1e-6:own.append('Notch interval ease does not sum to seam ease')
            knots=seam['knots']
            for side in('a','b'):
                path=seam[side];piece=garment['pieces'][path['piece']];contour=piece['stitch']
                if path['source_record_offset']!=contour['source_record_offset']:own.append('Path source record differs from its piece')
                fractions=[k[side+'_fraction']for k in knots]
                if abs(fractions[0])>1e-8 or abs(fractions[-1]-1)>1e-8 or np.any(np.diff(fractions)<=0):own.append('Knot order/endpoints invalid')
                segment_table={s['sourceStartIndex']:s for s in contour['segments']}
                for step in path['segments']:
                    original=segment_table[step['source_start_index']]
                    controls=np.asarray([original[k]for k in('start','control1','control2','end')])
                    if step['reverse']:controls=controls[::-1]
                    actual=np.asarray([step['bezier'][k]for k in('start','control1','control2','end')])
                    maximum_path_control_error=max(maximum_path_control_error,float(np.linalg.norm(controls-actual,axis=1).max()))
                for knot in knots:
                    expected=np.asarray(contour['points'][knot[side+'_vertex']])
                    observed=path_point(path,knot[side+'_fraction'])
                    maximum_anchor_error=max(maximum_anchor_error,float(np.linalg.norm(observed-expected)))
                    references=knot.get(side+'_source_notch_offsets',[])
                    if knot['label']not in('start','end')and seam['kind']in('cap_front','cap_back')and not references:own.append('Cap interior knot has no original notch provenance')
                    for offset in references:
                        local=next((n for n in contour['notches']if n['source_notch_offset']==offset),None)
                        if local is None:own.append('Knot references a missing source notch')
                        elif np.linalg.norm(np.asarray(local['baseMm'])-expected)>.05:own.append('Knot vertex does not coincide with original notch')
                    joint=knot.get('joint_id')
                    if joint in nodes and not any(m['piece']==path['piece']and m['vertex_index']==knot[side+'_vertex']for m in nodes[joint]['members']):own.append('Graph junction does not contain its seam endpoint/notch')
            if maximum_anchor_error>.005 or maximum_path_control_error>tolerance_mm:own.append('Seam curve direction or exact notch position changed')
            seam_checks.append({'size':size,'id':seam['id'],'kind':seam['kind'],'passed':not own,'failures':own,
                                'maximum_knot_vertex_error_mm':maximum_anchor_error,'maximum_path_control_error_mm':maximum_path_control_error,
                                'ease_mm':seam['ease_mm'],'knot_count':len(knots)})
            failures.extend(f'{size}/{seam["id"]}: {message}'for message in own)
        for node in nodes.values():
            error=max((float(np.linalg.norm(np.asarray(member['point'])-garment['pieces'][member['piece']]['stitch']['points'][member['vertex_index']]))for member in node['members']),default=0)
            joint_checks.append({'size':size,'id':node['id'],'members':len(node['members']),'maximum_member_coordinate_error_mm':error})
            if error>tolerance_mm:failures.append(f'{size}/{node["id"]}: graph point changed')
    return {'schema':'apparel-independent-family-provenance-qa/v1','passed':not failures,'failures':failures,'warnings':warnings,
            'family_sha256':hashlib.sha256(family_bytes).hexdigest(),'inspection_sha256':actual_source_hash,
            'model_id':family['model_id'],'sizes':family['size_order'],'piece_checks':piece_checks,'seam_checks':seam_checks,'joint_checks':joint_checks,
            'scope':'Exact source vertices/cubic controls/notches, rigid mirrored coordinate frames, source quantities and inferred graph consistency; original sewing bindings remain inferred'}


def main(argv=None):
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--family',type=Path,required=True);parser.add_argument('--inspection',type=Path);parser.add_argument('--out',type=Path,required=True)
    args=parser.parse_args(argv);report=audit_family(args.family,args.inspection)
    args.out.parent.mkdir(parents=True,exist_ok=True);args.out.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({k:report[k]for k in('passed','model_id','sizes','failures','warnings')},ensure_ascii=False))
    return 0 if report['passed'] else 1


if __name__=='__main__':raise SystemExit(main())
