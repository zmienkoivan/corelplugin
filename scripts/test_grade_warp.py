"""Synthetic nonuniform pattern grading checks. No customer coordinates."""

import copy
import unittest

import numpy as np

from apparel_vector.grade_warp import CoverageError, WarpValidationError, build_warp


def transform(p):
    x, y = p
    return [x * (1 + y / 1000), y * (1 + x / 1500)]


def piece(size="M", function=lambda p: p):
    def contour(low, high):
        middle = (low + high) / 2
        points = [[low, low], [middle, low], [high, low], [high, middle],
                  [high, high], [middle, high], [low, high], [low, middle]]
        return {"points": [function(p) for p in points], "vertex_flags": [[5]] * 8,
                "notches": [{"stable_key": "v1:0", "contourVertexIndex": 1,
                             "baseMm": function(points[1]), "tipMm": function([middle, low + 3])}]}
    return {"model_id": "synthetic", "role": "front", "size": size,
            "cut": contour(0, 100), "stitch": contour(5, 95)}


def add_cubics(value, top_bulge=3):
    for name in ("cut", "stitch"):
        points = np.asarray(value[name]["points"], dtype=float)
        segments = []
        for i, a in enumerate(points):
            j = (i + 1) % len(points)
            b = points[j]
            c, d = (2 * a + b) / 3, (a + 2 * b) / 3
            if name == "cut" and i == 0:
                c[1] -= top_bulge
                d[1] -= top_bulge
            segments.append({"start": a.tolist(), "control1": c.tolist(), "control2": d.tolist(),
                             "end": b.tolist(), "sourceStartIndex": i, "sourceEndIndex": j})
        value[name]["segments"] = segments
    return value


class GradeWarpChecks(unittest.TestCase):
    def test_identity_keeps_vector_path_and_vertices_exact(self):
        base = piece()
        warp = build_warp(base, copy.deepcopy(base))
        points = [[0, 0], [30, 20], [100, 100]]
        self.assertEqual(warp.map_polyline(points), points)
        self.assertTrue(warp.metrics["identity"])
        self.assertAlmostEqual(warp.metrics["minJacobian"], 1, places=10)

    def test_nonuniform_actual_cut_stitch_and_notch_anchors_are_preserved(self):
        base, target = piece(), piece("L", transform)
        warp = build_warp(base, target)
        self.assertFalse(warp.metrics["identity"])
        self.assertFalse(warp.metrics["generatedByUniformResize"])
        self.assertGreater(warp.metrics["maxResidualFromBestAffineMm"], 1)
        self.assertGreater(warp.metrics["minJacobian"], 0)
        for name in ("cut", "stitch"):
            np.testing.assert_allclose(warp.map_points(base[name]["points"]), target[name]["points"], atol=1e-9)
            for endpoint in ("baseMm", "tipMm"):
                np.testing.assert_allclose(warp(base[name]["notches"][0][endpoint]),
                                           target[name]["notches"][0][endpoint], atol=1e-9)

    def test_polyline_inserts_crossings_and_matches_dense_point_mapping(self):
        warp = build_warp(piece(), piece("L", transform))
        start, end = np.array([3, 11]), np.array([97, 82])
        mapped = np.asarray(warp.map_polyline([start, end]))
        self.assertGreater(len(mapped), 2)
        source_t = np.linspace(0, 1, 1001)
        expected = np.asarray(warp.map_points(start + source_t[:, None] * (end - start)))
        # A dense sample of the whole transformed line must lie on its vector
        # polyline; mapping endpoints alone fails this nonuniform-size check.
        distance = np.full(len(expected), np.inf)
        for a, b in zip(mapped, mapped[1:]):
            d = b - a
            t = np.clip((expected - a) @ d / (d @ d), 0, 1)
            distance = np.minimum(distance, np.linalg.norm(expected - (a + t[:, None] * d), axis=1))
        self.assertLess(float(distance.max()), 1e-8)

    def test_renderer_path_metadata_is_preserved(self):
        warp = build_warp(piece(), piece("L", transform))
        path = {"level": 2.5, "color": "#01abcd", "width_mm": 1.2, "points": [[10, 10], [90, 90]]}
        output = warp.map_path(path)
        for name in ("level", "color", "width_mm"):
            self.assertEqual(output[name], path[name])
        self.assertEqual(path["points"], [[10, 10], [90, 90]])

    def test_notch_tip_cannot_fold_material_across_nearby_stitch_line(self):
        base, target = piece(), piece("L")
        # A construction tick tip crosses the nearby stitch line by 0.02 mm.
        # Constraining that tip as material would invert a skinny triangle.
        base["cut"]["notches"][0]["tipMm"] = [50, 4.99]
        target["cut"]["notches"][0]["tipMm"] = [50, 5.01]
        warp = build_warp(base, target)
        self.assertTrue(warp.metrics["identity"])
        self.assertFalse(warp.metrics["notchTipsAreLandmarks"])
        self.assertAlmostEqual(warp.metrics["minJacobian"], 1, places=10)
        self.assertAlmostEqual(warp.metrics["maxConstructionNotchTipResidualMm"], 0.02, places=8)
        self.assertEqual(target["cut"]["notches"][0]["tipMm"], [50, 5.01])

    def test_graded_construction_offset_is_reported_without_moving_material_vertex(self):
        base, target = piece(), piece("L")
        target["cut"]["notches"][0]["baseMm"] = [50.2, 0]
        target["cut"]["notches"][0]["tipMm"] = [50.2, 3]
        warp = build_warp(base, target)
        np.testing.assert_allclose(warp([50, 0]), [50, 0], atol=1e-10)
        self.assertEqual(len(warp.metrics["notchBaseCoincidenceConflicts"]), 1)
        self.assertAlmostEqual(warp.metrics["maxConstructionNotchBaseResidualMm"], 0.2)

    def test_outside_domain_is_explicitly_rejected(self):
        warp = build_warp(piece(), piece("L", transform))
        with self.assertRaises(CoverageError):
            warp([-1000, 20])
        with self.assertRaises(CoverageError):
            warp.map_polyline([[0, 0], [20, 1000]])

    def test_folded_grading_is_not_returned(self):
        target = piece("L")
        target["cut"]["points"][1] = [50, 90]
        target["stitch"]["points"][1] = [50, 80]
        with self.assertRaises(WarpValidationError):
            build_warp(piece(), target)

    def test_conflicting_coincident_anchors_are_rejected(self):
        base, target = piece(), piece("L")
        base["stitch"]["points"][0] = base["cut"]["points"][0][:]
        with self.assertRaisesRegex(WarpValidationError, "Coincident"):
            build_warp(base, target)

    def test_changed_topology_is_rejected(self):
        target = piece("L")
        target["cut"]["points"].pop()
        with self.assertRaisesRegex(WarpValidationError, "counts"):
            build_warp(piece(), target)

    def test_unmatched_notch_is_rejected(self):
        target = piece("L")
        target["stitch"]["notches"][0]["stable_key"] = "v2:0"
        with self.assertRaisesRegex(WarpValidationError, "notch correspondence"):
            build_warp(piece(), target)

    def test_different_piece_identity_is_rejected(self):
        target = piece("L")
        target["role"] = "back"
        with self.assertRaisesRegex(WarpValidationError, "role"):
            build_warp(piece(), target)

    def test_curved_boundaries_and_interior_reproduce_known_affine_map(self):
        base = add_cubics(piece())
        target = copy.deepcopy(base)
        matrix = np.array([[1.1, 0.05], [0.02, 1.2]])
        offset = np.array([4.0, 5.0])
        affine = lambda p: (matrix @ np.asarray(p) + offset).tolist()
        for name in ("cut", "stitch"):
            target[name]["points"] = [affine(p) for p in base[name]["points"]]
            for segment in target[name]["segments"]:
                for key in ("start", "control1", "control2", "end"):
                    segment[key] = affine(segment[key])
            for notch in target[name]["notches"]:
                for key in ("baseMm", "tipMm"):
                    notch[key] = affine(notch[key])
        warp = build_warp(base, target)
        samples = [[10, 10], [50, -1], [70, 30], [40, 90]]
        np.testing.assert_allclose(warp.map_points(samples), [affine(p) for p in samples], atol=1e-8)
        self.assertLess(warp.metrics["maxBoundarySampleErrorMm"], 1e-8)

    def test_insufficient_between_anchor_curve_accuracy_fails_explicitly(self):
        base = add_cubics(piece(), top_bulge=3)
        target = add_cubics(piece("L"), top_bulge=8)
        with self.assertRaisesRegex(WarpValidationError, "boundary error budget"):
            build_warp(base, target, boundary_error_mm=1e-8, max_refinements=0)

    def test_exact_inverse_roundtrips_nonuniform_mesh_and_dense_grid(self):
        forward = build_warp(piece(), piece("L", transform))
        inverse = forward.inverse()
        x, y = np.meshgrid(np.linspace(-30, 130, 23), np.linspace(-30, 130, 21))
        samples = np.vstack([np.column_stack([x.ravel(), y.ravel()]), forward.source])
        mapped = forward.transform_array(samples)
        np.testing.assert_allclose(inverse.transform_array(mapped), samples, atol=1e-8)
        self.assertIs(inverse.forward, forward)
        self.assertTrue(inverse.metrics["exact_inverse_of_forward_mesh"])
        self.assertGreater(inverse.metrics["minJacobian"], 0)

    def test_exact_inverse_preserves_identity_and_empty_batch(self):
        source = piece()
        inverse = build_warp(source, source).inverse()
        samples = [[0, 0], [17, 61], [100, 100]]
        np.testing.assert_allclose(inverse.map_points(samples), samples, atol=1e-10)
        self.assertEqual(inverse.map_points([]), [])
        np.testing.assert_allclose(inverse([17, 61]), [17, 61], atol=1e-10)

    def test_inverse_rejects_points_outside_validated_target_mesh(self):
        inverse = build_warp(piece(), piece("L", transform)).inverse()
        with self.assertRaises(CoverageError):
            inverse.map_points([[10000, 10000]])


if __name__ == "__main__":
    unittest.main()
