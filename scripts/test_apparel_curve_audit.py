"""NumPy-only analytical cubic nearest-point/tangent regressions."""
import unittest
import numpy as np
from scripts.apparel_vector.curve_audit import point,derivative,nearest_curve


class CubicAuditTests(unittest.TestCase):
    def setUp(self):
        self.cubic=dict(start=[0,0],control1=[0,12],control2=[10,12],end=[10,0],sourceStartIndex=7)

    def test_known_on_curve_point_and_tangent(self):
        position=point(self.cubic,.37)
        actual=nearest_curve(point=position,segments=[self.cubic])
        self.assertLess(actual['distance_mm'],1e-12)
        self.assertAlmostEqual(actual['t'],.37,places=12)
        expected,_=derivative(self.cubic,.37);expected/=np.linalg.norm(expected)
        np.testing.assert_allclose(actual['tangent'],expected,atol=1e-12)
        self.assertEqual(actual['source_edge'],7)

    def test_nearest_endpoint_is_checked(self):
        line=dict(start=[0,0],control1=[3,0],control2=[7,0],end=[10,0],sourceStartIndex=2)
        actual=nearest_curve(np.array([-1,3]),[line])
        np.testing.assert_array_equal(actual['point'],[0,0])
        self.assertAlmostEqual(actual['distance_mm'],np.sqrt(10))

    def test_first_and_second_derivatives_match_finite_differences(self):
        t=.43;h=1e-4;first,second=derivative(self.cubic,t)
        np.testing.assert_allclose(first,(point(self.cubic,t+h)-point(self.cubic,t-h))/(2*h),atol=3e-7)
        np.testing.assert_allclose(second,(point(self.cubic,t+h)-2*point(self.cubic,t)+point(self.cubic,t-h))/h**2,atol=2e-6)


if __name__=='__main__':
    unittest.main()
