"""Natural/chord spline reconstruction hypothesis for the inspected legacy DSN.

No vendor spline specification is known. The flag interpretation and spline
choice are hypotheses validated here against this file's rounded header
measurements, not a claim of general Optitex compatibility.
Only closed contours containing at least one hard corner are supported.
All input/output geometry is in millimetres. This module has no dependencies.
"""
import math


def _add(a, b):
    return [a[0] + b[0], a[1] + b[1]]


def _sub(a, b):
    return [a[0] - b[0], a[1] - b[1]]


def _mul(a, s):
    return [a[0] * s, a[1] * s]


def _second_derivatives(coords, h):
    """Solve natural cubic equations using Thomas elimination, x/y together.

    h[i-1] M[i-1] + 2(h[i-1]+h[i]) M[i] + h[i] M[i+1]
      = 6((P[i+1]-P[i])/h[i] - (P[i]-P[i-1])/h[i-1]).
    Natural boundary conditions are M[0] = M[last] = (0,0).
    """
    count = len(coords)
    second = [[0.0, 0.0] for _ in coords]
    if count <= 2:
        return second
    diagonal, upper, rhs = [], [], []
    for i in range(1, count - 1):
        diagonal.append(2 * (h[i - 1] + h[i]))
        upper.append(h[i])
        a = _mul(_sub(coords[i + 1], coords[i]), 1 / h[i])
        b = _mul(_sub(coords[i], coords[i - 1]), 1 / h[i - 1])
        rhs.append(_mul(_sub(a, b), 6))
    for k in range(1, len(diagonal)):
        multiplier = h[k] / diagonal[k - 1]
        diagonal[k] -= multiplier * upper[k - 1]
        rhs[k] = _sub(rhs[k], _mul(rhs[k - 1], multiplier))
    for k in range(len(diagonal) - 1, -1, -1):
        value = rhs[k]
        if k + 1 < len(diagonal):
            value = _sub(value, _mul(second[k + 2], upper[k]))
        second[k + 1] = _mul(value, 1 / diagonal[k])
    return second


def natural_chord_segments(points):
    """Return a closed sequence of cubic Beziers from DSN on-curve vertices.

    Each input point has xyMm=[x,y] and flags=[...]. A point containing flag03
    is smooth, even when it also contains05. Points without03 split the path
    into independent natural spline runs. A run with two vertices is straight.
    The knot increments are Euclidean chord lengths in mm.
    """
    count = len(points)
    if count < 3:
        raise ValueError('A closed contour needs at least three vertices')
    coords = [[float(v) for v in point['xyMm']] for point in points]
    if any(len(p) != 2 or not all(math.isfinite(v) for v in p) for p in coords):
        raise ValueError('Coordinates must be finite xy pairs')
    corners = [i for i, point in enumerate(points) if 3 not in point['flags']]
    if not corners:
        raise ValueError('A fully smooth periodic contour is not established by this sample')
    segments = []
    for run_index, a in enumerate(corners):
        b = corners[(run_index + 1) % len(corners)]
        if b <= a:
            b += count
        indices = [i % count for i in range(a, b + 1)]
        run = [coords[i] for i in indices]
        h = [math.dist(x, y) for x, y in zip(run, run[1:])]
        if any(value <= 1e-10 for value in h):
            raise ValueError('Consecutive duplicate vertices need explicit handling')
        second = _second_derivatives(run, h)
        for i, width in enumerate(h):
            p, q = run[i], run[i + 1]
            slope = _mul(_sub(q, p), 1 / width)
            derivative0 = _sub(slope, _mul(_add(_mul(second[i], 2), second[i + 1]), width / 6))
            derivative1 = _add(slope, _mul(_add(second[i], _mul(second[i + 1], 2)), width / 6))
            segments.append({
                'sourceStartIndex': indices[i], 'sourceEndIndex': indices[i + 1],
                'runIndex': run_index, 'runVertexCount': len(run),
                'start': p, 'control1': _add(p, _mul(derivative0, width / 3)),
                'control2': _sub(q, _mul(derivative1, width / 3)), 'end': q,
                'chordKnotWidthMm': width, 'straight': len(run) == 2,
            })
    return segments


def bezier_point(segment, t):
    u = 1 - t
    terms = [u**3, 3 * u * u * t, 3 * u * t * t, t**3]
    return [sum(weight * p[axis] for weight, p in zip(terms,
        [segment['start'], segment['control1'], segment['control2'], segment['end']])) for axis in (0, 1)]


def sample_segments(segments, steps_per_segment=128):
    if steps_per_segment < 2:
        raise ValueError('At least two samples per curved segment are required')
    out = []
    for segment in segments:
        steps = 1 if segment['straight'] else steps_per_segment
        out.extend(bezier_point(segment, i / steps) for i in range(steps))
    return out


def polyline_metrics(points):
    origin = points[0]
    shifted = [_sub(p, origin) for p in points]
    signed_area = 0.0
    perimeter = 0.0
    for a, b in zip(shifted, shifted[1:] + shifted[:1]):
        signed_area += a[0] * b[1] - b[0] * a[1]
        perimeter += math.dist(a, b)
    return {'areaM2': abs(signed_area) / 2e6, 'perimeterCm': perimeter / 10}


def _adaptive_simpson(f, a=0.0, b=1.0, tolerance=1e-9, depth=20):
    mid = (a + b) / 2
    fa, fm, fb = f(a), f(mid), f(b)
    whole = (b - a) * (fa + 4 * fm + fb) / 6
    def split(a, b, fa, fm, fb, whole, tolerance, depth):
        mid = (a + b) / 2
        fl, fr = f((a + mid) / 2), f((mid + b) / 2)
        left = (mid - a) * (fa + 4 * fl + fm) / 6
        right = (b - mid) * (fm + 4 * fr + fb) / 6
        delta = left + right - whole
        if depth <= 0 or abs(delta) <= 15 * tolerance:
            return left + right + delta / 15
        return (split(a, mid, fa, fl, fm, left, tolerance / 2, depth - 1)
                + split(mid, b, fm, fr, fb, right, tolerance / 2, depth - 1))
    return split(a, b, fa, fm, fb, whole, tolerance, depth)


def bezier_metrics(segments):
    """Analytic signed-area integral and numerical arc length, in m2 and cm.

    Translating the coefficients before integration avoids cancellation from
    the large layout coordinate origin. Arc-length integration tolerance is
    1e-9 mm per curved segment; float input accuracy remains the limiting factor.
    """
    origin = segments[0]['start']
    signed_area = 0.0
    perimeter = 0.0
    for segment in segments:
        p0, c1, c2, p3 = (segment[k] for k in ('start', 'control1', 'control2', 'end'))
        coeff = [_sub(p0, origin), _mul(_sub(c1, p0), 3),
                 _mul(_add(_sub(p0, _mul(c1, 2)), c2), 3),
                 _add(_sub(p3, p0), _mul(_sub(c1, c2), 3))]
        signed_area += sum((coeff[i][0] * j * coeff[j][1] - coeff[i][1] * j * coeff[j][0]) / (i + j)
                           for i in range(4) for j in range(1, 4))
        if segment['straight']:
            perimeter += math.dist(p0, p3)
        else:
            def speed(t):
                return math.hypot(*(coeff[1][axis] + 2 * t * coeff[2][axis] + 3 * t * t * coeff[3][axis]
                                    for axis in (0, 1)))
            perimeter += _adaptive_simpson(speed)
    return {'areaM2': abs(signed_area) / 2e6, 'perimeterCm': perimeter / 10}


def rounded_header_check(metrics, header_area_m2, header_perimeter_cm):
    area_residual = (metrics['areaM2'] - header_area_m2) * 1e6
    perimeter_residual = (metrics['perimeterCm'] - header_perimeter_cm) * 10
    area_matches = abs(area_residual) <= 50.0 + 1e-8
    perimeter_matches = abs(perimeter_residual) <= 0.05 + 1e-8
    return {'areaErrorMm2': area_residual, 'perimeterErrorMm': perimeter_residual,
            'areaRoundingToleranceMm2': 50.0, 'perimeterRoundingToleranceMm': 0.05,
            'areaWithinHeaderRounding': area_matches,
            'perimeterWithinHeaderRounding': perimeter_matches,
            'bothWithinHeaderRounding': area_matches and perimeter_matches}


def audit_record(record, header=None, steps_per_segment=128):
    segments = natural_chord_segments(record['points'])
    exact = bezier_metrics(segments)
    sampled = polyline_metrics(sample_segments(segments, steps_per_segment))
    result = {'recordOffset': record['offset'], 'name': record['name'],
              'vertexCount': len(record['points']), 'segments': segments,
              'exactBezierMetrics': exact, 'sampledMetrics': sampled,
              'samplesPerCurvedSegment': steps_per_segment,
              'cornerVertexIndices': [i for i,p in enumerate(record['points']) if 3 not in p['flags']],
              'headerApplies': header is not None}
    if header:
        result['header'] = {'areaM2': header['headerAreaM2'], 'perimeterCm': header['headerPerimeterCm']}
        result['headerCheck'] = rounded_header_check(exact, header['headerAreaM2'], header['headerPerimeterCm'])
        result['sampledHeaderCheck'] = rounded_header_check(sampled, header['headerAreaM2'], header['headerPerimeterCm'])
    return result
