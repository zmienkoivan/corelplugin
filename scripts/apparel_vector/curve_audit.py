"""Independent cubic-point/tangent audit, using NumPy and no UI or mesh code."""
from __future__ import annotations
import numpy as np


def point(segment: dict, t):
    t = np.asarray(t, dtype=float); q = 1 - t
    a, b, c, d = (np.asarray(segment[k], dtype=float) for k in ("start", "control1", "control2", "end"))
    return q[..., None] ** 3 * a + 3 * (q * q * t)[..., None] * b + 3 * (q * t * t)[..., None] * c + t[..., None] ** 3 * d


def derivative(segment: dict, t: float):
    a, b, c, d = (np.asarray(segment[k], dtype=float) for k in ("start", "control1", "control2", "end"))
    first = 3 * (1 - t) ** 2 * (b - a) + 6 * (1 - t) * t * (c - b) + 3 * t * t * (d - c)
    second = 6 * (1 - t) * (c - 2 * b + a) + 6 * t * (d - 2 * c + b)
    return first, second


_point=point
_derivative=derivative


def nearest_curve(point: np.ndarray, segments: list[dict]) -> dict:
    """Independent closest-point/tangent audit of a source cubic boundary."""
    best = None
    for segment in segments:
        samples = np.linspace(0, 1, 25)
        t = float(samples[np.argmin(np.linalg.norm(_point(segment, samples) - point, axis=1))])
        for _ in range(10):
            delta = _point(segment, t) - point
            first, second = _derivative(segment, t)
            denominator = float(first @ first + delta @ second)
            if abs(denominator) < 1e-14:
                break
            updated = float(np.clip(t - (delta @ first) / denominator, 0, 1))
            if abs(updated - t) < 1e-13:
                t = updated; break
            t = updated
        for candidate in (0., t, 1.):
            position = _point(segment, candidate)
            distance = float(np.linalg.norm(position - point))
            if best is None or distance < best["distance_mm"]:
                tangent, _ = _derivative(segment, candidate)
                tangent /= max(float(np.linalg.norm(tangent)), 1e-15)
                best = {"point": position, "distance_mm": distance, "tangent": tangent,
                        "source_edge": int(segment["sourceStartIndex"]), "t": candidate}
    return best
