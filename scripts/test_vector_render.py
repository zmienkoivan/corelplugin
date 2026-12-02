"""Synthetic end-to-end vector producer checks; no UI or private patterns."""
import copy
import json
from pathlib import Path
import re
import tempfile
import unittest
import xml.etree.ElementTree as ET
import numpy as np
from shapely.geometry import Polygon,shape
from apparel_vector import design
from apparel_vector.field import GarmentField
from apparel_vector.render import render_piece


def contour(points):
    segments=[]
    for i,(a,b) in enumerate(zip(points,points[1:]+points[:1])):
        a,b=np.array(a,dtype=float),np.array(b,dtype=float)
        segments.append({'sourceStartIndex':i,'sourceEndIndex':(i+1)%len(points),'start':a.tolist(),
                         'control1':(a+(b-a)/3).tolist(),'control2':(a+2*(b-a)/3).tolist(),'end':b.tolist()})
    return {'points':points,'segments':segments,'notches':[]}


def example():
    pieces={role:{'role':role,'size':'M','model_id':'synthetic','cut':contour([[0,0],[120,0],[120,180],[0,180]]),
                  'stitch':contour([[7,10],[113,10],[113,170],[7,170]])} for role in ('front','back')}
    seam={'id':'synthetic-side','kind':'side','a':{'piece':'front','start_vertex':3,'end_vertex':0,'direction':1,'length_mm':160},
          'b':{'piece':'back','start_vertex':2,'end_vertex':1,'direction':-1,'length_mm':160},'ease_mm':0,
          'knots':[{'a_fraction':0,'b_fraction':0,'joint_id':'hem'},{'a_fraction':1,'b_fraction':1,'joint_id':'top'}]}
    nodes={'hem':{'members':[{'piece':'front','point':[7,170]},{'piece':'back','point':[113,170]}]},
           'top':{'members':[{'piece':'front','point':[7,10]},{'piece':'back','point':[113,10]}]}}
    return {'pieces':pieces,'seams':[seam],'graph':{'nodes':nodes}}


class RenderChecks(unittest.TestCase):
    def test_serialized_normal_and_external_ring(self):
        size=example();field=GarmentField(size)
        with tempfile.TemporaryDirectory() as directory:
            meta=render_piece('front',size['pieces']['front'],field,directory,grid_mm=2,preview_width=0)
            self.assertGreater(len(meta['crossings']),3)
            ring=shape(meta['camera_ring_polygons_mm']);cut=Polygon(meta['cut_polygon_mm'])
            self.assertLess(ring.intersection(cut).area,1e-10)
            self.assertLess(ring.boundary.hausdorff_distance(cut.buffer(4,quad_segs=64).difference(cut).boundary),.01)
            root=ET.parse(Path(directory)/'front.print.svg').getroot()
            self.assertEqual(root.attrib['width'],'132.000000mm')
            actual={node.attrib.get('id'):node for node in root.iter()}
            for crossing in meta['crossings']:
                path=actual[crossing['svg_id']]
                values=np.array([float(v) for v in re.findall(r'[-+]?\d+(?:\.\d+)?',path.attrib['d'])]).reshape(-1,2)
                direction=values[-1]-values[0];direction/=np.linalg.norm(direction)
                self.assertLess(abs(np.dot(direction,crossing['tangent_stitch'])),1e-7)
                self.assertEqual(path.attrib['stroke'],crossing['color'])
                self.assertAlmostEqual(float(path.attrib['stroke-width']),crossing['width_mm'])
            self.assertFalse(any(node.tag.endswith('text')or node.tag.endswith('image')for node in root.iter()))

    def test_missing_contour_connections_stop_the_export(self):
        size=example();field=GarmentField(size)
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaisesRegex(ValueError,'fewer open ends'):
                render_piece('front',size['pieces']['front'],field,directory,grid_mm=3,preview_width=0,source_paths=[])
            self.assertFalse((Path(directory)/'front.print.svg').exists())

    def test_invalid_design_does_not_allocate_unbounded_vectors(self):
        for change in ({'background_bands':100000000},{'wave_amplitude':float('nan')},{'camera_ring_mm':2}):
            with self.subTest(change=change),tempfile.TemporaryDirectory() as directory:
                path=Path(directory)/'design.json';path.write_text(json.dumps(change),encoding='utf-8')
                with self.assertRaises(ValueError):design.load_design(path)


if __name__=='__main__':unittest.main()
