"""Vector print output: colour bands, shared contours, normal seam entries.

All geometry is millimetres. Print and guides are separate documents. The
camera ring is rebuilt from the TARGET cut, never warped from another size.
"""
import json
import math
from pathlib import Path
from xml.sax.saxutils import escape

import contourpy
import numpy as np
from scipy.optimize import linear_sum_assignment
from shapely.geometry import LineString, Polygon, box, mapping

from . import design
from .geometry import polygon_for, curve_svg, points_svg, polygon_svg, ray_to_cut


def _lines(geometry):
    if geometry.is_empty:return []
    if geometry.geom_type in ("LineString","LinearRing"):
        p=np.asarray(geometry.coords)
        return [p] if len(p)>1 and geometry.length>.1 else []
    if hasattr(geometry,"geoms"):
        return [p for child in geometry.geoms for p in _lines(child)]
    return []


def _rdp(points,tolerance=.10):
    points=np.asarray(points)
    if len(points)<3:return points
    a,b=points[0],points[-1];delta=b-a
    if np.linalg.norm(delta)<1e-10:
        middle=len(points)//2
        return np.vstack([_rdp(points[:middle+1],tolerance)[:-1],_rdp(points[middle:],tolerance)])
    t=np.clip(((points-a)@delta)/np.dot(delta,delta),0,1)
    distance=np.linalg.norm(points-a-t[:,None]*delta,axis=1);index=int(np.argmax(distance))
    if distance[index]<=tolerance:return points[[0,-1]]
    return np.vstack([_rdp(points[:index+1],tolerance)[:-1],_rdp(points[index:],tolerance)])


def _poly_cubic(points):
    """Local cubic interpolation of a simplified smooth contour."""
    points=_rdp(points)
    if len(points)<2:return "",[]
    commands=[f"M{points[0,0]:.5f},{points[0,1]:.5f}"]
    controls=[]
    for i in range(len(points)-1):
        a,b=points[i],points[i+1]
        before=points[max(0,i-1)];after=points[min(len(points)-1,i+2)]
        c1=a+(b-before)/6;c2=b-(after-a)/6
        commands.append(f"C{c1[0]:.5f},{c1[1]:.5f} {c2[0]:.5f},{c2[1]:.5f} {b[0]:.5f},{b[1]:.5f}")
        controls.append([a.tolist(),c1.tolist(),c2.tolist(),b.tolist()])
    return " ".join(commands),controls


def _trim_from_boundary(points,crossing,max_fraction=.34):
    """Return inner remainder and a tangent-compatible connection to normal."""
    p=np.asarray(points);lengths=np.r_[0,np.cumsum(np.linalg.norm(np.diff(p,axis=0),axis=1))]
    desired=crossing['allowance_mm']+crossing['normal_band_mm']+6
    distance=min(desired,lengths[-1]*max_fraction)
    usable=distance-crossing['allowance_mm']
    if usable<1.0:
        raise ValueError(f"Not enough interior room for normal seam entry {crossing['id']}")
    band=min(crossing['normal_band_mm'],usable*.58)
    crossing['normal_band_mm']=float(band)
    stitch=np.asarray(crossing['point_stitch_mm']);normal=np.asarray(crossing['outward_normal'])
    anchor=stitch-band*normal
    crossing['inward_anchor_mm']=anchor.tolist()
    index=min(len(p)-2,max(0,int(np.searchsorted(lengths,distance)-1)))
    t=(distance-lengths[index])/max(lengths[index+1]-lengths[index],1e-12)
    start=p[index]+t*(p[index+1]-p[index]);remainder=np.vstack([start,p[index+1:]])
    tangent=start-remainder[min(2,len(remainder)-1)]
    tangent/=max(np.linalg.norm(tangent),1e-12)
    reach=max(.3,np.linalg.norm(start-anchor)*.42)
    # This connector is oriented interior -> normal anchor. At the anchor
    # its exact tangent is N_out, followed by a straight ray through stitch.
    connector=[start,start+tangent*reach,anchor-normal*reach,anchor]
    crossing['connector_controls_mm']=[v.tolist() for v in connector]
    return remainder,connector


def _connector_svg(control,reverse=False):
    c=np.asarray(control)
    if reverse:c=c[::-1]
    return f"C{c[1,0]:.5f},{c[1,1]:.5f} {c[2,0]:.5f},{c[2,1]:.5f} {c[3,0]:.5f},{c[3,1]:.5f}"


def _cuff_y(role,piece,config):
    if not role.startswith('sleeve'):return None
    points=np.asarray(piece['stitch']['points'])
    return float(points[:,1].max()-config['cuff_band_mm'])


def crossings_for_piece(role,piece,field,cut):
    result=[]
    for side in field.sides[role]:
        profile=field.profiles[side.pair_id]
        for index,level in enumerate(design.contour_levels(field.config)):
            for root_index,u in enumerate(profile.roots(level)):
                # The yellow cuff is a deliberate uninterrupted trim, so
                # omit a crossing on BOTH paired sides if either is covered.
                covered=False
                for other in field.pairs[side.pair_id].values():
                    cuff=_cuff_y(other.piece_id,other.piece,field.config)
                    if cuff is not None and other.point([u])[0][0,1]>=cuff-1:
                        covered=True
                if covered:continue
                p,t,n=side.point([u]);p,t,n=p[0],t[0],n[0]
                endpoint,allowance=ray_to_cut(p,n,cut)
                identifier=f"{side.pair_id}-{side.side}-l{index}-r{root_index}"
                result.append({'id':identifier,'pair_id':side.pair_id,'side':side.side,'u':u,
                               'crossing_id':f'l{index}-r{root_index}',
                               'level':level,'level_index':index,'piece':role,
                               'point_stitch_mm':p.tolist(),'point_cut_mm':endpoint.tolist(),
                               'tangent_stitch':t.tolist(),'outward_normal':n.tolist(),
                               'tangent_pattern':n.tolist(),'allowance_mm':allowance,
                               'normal_band_mm':field.config['normal_band_mm'],
                               'retarget_budget_mm':field.config['normal_band_mm']+field.config['transition_band_mm'],
                               'inward_anchor_mm':(p-field.config['normal_band_mm']*n).tolist(),
                               'angle_degrees':float(np.degrees(np.arccos(np.clip(abs(np.dot(t,n)),-1,1)))),
                               **design.line_style(index,field.config),
                               'style':design.line_style(index,field.config)})
    return result


def _condition_paths(paths,crossings,level_index):
    paths=[np.asarray(p) for p in paths]
    wanted=[c for c in crossings if c['level_index']==level_index]
    if not wanted:
        return [{'points':p.tolist(),'svg_d':_poly_cubic(p)[0],'closed':bool(np.linalg.norm(p[0]-p[-1])<.01)} for p in paths],[]
    ends=[]
    for i,p in enumerate(paths):
        if np.linalg.norm(p[0]-p[-1])>.05:
            ends.extend([(i,0,p[0]),(i,1,p[-1])])
    if len(ends)<len(wanted):
        raise ValueError(f"Contour level {level_index}: fewer open ends ({len(ends)}) than required seam crossings ({len(wanted)})")
    cost=np.linalg.norm(np.array([c['point_cut_mm'] for c in wanted])[:,None,:]-np.array([e[2] for e in ends])[None,:,:],axis=2)
    rows,cols=linear_sum_assignment(cost)
    assigned={}
    for row,column in zip(rows,cols):
        if cost[row,column]>wanted[row]['retarget_budget_mm']:
            raise ValueError(f"Contour endpoint too far from required seam normal: {wanted[row]['id']}, {cost[row,column]:.3f}mm")
        path_index,end,_=ends[column]
        wanted[row]['before_conditioning_endpoint_error_mm']=float(cost[row,column])
        wanted[row]['interior_path_index']=path_index
        wanted[row]['end']=end
        assigned[(path_index,end)]=wanted[row]
    output=[]
    for index,p in enumerate(paths):
        first=assigned.get((index,0));last=assigned.get((index,1));first_connector=last_connector=None
        original_length=float(np.linalg.norm(np.diff(p,axis=0),axis=1).sum())
        if first:
            p,first_connector=_trim_from_boundary(p,first,.34 if last else .7)
        if last:
            p,last_connector=_trim_from_boundary(p[::-1],last,.48 if first else .7)
            p=p[::-1]
        middle,_=_poly_cubic(p)
        if not middle:raise ValueError('Empty conditioned interior path')
        if first:
            anchor=first_connector[-1]
            d=f"M{anchor[0]:.5f},{anchor[1]:.5f} "+_connector_svg(first_connector,True)+' '+middle.split(' ',1)[1]
        else:d=middle
        if last:d+=' '+_connector_svg(last_connector)
        output.append({'points':p.tolist(),'svg_d':d,'closed':bool(np.linalg.norm(p[0]-p[-1])<.01),
                       'crossing_ids':[c['id'] for c in (first,last) if c], 'original_length_mm':original_length})
    return output,wanted


def render_piece(role,piece,field,output,grid_mm=1.5,preview_width=1100,source_paths=None):
    output=Path(output);output.mkdir(parents=True,exist_ok=True)
    config=field.config;cut=polygon_for(piece['cut'],.35);stitch=polygon_for(piece['stitch'],.35)
    outer=cut.buffer(config['camera_ring_mm'],quad_segs=20);ring=outer.difference(cut)
    left,top,right,bottom=cut.bounds;margin=6
    view=[left-margin,top-margin,right-left+2*margin,bottom-top+2*margin]
    cut_path=curve_svg(piece['cut'])
    elements=[];paths_meta=[];normal_meta=[];raw_paths_meta=[]
    cuff=_cuff_y(role,piece,config)
    art_region=cut if cuff is None else cut.intersection(box(left-100,top-100,right+100,cuff))
    if role=='neckband':
        elements.append(f'<path id="neckband-color" d="{cut_path}" fill="{config["trim_color"]}"/>')
        crossings=[]
    else:
        x=np.linspace(left-1,right+1,max(3,int(math.ceil((right-left+2)/grid_mm))+1))
        y=np.linspace(top-1,bottom+1,max(3,int(math.ceil((bottom-top+2)/grid_mm))+1))
        X,Y=np.meshgrid(x,y);xy=np.c_[X.ravel(),Y.ravel()]
        values=np.clip(field.evaluate(role,xy).reshape(X.shape),-1.6,1.05)
        cg=contourpy.contour_generator(x=x,y=y,z=values,line_type='Separate',fill_type='OuterOffset')
        # Identical colour quantization on every piece and size prevents
        # small RGB steps at a seam from independently chosen band limits.
        levels=np.linspace(-1.60001,1.05001,int(config['background_bands'])+1)
        elements.append(f'<path d="{cut_path}" fill="{design.color(float(np.median(values)),config)}"/>')
        for index,(lo,hi) in enumerate(zip(levels,levels[1:])):
            points,offsets=cg.filled(lo,hi)
            d=' '.join(points_svg(p[a:b],True) for p,offset in zip(points,offsets) for a,b in zip(offset,offset[1:]))
            if d:
                fill=design.color((lo+hi)*.5,config)
                elements.append(f'<path id="background-{index}" d="{d}" fill="{fill}" stroke="{fill}" stroke-width=".06" stroke-linejoin="round" fill-rule="evenodd"/>')
        crossings=crossings_for_piece(role,piece,field,cut)
        for index,level in enumerate(design.contour_levels(config)):
            if source_paths is None:
                raw=[p for contour in cg.lines(level) for p in _lines(LineString(contour).intersection(art_region))]
            else:
                raw=[p for path in source_paths if path['level_index']==index
                     for p in _lines(LineString(path['points']).intersection(art_region))]
            raw_paths_meta.extend({'level_index':index,'level':level,'points':p.tolist()} for p in raw)
            conditioned,normal=_condition_paths(raw,crossings,index)
            style=design.line_style(index,config)
            for path_index,path in enumerate(conditioned):
                identifier=f'art-line-{index}-{path_index}'
                elements.append(f'<path id="{identifier}" d="{path["svg_d"]}" fill="none" stroke="{style["color"]}" stroke-width="{style["width_mm"]}" stroke-linejoin="round" stroke-linecap="round"/>')
                paths_meta.append(dict(path,id=identifier,level_index=index,level=level,**style))
            for crossing in normal:
                a,b=crossing['inward_anchor_mm'],crossing['point_cut_mm'];identifier='seam-normal-'+crossing['id']
                crossing['svg_id']=identifier
                crossing['normal_segment_mm']=[a,crossing['point_stitch_mm'],b]
                d=points_svg([a,b])
                elements.append(f'<path id="{identifier}" data-pair="{crossing["pair_id"]}" data-side="{crossing["side"]}" data-u="{crossing["u"]:.12f}" d="{d}" fill="none" stroke="{style["color"]}" stroke-width="{style["width_mm"]}" stroke-linecap="butt"/>')
                normal_meta.append(crossing)
        if cuff is not None:
            elements.append(f'<path id="cuff-color" d="{polygon_svg(cut.intersection(box(left-100,cuff,right+100,bottom+100)))}" fill="{config["trim_color"]}"/>')
    # A true exterior ring: outer offset minus the exact source cut path.
    # A centred stroke would contaminate the printed seam allowance by2mm.
    ring_d=polygon_svg(outer)+' '+cut_path
    svg=[f'<svg xmlns="http://www.w3.org/2000/svg" width="{view[2]:.6f}mm" height="{view[3]:.6f}mm" viewBox="{view[0]:.6f} {view[1]:.6f} {view[2]:.6f} {view[3]:.6f}">',
         f'<title>{escape(role)} · {escape(piece["size"])} · печать, чёрная полоса4мм снаружи</title>',
         '<defs><clipPath id="cut-clip"><path d="'+cut_path+'"/></clipPath></defs>',
         '<g id="artwork" clip-path="url(#cut-clip)">',*elements,'</g>',
         f'<path id="camera-ring" d="{ring_d}" fill="#000000" fill-rule="evenodd" data-width-mm="4"/>','</svg>']
    svg_path=output/f'{role}.print.svg';svg_path.write_text('\n'.join(svg),encoding='utf-8')
    guide=[svg[0],'<title>КОНТРОЛЬ, НЕ ПЕЧАТАТЬ</title>',
           f'<path d="{cut_path}" fill="none" stroke="#dd3c26" stroke-width=".22"/>',
           f'<path d="{curve_svg(piece["stitch"])}" fill="none" stroke="#2473b8" stroke-width=".22" stroke-dasharray="2 1"/>']
    for contour in ('cut','stitch'):
        for mark in piece[contour]['notches']:
            guide.append(f'<path d="{points_svg([mark["baseMm"],mark["tipMm"]])}" fill="none" stroke="#9c319d" stroke-width=".3"/>')
    for crossing in normal_meta:
        guide.append(f'<path d="{points_svg([crossing["inward_anchor_mm"],crossing["point_cut_mm"]])}" stroke="#18a66a" stroke-width=".6"/>')
    guide.append('</svg>');(output/f'{role}.control.svg').write_text('\n'.join(guide),encoding='utf-8')
    meta={'schema':'apparel-vector-piece/v1','role':role,'size':piece['size'],'source_model':piece['model_id'],
          'svg':svg_path.name,'svg_user_unit_mm':1,'view_box':view,'camera_ring_mm':4,
          'cut_polygon_mm':np.asarray(cut.exterior.coords).tolist(),'camera_ring_geometry_geojson':mapping(ring),
          'camera_ring_polygons_mm':mapping(ring),
          'stitch_polygon_mm':np.asarray(stitch.exterior.coords).tolist(),'artwork_paths':paths_meta,'raw_artwork_paths':raw_paths_meta,'crossings':normal_meta,
          'cuff_y_mm':cuff,'overlays':[], 'status':'geometry-generated-pending-independent-qa'}
    (output/f'{role}.render.json').write_text(json.dumps(meta,ensure_ascii=False,indent=2),encoding='utf-8')
    if preview_width:
        from .preview import svg_to_png
        svg_to_png(svg_path,output/f'{role}.preview.png',width=preview_width)
    return meta
