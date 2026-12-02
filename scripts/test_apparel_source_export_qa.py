"""Final SVG provenance tests: controls, millimetres and unexpected edges."""
import unittest
from scripts.apparel_vector.source_export_qa import compare_controls,compare_source_normal


class SourceExportTests(unittest.TestCase):
    def setUp(self):
        self.source=[dict(start=[0,0],control1=[8,0],control2=[12,10],end=[0,0])]

    def test_exact_cubic_passes(self):
        self.assertTrue(compare_controls('M0,0 C8,0 12,10 0,0 Z',self.source)['passed'])

    def test_one_control_changed_fails_even_with_same_endpoints(self):
        self.assertFalse(compare_controls('M0,0 C8,0 12,10.01 0,0 Z',self.source)['passed'])

    def test_added_linear_cut_edge_fails(self):
        self.assertFalse(compare_controls('M0,0 C8,0 12,10 0,0 L1,0 Z',self.source)['passed'])

    def test_rounding_below_one_micron_passes(self):
        self.assertTrue(compare_controls('M0,0 C8.0000004,0 12,10 0,0 Z',self.source)['passed'])

    def test_exact_source_normal_passes(self):
        source=[dict(start=[0,0],control1=[3,0],control2=[7,0],end=[10,0],sourceStartIndex=0)]
        self.assertTrue(compare_source_normal([[5,-2],[5,2]],[5,0],source)['passed'])

    def test_wrong_angle_fails_against_source_derivative(self):
        source=[dict(start=[0,0],control1=[3,0],control2=[7,0],end=[10,0],sourceStartIndex=0)]
        self.assertFalse(compare_source_normal([[5,-2],[5.01,2]],[5,0],source)['passed'])


if __name__=='__main__':
    unittest.main()
