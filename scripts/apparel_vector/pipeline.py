"""Repeatable local build: load a pattern family, render sizes, audit exports."""
import copy
from datetime import datetime
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import shutil
import sys
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image,ImageDraw,ImageFont

from . import design
from .patterns import load_family
from .field import GarmentField
from .grade_warp import build_warp
from .render import render_piece
from .production_qa import audit_manifest,audit_render_directory
from .source_export_qa import compare_controls


def _module(name,filename):
    script=Path(__file__).parents[1]/filename
    spec=importlib.util.spec_from_file_location(name,script)
    module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
    return module


def family_from_source(source,output,profile=None):
    source=Path(source)
    if source.suffix.lower()=='.json':
        value=json.loads(source.read_text(encoding='utf-8-sig'))
        if value.get('schema')=='apparel-pattern-family/v1':return value
        return load_family(source,overrides=profile)
    if source.suffix.lower() not in ('.dsn','.pds'):
        raise ValueError('Выберите DSN или подготовленное JSON-семейство лекал')
    source_dir=Path(output)/'_source';source_dir.mkdir(parents=True,exist_ok=True)
    raw=source.read_bytes();end=raw.index(b'@ End')+5
    sys.path.insert(0,str(Path(__file__).parents[1]))
    legacy=_module('vector_legacy_dsn','inspect-optitex-dsn.py')
    sizes=legacy.metadata(raw[:end].decode('cp1251'))['sizes']
    if len(sizes)>1:
        reader=_module('vector_multisize_dsn','inspect-optitex-dsn-multisize.py')
        info,preview=reader.extract(source);reader.export(info,preview,source_dir)
    else:
        info=legacy.inspect(source,source_dir)
    if source.read_bytes()!=raw:raise ValueError('Исходный файл изменился во время чтения')
    return load_family(source_dir/'inspection.json',overrides=profile)


def _font(size):
    for path in ('C:/Windows/Fonts/segoeui.ttf','C:/Windows/Fonts/arial.ttf'):
        if Path(path).exists():return ImageFont.truetype(path,size)
    return ImageFont.load_default()


def contact_sheet(folders,destination,title):
    roles=['front','back','sleeve_right','sleeve_left','neckband']
    cell_w,cell_h=420,630
    rows=len(folders);image=Image.new('RGB',(cell_w*5,rows*cell_h+65),'white');draw=ImageDraw.Draw(image)
    draw.text((20,12),title,font=_font(23),fill='#173e59')
    labels={'front':'Перед','back':'Спинка','sleeve_right':'Правый рукав','sleeve_left':'Левый рукав','neckband':'Планка горловины'}
    for row,(label,folder) in enumerate(folders):
        for column,role in enumerate(roles):
            path=Path(folder)/f'{role}.preview.png'
            if not path.exists():continue
            preview=Image.open(path).convert('RGB');preview.thumbnail((cell_w-18,cell_h-60))
            x=column*cell_w+(cell_w-preview.width)//2;y=65+row*cell_h+45
            image.paste(preview,(x,y));draw.text((column*cell_w+12,65+row*cell_h+10),f'{label} · {labels[role]}',font=_font(17),fill='#333333')
    image.save(destination)


def seam_proof(size,metadata,folder,title):
    """Sample the actual rasterized SVG on both sides of each stitch seam."""
    pieces={p['role']:p for p in metadata};images={}
    for role,meta in pieces.items():
        image=Image.open(Path(folder)/f'{role}.preview.png').convert('RGB')
        images[role]=(np.asarray(image),meta['view_box'])
    pairs=[s for s in size['seams'] if s['kind']!='neckband_end']
    width,row_h=1050,110;result=Image.new('RGB',(width,len(pairs)*row_h+70),'white');draw=ImageDraw.Draw(result)
    draw.text((15,10),title,font=_font(21),fill='#173e59')
    from .geometry import SeamSide
    statistics=[]
    for index,seam in enumerate(pairs):
        strips=[]
        for side in ('a','b'):
            role=seam[side]['piece'];curve=SeamSide(size['pieces'][role],seam[side],seam['knots'],side,seam['id'])
            u=np.linspace(0,1,950);p,_,n=curve.point(u)
            samples=p[None,:,:]+np.linspace(-5,5,20)[:,None,None]*n[None,:,:]
            pixels,view=images[role];h,w=pixels.shape[:2]
            x=np.clip(np.rint((samples[:,:,0]-view[0])/view[2]*(w-1)).astype(int),0,w-1)
            y=np.clip(np.rint((samples[:,:,1]-view[1])/view[3]*(h-1)).astype(int),0,h-1)
            strip=pixels[y,x];strips.append(strip)
        y=70+index*row_h;draw.text((15,y),seam['id']+f" · разница длин {seam['ease_mm']:+.2f} мм",font=_font(15),fill='#333333')
        result.paste(Image.fromarray(strips[0]),(65,y+27));result.paste(Image.fromarray(strips[1]),(65,y+51))
        error=np.abs(strips[0].astype(float)-strips[1].astype(float))
        statistics.append({'pair_id':seam['id'],'sampled_svg_rgb_mean_difference':float(error.mean()),'sampled_svg_rgb_p95_difference':float(np.percentile(error,95)),
                           'note':'Raster sampling includes antialias and local shape; use vector endpoint/normal checks for exact geometry.'})
    result.save(Path(folder)/'seam-proof.png')
    return statistics


def build(source,output,method='both',sizes='all',design_path=None,profile=None,grid_mm=1.5,preview_width=800):
    output=Path(output)
    if output.exists() and any(output.iterdir()):
        output=output/('build-'+datetime.now().strftime('%Y%m%d-%H%M%S-%f'))
    output.mkdir(parents=True,exist_ok=True)
    config=design.load_design(design_path)
    print('Чтение лекал…',flush=True)
    family=family_from_source(source,output,profile)
    if len(family['size_order'])>32:raise ValueError('Одна сборка поддерживает до32размеров')
    for size in family['sizes'].values():
        for piece in size['pieces'].values():
            if max(piece['width_mm'],piece['height_mm'])>1500 or min(piece['width_mm'],piece['height_mm'])<10:
                raise ValueError('Проверьте масштаб: габариты лекала вне диапазона10..1500мм')
    (output/'family.json').write_text(json.dumps(family,ensure_ascii=False,indent=2),encoding='utf-8')
    design.save_design(output/'master-design.json',config)
    selected=family['size_order'] if sizes=='all' else [v.strip() for v in sizes.split(',') if v.strip()]
    if not selected or len(set(selected))!=len(selected) or any(v not in family['sizes'] for v in selected):
        raise ValueError('Выбран неизвестный или повторяющийся размер')
    if method not in ('semantic','graded','both'):raise ValueError('Unknown render method')
    base=family.get('base_size') or selected[0]
    base_field=GarmentField(family['sizes'][base],config)
    methods=['semantic','graded'] if method=='both' else [method]
    # A true base vector original is saved for subsequent size propagation.
    base_raw={};base_folder=output/'base-original'/base
    print('Построение базового оригинала '+base,flush=True)
    for role,piece in family['sizes'][base]['pieces'].items():
        meta=render_piece(role,piece,base_field,base_folder,grid_mm=grid_mm,preview_width=preview_width)
        base_raw[role]=meta['raw_artwork_paths']
    builds=[];sheets=[]
    for mode in methods:
        for size_name in selected:
            print(f'{mode} · {size_name}',flush=True)
            size=family['sizes'][size_name];target_folder=output/mode/size_name
            warps={};inverse={}
            if mode=='graded':
                for role,piece in size['pieces'].items():
                    base_piece=family['sizes'][base]['pieces'][role]
                    warps[role]=build_warp(base_piece,piece)
                    inverse[role]=warps[role].inverse()
            field=GarmentField(size,config,profiles=base_field.profiles,
                               inverse_warps=inverse,base_field=base_field if mode=='graded' else None)
            metadata=[]
            for role,piece in size['pieces'].items():
                print('  '+role,flush=True)
                paths=[warps[role].map_path(path) for path in base_raw[role]] if mode=='graded' and role!='neckband' else None
                metadata.append(render_piece(role,piece,field,target_folder,grid_mm=grid_mm,preview_width=preview_width,source_paths=paths))
            manifest={'schema':'apparel-vector-set/v1','model_id':family['model_id'],'size':size_name,'method':mode,
                      'base_size':base,'pieces':metadata,'seams':size['seams'],
                      'warp_metrics':{role:warp.metrics for role,warp in warps.items()},'overlays':[]}
            report=audit_manifest(manifest)
            (target_folder/'production-manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
            (target_folder/'geometry-qa.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
            if not report['passed']:
                failures=report['failures']+[str(p) for p in report['piece_checks'] if not p['passed']]
                raise ValueError('Геометрическая проверка комплекта не пройдена: '+str(failures)[:1500])
            serialized=audit_render_directory(target_folder)
            source_checks=[]
            for role,piece in size['pieces'].items():
                document=ET.parse(target_folder/(role+'.print.svg')).getroot()
                clip=next(node for node in document.iter() if node.attrib.get('id')=='cut-clip')
                path=next(node for node in clip.iter() if node.tag.endswith('path'))
                source_checks.append(dict(role=role,**compare_controls(path.attrib['d'],piece['cut']['segments'])))
            serialized['source_cut_control_checks']=source_checks
            serialized['passed']=serialized['passed'] and all(row['passed'] for row in source_checks)
            (target_folder/'serialized-qa.json').write_text(json.dumps(serialized,ensure_ascii=False,indent=2),encoding='utf-8')
            if not serialized['passed']:
                raise ValueError('Проверка сохранённых SVG не пройдена; комплект не помечен готовым')
            proof=seam_proof(size,metadata,target_folder,f'{mode} · {size_name}: фактические SVG вдоль парных швов')
            (target_folder/'raster-proof-statistics.json').write_text(json.dumps(proof,ensure_ascii=False,indent=2),encoding='utf-8')
            builds.append({'method':mode,'size':size_name,'directory':str(target_folder.relative_to(output)),'geometry_passed':True,
                           'paired_crossings':report['paired_crossing_check']['paired_crossings']})
            if size_name==base or len(selected)==1:sheets.append((mode+' · '+size_name,target_folder))
    if not sheets:sheets=[(builds[0]['method']+' · '+builds[0]['size'],output/builds[0]['directory'])]
    contact_sheet(sheets,output/'control-preview.png','Векторный фон по своим лекалам · чёрная полоса4мм снаружи')
    result={'schema':'apparel-vector-build/v1','completed':True,'output':str(output.resolve()),'model_id':family['model_id'],
            'source':family['source'],'master_design':config,'base_size':base,'sizes':selected,'builds':builds,
            'all_geometry_checks_passed':True,'scope':'File geometry validated; camera hardware, Corel import and sewing fit not tested through UI.',
            'limitations':['Seam graph inferred from profiles and original notches; original sewing instructions were not decoded.',
                           'The 3D alternative remains an experiment; this build uses explicit target2D stitch normals.',
                           'Collar is retained separately with solid trim; folding construction must be checked before cutting.']}
    (output/'complete.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    readme='''ГОТОВЫЕ ВЕКТОРНЫЕ ПРИНТЫ

Файлы *.print.svg предназначены для печати: фон, линии и внешняя чёрная полоса 4 мм.
Файлы *.control.svg и *.preview.png предназначены для проверки.
Размеры SVG заданы в миллиметрах, 1:1. При импорте в Corel не масштабировать.
Номер, флаг, фамилия и логотипы отсутствуют — добавьте их поверх самостоятельно.

Папка base-original содержит векторный оригинал базового размера.
graded: перенос этого оригинала по фактической градации, затем коррекция возле швов.
semantic: пересчёт того же параметрического рисунка по целевым лекалам и швам.

В каждом комплекте seam-proof.png показывает фактические SVG вдоль парных швов.
geometry-qa.json содержит проверки нормалей, чёрной полосы и соответствий.
Исходные надсечки и линии стачивания сохранены в отдельных контрольных SVG.

Линии пересекают стачивание по нормали и продолжаются прямо через припуск.
Чёрная полоса целиком снаружи реза; её внутренний край совпадает с резом.
Полоса и нормали построены заново на каждом целевом лекале.
При посадке соответствие между контрольными метками учитывает разницу длин.
Планка горловины сохранена отдельно с однотонной отделкой.

Перед производством нужны пробная печать и проверка камеры и пошива.
Управление ПК и живой импорт в Corel при разработке не использовались.
'''
    (output/'README-ru.txt').write_text(readme,encoding='utf-8-sig')
    print('ГОТОВО '+str(output.resolve()),flush=True)
    return result
