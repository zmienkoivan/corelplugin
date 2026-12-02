"""Synthetic size/record framing checks; no customer's pattern data is used."""

import importlib.util
import struct
import unittest
from pathlib import Path


SPEC = importlib.util.spec_from_file_location(
    "dsn_multisize", Path(__file__).with_name("inspect-optitex-dsn-multisize.py")
)
DSN = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(DSN)


KEY = 0x12345678


def keyed_float(value, key=KEY):
    bits = struct.unpack("<I", struct.pack("<f", value))[0]
    return struct.pack("<I", bits ^ key)


def cached_header(part_index=4, point_count=12, size_index=1, quantity=2,
                  optional_ids=False, optional_flag=False):
    """Construct independently tagged u16 part/count/size/quantity fields."""
    data = b"\x6f" + keyed_float(9.0)
    data += b"\x01" + struct.pack("<H", part_index)
    data += b"\x08" + struct.pack("<H", point_count)
    if optional_ids:
        data += b"\x54" + struct.pack("<I", 1001)
        data += b"\x37" + struct.pack("<I", 2002)
    data += b"\x03" + struct.pack("<H", size_index)
    if optional_flag:
        data += b"\x71"
    return data + b"\x04" + struct.pack("<H", quantity)


def framed_record(**fields):
    data = b"synthetic-prefix\x00" + cached_header(**fields)
    name_offset = len(data)
    return data + b"\x02Panel A\x00", name_offset


class CachedSizeHeaderChecks(unittest.TestCase):
    def test_part_index_is_independent_of_size_index(self):
        data, offset = framed_record(part_index=4, size_index=1)
        result = DSN.read_cached_header(data, offset, KEY, 3)
        self.assertEqual(result["partIndex"], 4)
        self.assertEqual(result["declaredPointCount"], 12)
        self.assertEqual(result["sizeIndex"], 1)
        self.assertEqual(result["quantity"], 2)

    def test_editable_object_ids_or_flag_are_not_assigned_a_cached_size(self):
        # This reader supports the observed fixed cached header only. Editable
        # records must remain separate, rather than silently becoming size 0.
        for optional_ids, optional_flag in ((True, False), (False, True), (True, True)):
            with self.subTest(object_ids=optional_ids, flag71=optional_flag):
                data, offset = framed_record(part_index=5, size_index=2, quantity=3,
                                             optional_ids=optional_ids, optional_flag=optional_flag)
                with self.assertRaises(ValueError):
                    DSN.read_cached_header(data, offset, KEY, 3)

    def test_last_of_seven_size_indices_is_retained(self):
        data, offset = framed_record(part_index=1, size_index=6)
        result = DSN.read_cached_header(data, offset, KEY, 7)
        self.assertEqual(result["sizeIndex"], 6)

    def test_size_index_outside_declared_range_is_rejected(self):
        for size_index in (3, 65535):
            with self.subTest(size_index=size_index):
                data, offset = framed_record(size_index=size_index)
                with self.assertRaises(ValueError):
                    DSN.read_cached_header(data, offset, KEY, 3)

    def test_truncated_tagged_header_is_rejected(self):
        header = cached_header()
        for end in range(len(header)):
            with self.subTest(available_bytes=end):
                data = b"synthetic-prefix\x00" + header[:end]
                name_offset = len(data)
                data += b"\x02Panel A\x00"
                with self.assertRaises(ValueError):
                    DSN.read_cached_header(data, name_offset, KEY, 3)

    def test_invalid_name_offset_is_rejected(self):
        data, offset = framed_record()
        for invalid_offset in (-1, len(data), len(data) + 10):
            with self.subTest(name_offset=invalid_offset):
                with self.assertRaises(ValueError):
                    DSN.read_cached_header(data, invalid_offset, KEY, 3)

    def test_unknown_tag_cannot_borrow_previous_records_size(self):
        first, _ = framed_record(part_index=0, size_index=0)
        broken = cached_header(part_index=1, size_index=1)[:-3] + b"\x7e\x02\x00"
        data = first + broken
        offset = len(data)
        data += b"\x02Panel B\x00"
        with self.assertRaises(ValueError):
            DSN.read_cached_header(data, offset, KEY, 3)


class SizeMeasurementChecks(unittest.TestCase):
    def setUp(self):
        self.pieces = [{"name": "Panel A"}, {"name": "Panel B"}]
        self.sizes = [{"name": "S"}, {"name": "M"}, {"name": "L"}]
        # Deliberately interleave pieces/sizes; no row is the default size.
        self.rows = [
            "-E Panel A M 1 0.0200 60.00",
            "-E Panel B L 2 0.0400 80.00",
            "-E Panel A S 1 0.0100 40.00",
            "-E Panel B S 2 0.0200 60.00",
            "-E Panel A L 1 0.0300 70.00",
            "-E Panel B M 2 0.0300 70.00",
        ]

    def parse(self, rows):
        return DSN.parse_size_measurements("\r\n".join(rows), self.pieces, self.sizes)

    def test_every_piece_size_measurement_survives_without_last_size_overwrite(self):
        result = self.parse(self.rows)
        expected = {
            ("Panel A", "S"): (0.01, 40),
            ("Panel A", "M"): (0.02, 60),
            ("Panel A", "L"): (0.03, 70),
            ("Panel B", "S"): (0.02, 60),
            ("Panel B", "M"): (0.03, 70),
            ("Panel B", "L"): (0.04, 80),
        }
        self.assertEqual(set(result), set(expected))
        for pair, (area, perimeter) in expected.items():
            with self.subTest(piece_size=pair):
                self.assertAlmostEqual(result[pair]["areaM2"], area)
                self.assertAlmostEqual(result[pair]["perimeterCm"], perimeter)

    def test_record_order_does_not_change_piece_size_measurements(self):
        self.assertEqual(self.parse(self.rows), self.parse(list(reversed(self.rows))))

    def test_missing_piece_size_measurement_is_rejected(self):
        for missing in range(len(self.rows)):
            with self.subTest(missing_row=missing):
                with self.assertRaises(ValueError):
                    self.parse(self.rows[:missing] + self.rows[missing + 1:])

    def test_duplicate_measurement_is_rejected_even_when_values_match(self):
        with self.assertRaises(ValueError):
            self.parse(self.rows + [self.rows[0]])

    def test_unknown_size_is_rejected_even_when_all_known_sizes_exist(self):
        with self.assertRaises(ValueError):
            self.parse(self.rows + ["-E Panel A UNKNOWN 1 0.0500 90.00"])

    def test_similarly_named_pieces_do_not_share_measurements(self):
        pieces = [{"name": "Panel"}, {"name": "Panel A"}]
        sizes = [{"name": "S"}]
        result = DSN.parse_size_measurements(
            "-E Panel A S 1 0.0200 60.00\n-E Panel S 1 0.0100 40.00", pieces, sizes
        )
        self.assertEqual(set(result), {("Panel", "S"), ("Panel A", "S")})
        self.assertAlmostEqual(result["Panel", "S"]["areaM2"], 0.01)
        self.assertAlmostEqual(result["Panel A", "S"]["areaM2"], 0.02)


if __name__ == "__main__":
    unittest.main()
