"""Synthetic geometry tests. No private garment coordinates are included."""
import copy
import json
import math
from pathlib import Path
import tempfile
import unittest

from apparel_vector.patterns import make_path,sample_path,paired_fraction,load_family


def square_piece():
    points=[[0,0],[100,0],[100,80],[0,80]]
    segments=[]
    for i,a in enumerate(points):
        b=points[(i+1)%4]
        segments.append(dict(start=a,control1=[a[k]+(b[k]-a[k])/3 for k in (0,1)],
                             control2=[a[k]+2*(b[k]-a[k])/3 for k in (0,1)],end=b,
                             sourceStartIndex=i,sourceEndIndex=(i+1)%4,length_mm=math.dist(a,b),straight=True))
    return dict(role="front",stitch=dict(points=points,segments=segments,orientation=1,source_record_offset=100))


class PatternGraphChecks(unittest.TestCase):
    def test_reverse_path_keeps_inward_normal_and_source_parameter(self):
        piece=square_piece()
        forward=sample_path(make_path(piece,0,1,1),.25)
        reverse=sample_path(make_path(piece,1,0,-1),.75)
        for value in (forward,reverse):
            self.assertAlmostEqual(value["point"][0],25)
            self.assertAlmostEqual(value["point"][1],0)
            self.assertEqual(value["inward"],[0,1])
            self.assertAlmostEqual(value["source_t"],.25)
        self.assertEqual(reverse["tangent"],[-1,0])

    def test_knot_mapping_preserves_unequal_intervals(self):
        seam=dict(knots=[dict(a_fraction=0,b_fraction=0),dict(a_fraction=.4,b_fraction=.6),dict(a_fraction=1,b_fraction=1)])
        self.assertAlmostEqual(paired_fraction(seam,.4),.6)
        self.assertAlmostEqual(paired_fraction(seam,.2),.3)
        self.assertAlmostEqual(paired_fraction(seam,.8,"b"),.7)
        with self.assertRaises(ValueError):
            paired_fraction(seam,.5,"invalid")

    def test_unknown_topology_is_rejected_before_profile_guessing(self):
        points=[dict(xyMm=p,flags=[5])for p in [[0,0],[10,0],[10,10],[0,10]]]
        patterns=[]
        for role in ["front","back","sleeve","neckband"]:
            patterns.append(dict(name=role,inner=dict(points=points),outer=dict(points=points),quantity=2 if role=="sleeve" else 1))
        with tempfile.TemporaryDirectory()as folder:
            path=Path(folder)/"synthetic.json"
            path.write_text(json.dumps(dict(sourceSha256="0"*64,sizes=[dict(name="BASE")],patterns=patterns)),encoding="utf-8")
            with self.assertRaisesRegex(ValueError,"Unknown or ambiguous shirt topology"):
                load_family(path)

    def test_semantic_path_wraps_without_mutating_source(self):
        piece=square_piece();before=copy.deepcopy(piece)
        path=make_path(piece,3,1,1)
        self.assertEqual(path["vertex_indices"],[3,0,1])
        self.assertAlmostEqual(path["length_mm"],180)
        self.assertEqual(piece,before)


if __name__=="__main__":
    unittest.main()
