"""Synthetic interoperability checks. No customer's pattern geometry is included."""

import importlib.util
import math
import struct
import tempfile
import unittest
from pathlib import Path

SPEC = importlib.util.spec_from_file_location("dsn_inspector", Path(__file__).with_name("inspect-optitex-dsn.py"))
DSN = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(DSN)


def number(value, key):
    raw = struct.unpack("<I", struct.pack("<f", value))[0]
    return struct.pack("<I", raw ^ key)


def synthetic(key=0x12345678, notch=False):
    name = "Квадрат"
    header = ("\x0b\r\n@ Begin\0\r\n-F Synthetic\r\n-S TEST 1\r\n"
              f'-P "{name}" "" ""\r\n-Q {name} 1\r\n-E {name} TEST 1 0.0100 40.00\r\n@ End\r\n').encode("cp1251")
    bmp = b"BM" + struct.pack("<IHHI", 58, 0, 0, 54)
    bmp += struct.pack("<IiiHHIIiiII", 40, 1, 1, 1, 24, 0, 4, 0, 0, 0, 0) + b"\x00\x00\x00\x00"
    binary_header = b"\x01\x00" + bytes(10) + struct.pack("<I", key)
    body = b"\x02" + name.encode("cp1251") + b"\x00"
    for x, y in [(-20, 10), (-10, 10), (-10, 0), (-20, 0)]:
        body += b"\x0a\x01" + number(x, key) + number(y, key) + b"\x05\x00"
    body += b"\x0c\x01\x00"
    if notch:
        body += bytes.fromhex("0d010a000a") + number(0.7, key) + b"\x0b\x00\x00" + bytes.fromhex("26204e0000")
        body += b"\x07" + number(0.5, key) + b"\x09" + number(0, key)
        body += b"\x02" + number(-20, key) + number(10, key)
        body += b"\x03" + number(-20, key) + number(9.3, key) + b"\x00"
    return header + bmp + bytes(16) + binary_header + body


class InspectDsnChecks(unittest.TestCase):
    def test_scale_from_file_key_and_read_only_source(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "synthetic.dsn"
            original = synthetic()
            source.write_bytes(original)
            info = DSN.inspect(source, Path(temporary) / "output")
            self.assertEqual(source.read_bytes(), original)
            self.assertEqual(info["coordinateKey"], "0x12345678")
            self.assertAlmostEqual(info["patterns"][0]["outer"]["widthMm"], 100)
            self.assertAlmostEqual(info["patterns"][0]["outer"]["heightMm"], 100)
            self.assertAlmostEqual(info["patterns"][0]["outer"]["polylineAreaM2"], 0.01)
            self.assertAlmostEqual(info["patterns"][0]["outer"]["polylinePerimeterCm"], 40)

    def test_notch_length_and_contour_index(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "synthetic.dsn"
            source.write_bytes(synthetic(notch=True))
            info = DSN.inspect(source, Path(temporary) / "output")
            self.assertEqual(len(info["cachedNotches"]), 1)
            notch = info["cachedNotches"][0]
            self.assertAlmostEqual(notch["lengthMm"], 7, places=4)
            self.assertEqual(notch["contourVertexIndex"], 0)
            self.assertAlmostEqual(notch["distanceToIndexedVertexMm"], 0)

    def test_variable_presence_flags_and_numeric_attributes(self):
        key = 0x3B7F7342
        data = bytearray()
        for index, flags in enumerate([b"\x03", b"\x05", b"\x05\x03"]):
            data += b"\x0a\x01" + number(index, key) + number(index + 1, key)
            data += b"\x38" + struct.pack("<I", index + 10) + b"\x11" + number(-math.pi / 2, key)
            data += flags + b"\x07\x57" + number(0.7 if index else 2, key) + b"\x58\x64\x00\x00"
        points, stop = DSN.contour(data, 0, len(data), key)
        self.assertEqual(stop, len(data))
        self.assertEqual([p["flags"] for p in points], [[3], [5], [5, 3]])
        self.assertEqual([p["pointId"] for p in points], [10, 11, 12])
        self.assertAlmostEqual(points[0]["attributes"]["field07"]["field57"], 2)
        self.assertAlmostEqual(points[1]["attributes"]["field11"], -math.pi / 2, places=6)

    def test_bad_embedded_preview_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "bad.dsn"
            data = bytearray(synthetic())
            start = data.index(b"BM")
            struct.pack_into("<I", data, start + 2, len(data) * 2)
            source.write_bytes(data)
            with self.assertRaisesRegex(ValueError, "preview size"):
                DSN.inspect(source, Path(temporary) / "output")

    def test_final_editable_vertex_with_unwrapped_attributes_is_retained(self):
        key = 0x12345678
        first = b"\x0a\x01" + number(0, key) + number(0, key) + b"\x38\x01\x00\x00\x00\x05\x00"
        last = b"\x0a\x01" + number(0, key) + number(10, key) + b"\x38\x02\x00\x00\x00\x05"
        last += b"\x57" + number(0, key) + b"\x58\x65\x00\x00"
        points, stop = DSN.contour(first + last, 0, len(first + last), key)
        self.assertEqual(len(points), 2)
        self.assertEqual(stop, len(first + last))
        self.assertEqual(points[-1]["pointId"], 2)
        self.assertEqual(points[-1]["xyMm"], [0, 100])
        self.assertEqual(points[-1]["attributes"]["unwrapped57_58"], {"field57": 0, "field58": 101})

    def test_incomplete_unwrapped_attributes_are_not_silently_accepted(self):
        key = 0x12345678
        data = b"\x0a\x01" + number(0, key) + number(10, key) + b"\x05\x57" + number(0, key) + b"\x58\x65"
        points, stop = DSN.contour(data, 0, len(data), key)
        self.assertEqual(points, [])

    def test_wrong_coordinate_key_cannot_silently_change_scale(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "bad.dsn"
            data = bytearray(synthetic())
            bmp = data.index(b"BM")
            body = bmp + 58 + 16
            struct.pack_into("<I", data, body + 12, 0)
            source.write_bytes(data)
            with self.assertRaises(ValueError):
                DSN.inspect(source, Path(temporary) / "output")

    def test_invalid_magic_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "other.dsn"
            source.write_bytes(b"not a garment pattern")
            with self.assertRaisesRegex(ValueError, "legacy"):
                DSN.inspect(source, Path(temporary) / "output")

    def test_reconstructed_header_rounding_is_a_required_check(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "bad.dsn"
            data = synthetic().replace(b"0.0100 40.00", b"0.0200 40.00")
            source.write_bytes(data)
            with self.assertRaisesRegex(ValueError, "do not match native header"):
                DSN.inspect(source, Path(temporary) / "output")

    def test_cubic_area_and_length_against_analytic_parabola(self):
        curve = {"start": [0, 0], "control1": [1 / 3, 0], "control2": [2 / 3, 1 / 3], "end": [1, 1], "straight": False}
        closing = {"start": [1, 1], "control1": [2 / 3, 2 / 3], "control2": [1 / 3, 1 / 3], "end": [0, 0], "straight": True}
        metrics = DSN.bezier_metrics([curve, closing])
        self.assertAlmostEqual(metrics["areaM2"], 1 / 6e6, places=14)
        expected = (math.sqrt(5) / 2 + math.asinh(2) / 4 + math.sqrt(2)) / 10
        self.assertAlmostEqual(metrics["perimeterCm"], expected, places=10)

    def test_natural_curve_is_continuous_and_passes_through_vertices(self):
        points = [{"xyMm": p, "flags": f} for p, f in [([0, 0], [5]), ([10, 10], [3, 5]),
                  ([20, 0], [5]), ([20, -10], [5]), ([0, -10], [5])]]
        segments = DSN.natural_chord_segments(points)
        self.assertEqual(len(segments), 5)
        for segment in segments:
            self.assertEqual(segment["start"], points[segment["sourceStartIndex"]]["xyMm"])
            self.assertEqual(segment["end"], points[segment["sourceEndIndex"]]["xyMm"])
        a = next(s for s in segments if s["sourceStartIndex"] == 0)
        b = next(s for s in segments if s["sourceStartIndex"] == 1)
        for axis in (0, 1):
            derivative_a = 3 * (a["end"][axis] - a["control2"][axis]) / a["chordKnotWidthMm"]
            derivative_b = 3 * (b["control1"][axis] - b["start"][axis]) / b["chordKnotWidthMm"]
            self.assertAlmostEqual(derivative_a, derivative_b, places=12)
            natural_start = a["start"][axis] - 2 * a["control1"][axis] + a["control2"][axis]
            self.assertAlmostEqual(natural_start, 0, places=12)

    def test_contour_reversal_keeps_area_and_length(self):
        points = [{"xyMm": p, "flags": f} for p, f in [([0, 0], [5]), ([10, 10], [3]),
                  ([20, 0], [5]), ([20, -10], [5]), ([0, -10], [5])]]
        a = DSN.bezier_metrics(DSN.natural_chord_segments(points))
        b = DSN.bezier_metrics(DSN.natural_chord_segments(list(reversed(points))))
        self.assertAlmostEqual(a["areaM2"], b["areaM2"], places=12)
        self.assertAlmostEqual(a["perimeterCm"], b["perimeterCm"], places=10)

    def test_fully_smooth_periodic_variant_is_not_guessed(self):
        points = [{"xyMm": p, "flags": [3]} for p in ([0, 0], [10, 0], [0, 10])]
        with self.assertRaisesRegex(ValueError, "periodic"):
            DSN.natural_chord_segments(points)


if __name__ == "__main__":
    unittest.main()
