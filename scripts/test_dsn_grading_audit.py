"""Synthetic byte fixtures only; customer source files are never test fixtures."""
import contextlib
import hashlib
import importlib.util
import io
import json
import struct
import tempfile
import unittest
from pathlib import Path

SPEC = importlib.util.spec_from_file_location("dsn_audit", Path(__file__).with_name("inspect-optitex-dsn-grading.py"))
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


class AuditChecks(unittest.TestCase):
    KEY = 0x3B7F7342

    def keyed(self, value):
        return struct.pack("<I", struct.unpack("<I", struct.pack("<f", value))[0] ^ self.KEY)

    def pair(self, x, y):
        return self.keyed(x) + self.keyed(y)

    def fixture(self, folder, broken_link=False):
        header = b"@ Begin\x00\r\n-S  TEST  1\r\n@ End"
        bmp = b"BM" + struct.pack("<I", 54) + bytes(48)
        data = bytearray(header + b"\x00\x00" + bmp + bytes(10))
        body = len(data)
        data.extend(b"\x01\x00\x03TEST\x00\x7e\xee")
        data.extend(b"\x6f" + self.keyed(9) + b"\x01\x00\x00\x08\x04\x00\x03\x00\x00\x04\x01\x00")
        name_offset = len(data)
        data.extend(b"\x02Synthetic\x00")
        name_end = len(data)
        data.extend(b"\x41" + self.keyed(1.2) + self.pair(10, 20) + self.keyed(0))
        contour_offset = len(data)
        points = []
        for i, (x, y) in enumerate([(0, 0), (10, 0), (10, 10), (0, 10)], 1):
            points.append(dict(offset=len(data), xyMm=[x*10, y*10], flags=[5], pointId=i, attributes={}))
            data.extend(b"\x0a\x01" + self.pair(x, y) + b"\x38" + struct.pack("<I", i) + b"\x05\x00")
        contour_end = len(data)
        data.extend(b"\x0c\x02\x00")
        data.extend(b"\x0d\x01\x0a\x00\x38\x05\x00\x00\x00\x37\x00\x00\x0a" + self.keyed(.7) + b"\x0b\x00\x00")
        data.extend(bytes.fromhex("0c000005010026204e000007") + self.keyed(.5) + b"\x09" + self.keyed(0))
        data.extend(b"\x02" + self.pair(0, 0) + b"\x03" + self.pair(0, .7) + b"\x00")
        data.extend(b"\x0d\x01\x06\x00\x02" + self.pair(0, 0) + b"\x03" + self.pair(0, 10) + b"\x26\x11\x27\x00\x00\x00")
        data.extend(b"\x38\x01\x00\x00\x00\x3f\x12" + self.pair(0, 0) + bytes.fromhex("00000905000000080a0100"))
        for tag, value in [(0x10,0),(0x0B,0),(0x0C,0),(0x0D,0),(0x0E,0),(0x0F,.9 if broken_link else .7)]:
            data.extend(bytes([tag]) + self.keyed(value))
        data.extend(bytes(3))
        source = folder / "synthetic.dsn"
        source.write_bytes(data)
        inspection = folder / "inspection.json"
        inspection.write_text(json.dumps(dict(sourceSha256=hashlib.sha256(data).hexdigest(), coordinateKey=hex(self.KEY),
            binaryOffset=body, sizes=[dict(name="TEST",quantity=1)], contourRecords=[dict(offset=name_offset, name="Synthetic",
            nameEnd=name_end, contourOffset=contour_offset, contourEnd=contour_end, blockEnd=len(data), points=points)])), encoding="utf-8")
        return source, inspection

    def test_inventory_and_internal_notch_link(self):
        with tempfile.TemporaryDirectory() as temporary, contextlib.redirect_stdout(io.StringIO()):
            folder = Path(temporary)
            source, inspection = self.fixture(folder)
            before = source.read_bytes()
            result = MODULE.audit(source, inspection, folder / "audit")
            self.assertEqual(source.read_bytes(), before)
            self.assertEqual(result["taggedSizeNames"][0]["value"], "TEST")
            self.assertEqual(result["observedContourSizeIndices"], [0])
            self.assertEqual(result["decodedVertexCount"], 4)
            self.assertEqual(len(result["decodedNotches"]), 1)
            self.assertEqual(len(result["decodedBaselines"]), 1)
            self.assertEqual(len(result["decodedNotchLinks"]), 1)
            link = result["decodedNotchLinks"][0]
            self.assertTrue(link["sourceVertexPresentInContour"])
            self.assertEqual(link["coordinateResidualMm"], 0)
            self.assertEqual(result["unexplainedContourStartMarkers"], [])
            self.assertTrue(any("7e ee" in r["hex"] for r in result["unknownRanges"]))
            self.assertEqual(result["knownByteCount"] + result["unknownByteCount"], len(before))
            self.assertTrue((folder / "audit" / "all-string-candidates.json").exists())

    def test_mismatched_inspection_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            source, inspection = self.fixture(folder)
            source.write_bytes(source.read_bytes() + b"bad")
            with self.assertRaisesRegex(ValueError, "different source"):
                MODULE.audit(source, inspection, folder / "audit")

    def test_nonmatching_notch_coordinates_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            source, inspection = self.fixture(folder, broken_link=True)
            with self.assertRaisesRegex(ValueError, "coordinates do not reproduce"):
                MODULE.audit(source, inspection, folder / "audit")


if __name__ == "__main__":
    unittest.main()
