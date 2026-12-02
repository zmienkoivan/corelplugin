"""Vector-preserving, validated warp from paired cached pattern-size contours.

The landmarks come from actual cut/stitch vertices, matching cubic parameters,
and compatible source notch bases.  Notch tips are construction strokes, not
material landmarks.  No size is manufactured by resizing another size.  A
piecewise affine triangulation interpolates every landmark exactly, and every
triangle must retain positive orientation.  Artwork outside the explicitly
padded source rectangle is rejected, rather than silently extrapolated.

Dependencies: numpy and scipy.  Coordinates and distances are millimetres.
"""

from __future__ import annotations

import math
from collections.abc import Mapping

import numpy as np
from scipy.spatial import Delaunay, QhullError, cKDTree


class WarpValidationError(ValueError):
    def __init__(self, message, metrics=None):
        super().__init__(message)
        self.metrics = metrics or {}


class CoverageError(ValueError):
    """The requested artwork is outside the validated source domain."""


def _xy(values, label, minimum=0):
    array = np.asarray(values, dtype=float)
    if array.size == 0 and minimum == 0:
        return np.empty((0, 2), dtype=float)
    if array.ndim != 2 or array.shape[1] != 2 or len(array) < minimum or not np.isfinite(array).all():
        raise WarpValidationError(f"{label} must contain finite xy pairs")
    return array


def _cross(a, b):
    return a[..., 0] * b[..., 1] - a[..., 1] * b[..., 0]


def _bezier(control, t):
    t = np.asarray(t, dtype=float)
    u = 1 - t
    return (u[..., None] ** 3 * control[0] + 3 * u[..., None] ** 2 * t[..., None] * control[1]
            + 3 * u[..., None] * t[..., None] ** 2 * control[2] + t[..., None] ** 3 * control[3])


def _control(segment):
    return _xy([segment[k] for k in ("start", "control1", "control2", "end")], "Cubic controls", 4)


def _segments(contour, count, label):
    result = {}
    for segment in contour.get("segments", []):
        pair = (segment.get("sourceStartIndex"), segment.get("sourceEndIndex"))
        if (any(not isinstance(i, (int, np.integer)) or not 0 <= i < count for i in pair)
                or pair in result):
            raise WarpValidationError(f"{label} has ambiguous source segment indices")
        result[pair] = _control(segment)
    return result


def _notch_table(contour, label):
    result = {}
    occurrences = {}
    for notch in contour.get("notches", []):
        vertex = notch.get("contourVertexIndex")
        if not isinstance(vertex, (int, np.integer)) or not 0 <= vertex < len(contour["points"]):
            raise WarpValidationError(f"{label} notch lacks a stable contour vertex index")
        occurrence = occurrences.get(vertex, 0)
        occurrences[vertex] = occurrence + 1
        key = notch.get("stable_key", f"v{vertex}:{occurrence}")
        if key in result:
            raise WarpValidationError(f"{label} contains duplicate notch identities")
        result[key] = (vertex, _xy([notch["baseMm"], notch["tipMm"]], f"{label} notch", 2))
    return result


def _landmarks(base, target, step, notch_conflict_tolerance):
    source, destination, labels, curves = [], [], [], []
    observed_source, observed_target = [], []
    notch_checks = []

    def add(a, b, label, observed=False):
        if len(source) >= 20000:
            raise WarpValidationError("Grading landmark budget exceeded")
        source.append(a)
        destination.append(b)
        labels.append(label)
        if observed:
            observed_source.append(a)
            observed_target.append(b)

    for name in ("cut", "stitch"):
        if name not in base or name not in target:
            raise WarpValidationError("Both pieces require explicit cut and stitch contours")
        left, right = base[name], target[name]
        a = _xy(left.get("points"), f"Base {name} vertices", 3)
        b = _xy(right.get("points"), f"Target {name} vertices", 3)
        if len(a) != len(b):
            raise WarpValidationError(f"{name} vertex counts differ; correspondence is unproven")
        if "vertex_flags" in left or "vertex_flags" in right:
            af = tuple(tuple(row) for row in left.get("vertex_flags", []))
            bf = tuple(tuple(row) for row in right.get("vertex_flags", []))
            if len(af) != len(a) or len(bf) != len(b) or af != bf:
                raise WarpValidationError(f"{name} source vertex flags differ between sizes")
        if _cross(a, np.roll(a, -1, axis=0)).sum() * _cross(b, np.roll(b, -1, axis=0)).sum() <= 0:
            raise WarpValidationError(f"{name} contour orientation differs or is degenerate")
        for i, (p, q) in enumerate(zip(a, b)):
            add(p, q, f"{name}:vertex:{i}", observed=True)
        ac, bc = _segments(left, len(a), name), _segments(right, len(b), name)
        if set(ac) != set(bc):
            raise WarpValidationError(f"{name} cubic source endpoint correspondence differs")
        if ac:
            if len(ac) != len(a):
                raise WarpValidationError(f"{name} must supply every source curve segment")
            for pair in ac:
                p, q = ac[pair], bc[pair]
                for controls, vertices in ((p, a), (q, b)):
                    if np.max(np.linalg.norm(controls[[0, 3]] - vertices[list(pair)], axis=1)) > 1e-5:
                        raise WarpValidationError(f"{name} curve endpoints do not match source vertices")
                length_bound = max(np.linalg.norm(np.diff(c, axis=0), axis=1).sum() for c in (p, q))
                divisions = max(1, int(math.ceil(length_bound / step)))
                if divisions > 2000:
                    raise WarpValidationError("Curve subdivision budget exceeded")
                for j in range(1, divisions):
                    t = j / divisions
                    add(_bezier(p, t), _bezier(q, t), f"{name}:curve:{pair}:{j}/{divisions}")
                curves.append((p, q, divisions))
        else:
            for i in range(len(a)):
                j = (i + 1) % len(a)
                divisions = max(1, int(math.ceil(max(np.linalg.norm(a[j] - a[i]), np.linalg.norm(b[j] - b[i])) / step)))
                if divisions > 2000:
                    raise WarpValidationError("Edge subdivision budget exceeded")
                for k in range(1, divisions):
                    t = k / divisions
                    add((1 - t) * a[i] + t * a[j], (1 - t) * b[i] + t * b[j], f"{name}:edge:{i}:{k}/{divisions}")
        an, bn = _notch_table(left, f"Base {name}"), _notch_table(right, f"Target {name}")
        if set(an) != set(bn):
            raise WarpValidationError(f"{name} notch correspondence differs between sizes")
        for key in an:
            if an[key][0] != bn[key][0]:
                raise WarpValidationError(f"{name} notch source vertex differs between sizes")
            notch_checks.append((an[key][1], bn[key][1], f"{name}:notch:{key}"))
    # A cached notch can coincide with a material vertex in the base size yet
    # have a genuine along-contour offset in another size. No function can map
    # the same source point to both destinations. Keep the material vertex,
    # record the construction-mark conflict, and leave the exact target mark
    # to the seam renderer. Larger contradictions still fail explicitly.
    excluded = []
    used = 0
    for a, b, label in notch_checks:
        distances = np.linalg.norm(np.asarray(source) - a[0], axis=1)
        nearest = int(np.argmin(distances))
        if distances[nearest] <= 1e-7:
            residual = float(np.linalg.norm(destination[nearest] - b[0]))
            if residual > 1e-6:
                if residual > notch_conflict_tolerance:
                    raise WarpValidationError("Coincident material vertex/notch base has excessive target offset",
                                              {"notch": label, "offsetMm": residual})
                excluded.append({"notch": label, "targetOffsetMm": residual})
            continue
        add(a[0], b[0], label + ":base", observed=True)
        used += 1
    return (_xy(source, "Source landmarks", 3), _xy(destination, "Target landmarks", 3), labels,
            curves, _xy(observed_source, "Observed source landmarks", 3), _xy(observed_target, "Observed target landmarks", 3),
            notch_checks, {"notchBaseConstraintsUsed": used, "notchBaseCoincidenceConflicts": excluded,
                           "notchTipsAreLandmarks": False,
                           "notchPolicy": "compatible bases constrain material warp; exact target construction strokes remain renderer geometry"})


def _deduplicate(source, target, labels, tolerance=1e-7):
    # A continuous warp cannot assign two target locations to one source point.
    parent = list(range(len(source)))

    def root(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    for a, b in cKDTree(source).query_pairs(tolerance):
        a, b = root(a), root(b)
        if a != b:
            parent[b] = a
    groups = {}
    for i in range(len(source)):
        groups.setdefault(root(i), []).append(i)
    chosen = []
    for indices in groups.values():
        if np.max(np.linalg.norm(target[indices] - target[indices[0]], axis=1)) > tolerance * 10:
            raise WarpValidationError("Coincident source anchors disagree in target size",
                                      {"conflictingAnchors": [labels[i] for i in indices]})
        chosen.append(indices[0])
    return source[chosen], target[chosen]


def _domain_ring(bounds, margin, step):
    low, high = bounds[0] - margin, bounds[1] + margin
    step = max(step, float(np.max(high - low)) / 128)
    corners = np.array([low, [high[0], low[1]], high, [low[0], high[1]]])
    points = []
    for a, b in zip(corners, np.roll(corners, -1, axis=0)):
        count = max(2, int(math.ceil(np.linalg.norm(b - a) / step)))
        points.extend(a + (b - a) * (i / count) for i in range(count))
    return np.asarray(points)


def _extend_ring(ring, source, target):
    """Extend measured displacement using local weighted affine least squares.

    Only the explicitly labelled outer domain ring uses this extrapolation.
    All garment-boundary and notch constraints remain measured correspondences.
    """
    displacement = target - source
    tree = cKDTree(source)
    result = []
    count = min(40, len(source))
    for point in ring:
        distance, indices = tree.query(point, k=count)
        local = source[indices] - point
        scale = max(float(np.max(distance)), 1.0)
        design = np.column_stack([np.ones(count), local / scale])
        weights = 1 / (1 + distance / max(float(np.min(distance)), 1.0))
        coefficients, _, rank, _ = np.linalg.lstsq(design * weights[:, None], displacement[indices] * weights[:, None], rcond=1e-10)
        if rank != 3:
            # A very narrow piece can have collinear nearest neighbours. The
            # full observed set still has the two-dimensional piece support.
            local = source - point
            design = np.column_stack([np.ones(len(source)), local / scale])
            coefficients, _, rank, _ = np.linalg.lstsq(design, displacement, rcond=1e-10)
        if rank != 3:
            raise WarpValidationError("Measured grading landmarks are not two-dimensional")
        result.append(point + coefficients[0])
    return np.asarray(result)


def _simple_boundary(points):
    if _cross(points, np.roll(points, -1, axis=0)).sum() <= 1e-8:
        return False
    count = len(points)
    for i in range(count):
        a, b = points[i], points[(i + 1) % count]
        for j in range(i + 2, count):
            if i == 0 and j == count - 1:
                continue
            c, d = points[j], points[(j + 1) % count]
            if (max(min(a[0], b[0]), min(c[0], d[0])) > min(max(a[0], b[0]), max(c[0], d[0])) + 1e-10
                    or max(min(a[1], b[1]), min(c[1], d[1])) > min(max(a[1], b[1]), max(c[1], d[1])) + 1e-10):
                continue
            ab, cd = b - a, d - c
            first = _cross(ab, c - a) * _cross(ab, d - a)
            second = _cross(cd, a - c) * _cross(cd, b - c)
            if first <= 0 and second <= 0:
                return False
    return True


class GradeWarp:
    """Callable validated piecewise-affine map; lists in, lists out.

    ``map_polyline`` inserts all triangle-edge crossings. Calling ``map_points``
    alone maps vertices only and must not be used as an exact path transform.
    ``map_path`` accepts the renderer's {points, ...style metadata} dictionaries.
    """

    def __init__(self, source, target, ring_indices, landmark_source, landmark_target, metrics,
                 min_jacobian, max_condition):
        try:
            self.triangulation = Delaunay(source)
        except QhullError as error:
            raise WarpValidationError("Source grading triangulation failed") from error
        self.source = source
        self.target = target
        self.metrics = dict(metrics)
        triangles = self.triangulation.simplices
        if len(np.unique(triangles)) != len(source):
            raise WarpValidationError("Triangulation omitted a required grading anchor")
        s, t = source[triangles], target[triangles]
        sm = np.stack([s[:, 1] - s[:, 0], s[:, 2] - s[:, 0]], axis=-1)
        tm = np.stack([t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]], axis=-1)
        try:
            self.matrices = tm @ np.linalg.inv(sm)
        except np.linalg.LinAlgError as error:
            raise WarpValidationError("A source grading triangle is degenerate") from error
        self.source_origins, self.target_origins = s[:, 0], t[:, 0]
        determinant = np.linalg.det(self.matrices)
        singular = np.linalg.svd(self.matrices, compute_uv=False)
        condition = np.divide(singular[:, 0], singular[:, 1], out=np.full(len(singular), np.inf), where=singular[:, 1] > 0)
        edge_lengths_squared = sum(np.sum((s[:, i] - s[:, j]) ** 2, axis=1) for i, j in ((0, 1), (1, 2), (2, 0)))
        triangle_quality = 2 * math.sqrt(3) * np.abs(np.linalg.det(sm)) / edge_lengths_squared
        self.metrics.update({"triangleCount": len(triangles), "minJacobian": float(determinant.min()),
                             "maxJacobian": float(determinant.max()), "maxAffineCondition": float(condition.max()),
                             "minSingularValue": float(singular[:, 1].min()),
                             "maxSingularValue": float(singular[:, 0].max()),
                             "minSourceTriangleQuality": float(triangle_quality.min())})
        if not np.isfinite(self.matrices).all() or np.min(determinant) < min_jacobian:
            raise WarpValidationError("Grading warp folds or collapses a triangle", self.metrics)
        if not np.isfinite(condition).all() or np.max(condition) > max_condition:
            raise WarpValidationError("Grading warp exceeds the allowed local distortion", self.metrics)
        if not _simple_boundary(target[ring_indices]):
            raise WarpValidationError("Target grading-domain boundary is not simple and positively oriented", self.metrics)
        self.domain_bounds = np.array([source[ring_indices].min(axis=0), source[ring_indices].max(axis=0)])
        self._identity = bool(np.max(np.linalg.norm(target - source, axis=1)) <= 1e-10)
        edges = np.vstack([triangles[:, [0, 1]], triangles[:, [1, 2]], triangles[:, [2, 0]]])
        edges = np.unique(np.sort(edges, axis=1), axis=0)
        self.edges = source[edges]
        self._edge_low = self.edges.min(axis=1)
        self._edge_high = self.edges.max(axis=1)
        residual = np.linalg.norm(self.transform_array(landmark_source) - landmark_target, axis=1)
        if np.max(residual) > 1e-5:
            raise WarpValidationError("Grading anchors are not accurately interpolated", self.metrics)
        self.metrics.update({"maxAnchorResidualMm": float(residual.max()), "identity": self._identity,
                             "sourceDomainBoundsMm": self.domain_bounds.tolist(),
                             "targetDomainBoundsMm": [target.min(axis=0).tolist(), target.max(axis=0).tolist()],
                             "sourceDomainCoverage": "entire padded rectangle",
                             "positiveJacobians": True, "simpleTargetBoundary": True})

    def transform_array(self, points):
        points = _xy(points, "Artwork points")
        if len(points) == 0:
            return points.copy()
        triangle = self.triangulation.find_simplex(points, tol=1e-10)
        if np.any(triangle < 0):
            count = int(np.sum(triangle < 0))
            raise CoverageError(f"{count} artwork points lie outside the validated grading domain")
        if self._identity:
            return points.copy()
        return self.target_origins[triangle] + np.einsum("nij,nj->ni", self.matrices[triangle], points - self.source_origins[triangle])

    def map_points(self, points):
        return self.transform_array(points).tolist()

    def __call__(self, points):
        array = np.asarray(points, dtype=float)
        if array.shape == (2,):
            return self.map_points([array])[0]
        return self.map_points(array)

    def _line_breaks(self, a, b):
        direction = b - a
        if np.linalg.norm(direction) <= 1e-12:
            return [0.0, 1.0]
        active = np.all(self._edge_high >= np.minimum(a, b) - 1e-8, axis=1) & np.all(self._edge_low <= np.maximum(a, b) + 1e-8, axis=1)
        edges = self.edges[active]
        edge_direction = edges[:, 1] - edges[:, 0]
        delta = edges[:, 0] - a
        denominator = _cross(direction, edge_direction)
        usable = np.abs(denominator) > 1e-12 * np.maximum(np.linalg.norm(direction) * np.linalg.norm(edge_direction, axis=1), 1)
        t = _cross(delta[usable], edge_direction[usable]) / denominator[usable]
        u = _cross(delta[usable], direction) / denominator[usable]
        values = t[(t > 1e-10) & (t < 1 - 1e-10) & (u >= -1e-9) & (u <= 1 + 1e-9)]
        ordered = sorted([0.0, 1.0] + values.tolist())
        return [v for i, v in enumerate(ordered) if i == 0 or v - ordered[i - 1] > 1e-9]

    def map_polyline(self, points, closed=False):
        """Map the complete path, inserting triangle-edge crossings.

        A closed result includes its repeated first point.  Style/width mapping
        is intentionally a renderer decision; this method transforms geometry.
        """
        points = _xy(points, "Artwork polyline")
        if len(points) == 0:
            return []
        self.transform_array(points)  # Reject uncovered paths before producing any result.
        if self._identity or len(points) == 1:
            result = points.tolist()
            if closed and len(points) > 1 and not np.array_equal(points[0], points[-1]):
                result.append(result[0][:])
            return result
        triangles = self.triangulation.find_simplex(points, tol=1e-10)
        if closed and not np.array_equal(points[0], points[-1]):
            points = np.vstack([points, points[0]])
            triangles = np.append(triangles, triangles[0])
        subdivided = [points[0]]
        for i, (a, b) in enumerate(zip(points, points[1:])):
            # A triangle is convex. A line with both ends in the same one has
            # no internal mesh crossings; dense vector contours use this fast
            # path without changing their exact piecewise-affine geometry.
            if triangles[i] == triangles[i + 1]:
                subdivided.append(b)
            else:
                subdivided.extend(a + (b - a) * t for t in self._line_breaks(a, b)[1:])
        return self.map_points(subdivided)

    def map_path(self, path):
        if not isinstance(path, Mapping) or "points" not in path:
            raise TypeError("A vector path must contain points and optional style metadata")
        return dict(path, points=self.map_polyline(path["points"], closed=bool(path.get("closed", False))))

    def inverse(self):
        """Invert this same proven mesh, without constructing a new Delaunay."""
        return InverseGradeWarp(self)


class InverseGradeWarp:
    """Exact inverse of a positively oriented piecewise-affine source mesh.

    Independently triangulating the destination is a different map and need
    not be the inverse. The STRtree here locates the ORIGINAL target triangles.
    """
    def __init__(self,forward):
        import shapely
        self.forward=forward
        self.matrices=np.linalg.inv(forward.matrices)
        self.triangles=shapely.polygons(forward.target[forward.triangulation.simplices])
        self.tree=shapely.STRtree(self.triangles)
        self.metrics={'exact_inverse_of_forward_mesh':True,'minJacobian':1/forward.metrics['maxJacobian'],
                      'maxJacobian':1/forward.metrics['minJacobian'],'triangleCount':forward.metrics['triangleCount']}

    def transform_array(self,points):
        import shapely
        points=_xy(points,'Inverse artwork points')
        output=np.empty_like(points)
        for start in range(0,len(points),20000):
            block=points[start:start+20000]
            queries=shapely.points(block)
            found=self.tree.query(queries,predicate='intersects')
            indices=np.full(len(block),-1,dtype=int)
            indices[found[0]]=found[1]
            missing=np.flatnonzero(indices<0)
            if len(missing):
                # Permit only round-off on a mesh edge, not extrapolation.
                matches,distance=self.tree.query_nearest(queries[missing],return_distance=True,all_matches=False)
                if np.any(distance>1e-7):
                    raise CoverageError(f'{int(np.sum(distance>1e-7))} inverse points lie outside the validated target mesh')
                indices[missing[matches[0]]]=matches[1]
            output[start:start+len(block)]=self.forward.source_origins[indices]+np.einsum(
                'nij,nj->ni',self.matrices[indices],block-self.forward.target_origins[indices])
        return output

    def map_points(self,points):return self.transform_array(points).tolist()

    def __call__(self,points):
        values=np.asarray(points,dtype=float)
        return self.map_points([values])[0] if values.shape==(2,) else self.map_points(values)


def build_warp(base_piece, target_piece, *, margin_mm=40.0, sample_step_mm=12.0,
               boundary_error_mm=0.15, min_jacobian=0.02, max_condition=50.0,
               max_refinements=3, notch_conflict_tolerance_mm=0.5):
    """Build a validated actual-size warp, or fail with diagnostic metrics.

    Piece schema: cut/stitch each contain ``points`` (Nx2), optional complete
    ``segments`` (cubic dictionaries with stable source indices), and ``notches``
    with stable_key/contourVertexIndex/baseMm/tipMm.  Coordinates are local mm.
    The same role/model must be supplied in base and target when identified.
    Notch tips are never material constraints. A notch base coincident with an
    exact contour anchor can carry a different graded along-contour offset;
    conflicts up to ``notch_conflict_tolerance_mm`` are reported and that mark
    remains independent target construction geometry. Larger conflicts fail.
    The measured contours are sampled more finely if a between-anchor boundary
    check exceeds ``boundary_error_mm``.  No folded fallback is returned.
    """
    if (not all(math.isfinite(v) and v > 0 for v in (margin_mm, sample_step_mm, boundary_error_mm, min_jacobian, max_condition, notch_conflict_tolerance_mm))
            or not isinstance(max_refinements, int) or not 0 <= max_refinements <= 6):
        raise ValueError("Invalid grading warp quality/coverage options")
    for identity in ("model_id", "role"):
        if identity in base_piece and identity in target_piece and base_piece[identity] != target_piece[identity]:
            raise WarpValidationError(f"Cannot warp between different {identity} identities")
    for refinement in range(max_refinements + 1):
        step = sample_step_mm / (2 ** refinement)
        (source, target, labels, curves, observed_source, observed_target,
         notch_checks, notch_metrics) = _landmarks(base_piece, target_piece, step, notch_conflict_tolerance_mm)
        if len(source) > 20000:
            raise WarpValidationError("Grading landmark budget exceeded")
        landmark_source, landmark_target = source, target
        source, target = _deduplicate(source, target, labels)
        observed_source, observed_target = _deduplicate(observed_source, observed_target, ["observed"] * len(observed_source))
        ring = _domain_ring(np.array([source.min(axis=0), source.max(axis=0)]), margin_mm, max(30.0, step * 4))
        ring_target = _extend_ring(ring, observed_source, observed_target)
        ring_indices = np.arange(len(source), len(source) + len(ring))
        design = np.column_stack([np.ones(len(observed_source)), observed_source])
        affine, _, _, _ = np.linalg.lstsq(design, observed_target, rcond=None)
        affine_residual = np.linalg.norm(design @ affine - observed_target, axis=1)
        metrics = {"method": "positive-Jacobian piecewise-affine actual cached-size landmarks",
                   "correspondence": "source vertex index; same cubic parameter; compatible stable notch bases",
                   "baseSize": base_piece.get("size"), "targetSize": target_piece.get("size"),
                   "role": base_piece.get("role"), "landmarkCount": len(source),
                   "observedLandmarkCount": len(observed_source), "extensionAnchorCount": len(ring),
                   "extensionMethod": "local weighted affine displacement fit on measured anchors",
                   "coverageMarginMm": margin_mm, "curveSampleStepMm": step,
                   "maxDisplacementMm": float(np.linalg.norm(landmark_target - landmark_source, axis=1).max()),
                   "maxResidualFromBestAffineMm": float(affine_residual.max()),
                   "generatedByUniformResize": False, "refinements": refinement, **notch_metrics}
        warp = GradeWarp(np.vstack([source, ring]), np.vstack([target, ring_target]), ring_indices,
                         landmark_source, landmark_target, metrics, min_jacobian, max_condition)
        error = 0.0
        for a, b, divisions in curves:
            # Midpoints are independent of every interpolation anchor, so this
            # detects error rather than re-checking the implementation's knots.
            t = (np.arange(divisions) + 0.5) / divisions
            error = max(error, float(np.linalg.norm(warp.transform_array(_bezier(a, t)) - _bezier(b, t), axis=1).max()))
        warp.metrics["maxBoundarySampleErrorMm"] = error
        warp.metrics["boundaryErrorLimitMm"] = boundary_error_mm
        construction_residuals = [np.linalg.norm(warp.transform_array(a) - b, axis=1) for a, b, _ in notch_checks]
        warp.metrics["maxConstructionNotchBaseResidualMm"] = float(max((r[0] for r in construction_residuals), default=0))
        warp.metrics["maxConstructionNotchTipResidualMm"] = float(max((r[1] for r in construction_residuals), default=0))
        if error <= boundary_error_mm:
            return warp
    raise WarpValidationError("Between-anchor curve mapping exceeds the boundary error budget", warp.metrics)
