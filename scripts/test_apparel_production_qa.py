"""Production geometry/serialized SVG checks; no experimental3D dependency."""
from pathlib import Path
import sys
import unittest
import tempfile
import json
import numpy as np
from shapely.geometry import Polygon
sys.path.insert(0,str(Path(__file__).parent))
from apparel_vector import design
from apparel_vector.production_qa import audit_camera_ring,audit_normal_crossing,audit_paired_crossings,mapped_fraction,audit_seam_knots,audit_manifest,discrete_boundary_hausdorff,svg_subpaths,audit_render_file


def geometry_path(geometry):
    """Independent polygon fixture serializer, not a production renderer."""
    polygons=[geometry]if geometry.geom_type=='Polygon'else list(geometry.geoms)
    paths=[]
    for polygon in polygons:
        for ring in [polygon.exterior,*polygon.interiors]:
            paths.append('M'+' L'.join(f'{x},{y}'for x,y in ring.coords)+' Z')
    return ' '.join(paths)


class CameraRingTests(unittest.TestCase):
    def setUp(self):
        self.cut=Polygon([(0,0),(30,0),(30,20),(0,20)])

    def test_external_ring_matches_minkowski_area(self):
        ring=self.cut.buffer(4,quad_segs=64).difference(self.cut)
        report=audit_camera_ring(self.cut,ring)
        self.assertTrue(report['passed'],report)
        self.assertAlmostEqual(ring.area,4*self.cut.length+np.pi*16,delta=.006)
        self.assertEqual(report['intrusion_area_mm2'],0)

    def test_centred_four_mm_stroke_is_rejected(self):
        centred=self.cut.buffer(2).difference(self.cut.buffer(-2))
        report=audit_camera_ring(self.cut,centred)
        self.assertFalse(report['passed'])
        self.assertGreater(report['intrusion_area_mm2'],100)

    def test_external_wrong_width_is_rejected(self):
        ring=self.cut.buffer(3.9).difference(self.cut)
        self.assertFalse(audit_camera_ring(self.cut,ring)['passed'])

    def test_concave_ring_stays_outside(self):
        cut=Polygon([(0,0),(20,0),(20,5),(5,5),(5,20),(0,20)])
        ring=cut.buffer(4,quad_segs=64).difference(cut)
        self.assertTrue(audit_camera_ring(cut,ring)['passed'])

    def test_even_odd_shell_and_hole_metadata(self):
        ring=self.cut.buffer(4,quad_segs=64).difference(self.cut)
        rings=[list(ring.exterior.coords)]+[list(r.coords)for r in ring.interiors]
        self.assertTrue(audit_camera_ring(list(self.cut.exterior.coords),rings)['passed'])

    def test_indexed_hausdorff_matches_geos_without_decimation(self):
        rng=np.random.default_rng(42)
        for _ in range(12):
            from shapely.geometry import MultiPoint
            a=MultiPoint(rng.normal(size=(15,2))*20).convex_hull.buffer(.8,quad_segs=8)
            b=MultiPoint(rng.normal(size=(15,2))*20).convex_hull.buffer(.5,quad_segs=8)
            aa=a.buffer(4,quad_segs=8).difference(a).boundary
            bb=b.buffer(4,quad_segs=8).difference(b).boundary
            self.assertAlmostEqual(discrete_boundary_hausdorff(aa,bb),aa.hausdorff_distance(bb),places=11)


class SeamNormalTests(unittest.TestCase):
    @staticmethod
    def crossing(**updates):
        value={'pair_id':'side','side':'a','u':.4,'level':.2,'color':'#ffffff','width_mm':1.,
               'point_stitch_mm':[0,40],'point_cut_mm':[-7,40],'inward_anchor_mm':[14,40],
               'tangent_stitch':[0,1],'tangent_pattern':[-1,0],
               'normal_segment_mm':[[14,40],[0,40],[-7,40]]}
        value.update(updates);return value

    def test_normal_ray_uses_actual_variable_allowance(self):
        for width in (7,25):
            cut=Polygon([(-width,0),(60,0),(60,100),(-width,100)])
            c=self.crossing(point_cut_mm=[-width,40],normal_segment_mm=[[14,40],[0,40],[-width,40]])
            self.assertTrue(audit_normal_crossing(c,cut=cut)['passed'])

    def test_wrong_angle_is_rejected(self):
        self.assertFalse(audit_normal_crossing(self.crossing(tangent_pattern=[1,1]))['passed'])

    def test_bent_allowance_is_rejected(self):
        c=self.crossing(normal_segment_mm=[[0,40],[-3,41],[-7,40]])
        self.assertFalse(audit_normal_crossing(c)['passed'])

    def test_notch_ease_mapping_is_not_same_percentage(self):
        knots=[{'a_fraction':0,'b_fraction':0},{'a_fraction':.4,'b_fraction':.6},{'a_fraction':1,'b_fraction':1}]
        self.assertAlmostEqual(mapped_fraction(knots,.4),.6)
        self.assertAlmostEqual(mapped_fraction(knots,.6,'b'),.4)
        self.assertAlmostEqual(mapped_fraction(knots,.2),.3)
        seam={'id':'cap','a':{'length_mm':100},'b':{'length_mm':120},'ease_mm':20,'knots':knots}
        self.assertTrue(audit_seam_knots(seam)['passed'])
        seam['ease_mm']=-20
        self.assertFalse(audit_seam_knots(seam)['passed'])

    def test_paired_crossing_checks_parameter_and_color(self):
        a=self.crossing();b=self.crossing(side='b')
        self.assertTrue(audit_paired_crossings([a,b])['passed'])
        self.assertFalse(audit_paired_crossings([a,self.crossing(side='b',u=.5)])['passed'])
        self.assertFalse(audit_paired_crossings([a,self.crossing(side='b',color='#00ffff')])['passed'])

    def test_positive_affine_jacobian_does_not_preserve_90degrees(self):
        matrix=np.array([[2.,.4],[0.,1.]])
        tangent=np.array([1.,1.]);normal=np.array([1.,-1.])
        self.assertGreater(np.linalg.det(matrix),0)
        c=self.crossing(tangent_stitch=(matrix@tangent).tolist(),tangent_pattern=(matrix@normal).tolist())
        self.assertFalse(audit_normal_crossing(c)['passed'])

    def test_empty_manifest_is_not_a_pass(self):
        self.assertFalse(audit_manifest({})['passed'])


class MasterFieldTests(unittest.TestCase):
    def test_svg_cubic_is_read_from_serialized_coordinates(self):
        traces=svg_subpaths('M0,0 C0,10 10,10 10,0 L0,0 Z')
        self.assertEqual(len(traces),1);self.assertTrue(traces[0]['closed'])
        self.assertEqual(traces[0]['segments'][0]['kind'],'C')
        np.testing.assert_array_equal(traces[0]['segments'][0]['control2'],[10,10])
    def test_field_is_periodic_across_atan_branch(self):
        u=np.array([-.5,-.4,0,.4,.5]);v=np.array([0,.2,.4,.6,.8])
        np.testing.assert_allclose(design.potential(u,v),design.potential(u+1,v),atol=2e-15)

class SerializedRendererTests(unittest.TestCase):
    def fixture(self,directory):
        root=Path(directory);cut=Polygon([(-7,-7),(57,-7),(57,107),(-7,107)])
        stitch=Polygon([(0,0),(50,0),(50,100),(0,100)])
        ring=cut.buffer(4,quad_segs=64).difference(cut)
        crossings=[
            {'id':'p-a-l0-r0','pair_id':'p','side':'a','u':.2,'level':0,'level_index':0,
             'point_stitch_mm':[0,20],'point_cut_mm':[-7,20],'inward_anchor_mm':[10,20],
             'tangent_stitch':[0,1],'tangent_pattern':[-1,0],'style':{'color':'#ffffff','width_mm':1},
             'svg_id':'seam-normal-p','interior_path_index':0,'end':0},
            {'id':'q-a-l1-r0','pair_id':'q','side':'a','u':.5,'level':1,'level_index':1,
             'point_stitch_mm':[30,100],'point_cut_mm':[30,107],'inward_anchor_mm':[30,90],
             'tangent_stitch':[1,0],'tangent_pattern':[0,1],'style':{'color':'#ffffff','width_mm':1},
             'svg_id':'seam-normal-q','interior_path_index':0,'end':0}]
        metadata={'role':'front','cut_polygon_mm':list(cut.exterior.coords),'stitch_polygon_mm':list(stitch.exterior.coords),
                  'camera_ring_mm':4,'camera_ring_geometry_geojson':ring.__geo_interface__,'crossings':crossings,
                  'artwork_paths':[{'id':'art-line-0-0','crossing_ids':['p-a-l0-r0']},{'id':'art-line-1-0','crossing_ids':['q-a-l1-r0']}]}
        (root/'front.render.json').write_text(json.dumps(metadata),encoding='utf-8')
        svg=f'''<svg xmlns="http://www.w3.org/2000/svg" width="84mm" height="134mm" viewBox="-12 -12 84 134">
<defs><clipPath id="cut-clip"><path d="{geometry_path(cut)}"/></clipPath></defs>
<path id="art-line-0-0" d="M10,20 C12,20 18,18 20,18" stroke="#ffffff" fill="none"/>
<path id="art-line-1-0" d="M30,90 C30,88 28,82 28,80" stroke="#ffffff" fill="none"/>
<path id="seam-normal-p" data-pair="p" data-side="a" data-u=".2" d="M10,20 L-7,20" stroke="#ffffff" stroke-width="1" fill="none"/>
<path id="seam-normal-q" data-pair="q" data-side="a" data-u=".5" d="M30,90 L30,107" stroke="#ffffff" stroke-width="1" fill="none"/>
<path id="camera-ring" d="{geometry_path(ring)}" fill="#000000" fill-rule="evenodd"/>
</svg>'''
        (root/'front.print.svg').write_text(svg,encoding='utf-8')
        return root/'front.render.json',root/'front.print.svg'

    def test_level_local_path_indices_use_crossing_ids(self):
        with tempfile.TemporaryDirectory()as directory:
            metadata,_=self.fixture(directory)
            report=audit_render_file(metadata)
            self.assertTrue(report['passed'],report)
            self.assertLess(report['maximum_normal_interior_join_angle_deg'],1e-8)

    def test_detached_interior_curve_is_rejected(self):
        with tempfile.TemporaryDirectory()as directory:
            metadata,svg=self.fixture(directory)
            svg.write_text(svg.read_text().replace('M10,20 C12,20','M12,20 C14,20'),encoding='utf-8')
            report=audit_render_file(metadata)
            self.assertFalse(report['passed'])
            self.assertTrue(any('detached'in f for c in report['crossing_checks']for f in c['failures']))

    def test_actual_serialized_stroke_style_is_checked(self):
        with tempfile.TemporaryDirectory()as directory:
            metadata,svg=self.fixture(directory)
            svg.write_text(svg.read_text().replace('d="M10,20 L-7,20" stroke="#ffffff"','d="M10,20 L-7,20" stroke="#ff0000"'),encoding='utf-8')
            report=audit_render_file(metadata)
            self.assertFalse(report['passed'])
            self.assertTrue(any('style'in f for c in report['crossing_checks']for f in c['failures']))


if __name__=='__main__':unittest.main()
