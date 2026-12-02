"""Read-only export of observed legacy DSN cached contours for every named size.

Each size is read from its own binary records. No geometry is graded by scaling.
All stitch-contour areas and perimeters must match their own header measurements
before any SVG is exported. This is an experimental reader, not a general CAD SDK.
"""
import argparse
import csv
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import re
import struct
from xml.sax.saxutils import escape

from dsn_natural_chord import natural_chord_segments, bezier_metrics, rounded_header_check, sample_segments

_spec = importlib.util.spec_from_file_location("dsn_legacy", Path(__file__).with_name("inspect-optitex-dsn.py"))
legacy = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(legacy)


def read_cached_header(data, name_offset, key, size_count):
    start = name_offset - 17
    if start < 0 or name_offset >= len(data):
        raise ValueError("Truncated cached contour header")
    raw = data[start:name_offset]
    if (len(raw) != 17 or raw[0] != 0x6F or raw[5] != 1 or raw[8] != 8
            or raw[11] != 3 or raw[14] != 4 or data[name_offset] != 2):
        raise ValueError("Unknown cached contour header framing")
    if abs(legacy.keyed_float(data, start + 1, key) - 9.0) > 1e-6:
        raise ValueError("Unknown cached header numeric variant")
    result = {"headerOffset": start, "partIndex": struct.unpack_from("<H", raw, 6)[0],
              "declaredPointCount": struct.unpack_from("<H", raw, 9)[0],
              "sizeIndex": struct.unpack_from("<H", raw, 12)[0],
              "quantity": struct.unpack_from("<H", raw, 15)[0]}
    if not 0 <= result["sizeIndex"] < size_count:
        raise ValueError("Cached contour size index is outside the named size table")
    if result["declaredPointCount"] < 3 or result["quantity"] < 1:
        raise ValueError("Invalid cached contour point count or quantity")
    return result


def parse_size_measurements(header, pieces, sizes):
    names = {p["name"] for p in pieces}
    size_names = {s["name"] for s in sizes}
    if len(names) != len(pieces) or len(size_names) != len(sizes) or not names or not size_names:
        raise ValueError("Duplicate or empty piece/size identity table")
    result = {}
    for line in header.splitlines():
        if not line.startswith("-E"):
            continue
        match = re.fullmatch(r"-E\s+(.+?)\s+(\S+)\s+(\d+)\s+([\d.]+)\s+([\d.]+)\s*", line)
        if match is None:
            raise ValueError("Unrecognized per-size measurement record")
        name, size, quantity, area, perimeter = match.groups()
        identity = (name, size)
        if name not in names or size not in size_names or identity in result:
            raise ValueError("Unknown or duplicate per-size measurement identity")
        area, perimeter = float(area), float(perimeter)
        if not (math.isfinite(area) and math.isfinite(perimeter) and area > 0 and perimeter > 0 and int(quantity) > 0):
            raise ValueError("Invalid per-size measurements")
        result[identity] = {"areaM2": area, "perimeterCm": perimeter, "quantityField": int(quantity)}
    if set(result) != {(name, size) for name in names for size in size_names}:
        raise ValueError("Missing per-size measurements")
    return result


def pair_marks(inner, outer):
    # Keep both source sets regardless of whether a physical pairing is possible.
    if len(inner) != len(outer) or len(inner) > 8:
        return []
    import itertools
    best = min(itertools.permutations(outer),
               key=lambda candidate: sum(math.dist(a["baseMm"], b["baseMm"]) ** 2 for a, b in zip(inner, candidate)), default=())
    return [{"number": i, "inner": a, "outer": b,
             "distanceMm": math.dist(a["baseMm"], b["baseMm"]),
             "pairing": "nearest 1:1 geometric inference, not original sewing links"}
            for i, (a, b) in enumerate(zip(inner, best), 1)]


def extract(source):
    data = source.read_bytes()
    if not data.startswith(b"\x0b\r\n@ Begin\x00"):
        raise ValueError("Unknown DSN variant")
    header_end = data.index(b"@ End") + 5
    header = data[:header_end].decode("cp1251")
    info = legacy.metadata(header)
    measures = parse_size_measurements(header, info["pieces"], info["sizes"])
    for piece in info["pieces"]:
        # The single-size helper kept only the final -E value. Never expose
        # that value as a piece-wide measurement in a multi-size result.
        piece.pop("headerAreaM2", None)
        piece.pop("headerPerimeterCm", None)
        piece["measurementsBySize"] = {s["name"]: measures[(piece["name"], s["name"])] for s in info["sizes"]}
    bmp = data.find(b"BM", header_end)
    if bmp < 0 or bmp + 54 > len(data):
        raise ValueError("Missing embedded BMP")
    bmp_size = struct.unpack_from("<I", data, bmp + 2)[0]
    if bmp_size < 54 or bmp + bmp_size > len(data):
        raise ValueError("Invalid embedded BMP")
    body = bmp + bmp_size
    while body < len(data) and data[body] == 0:
        body += 1
    if data[body:body + 2] != b"\x01\x00" or body + 16 > len(data):
        raise ValueError("Unknown binary section")
    key = struct.unpack_from("<I", data, body + 12)[0]
    blocks = []
    for piece in info["pieces"]:
        tokens = re.split(r"[_ ]+", piece["name"])
        pattern = b"\x02" + b"[ _]+".join(re.escape(token.encode("cp1251")) for token in tokens) + b"\x00"
        blocks.extend({"name": piece["name"], "offset": body + match.start(), "nameEnd": body + match.end()}
                      for match in re.finditer(pattern, data[body:]))
    blocks.sort(key=lambda block: block["offset"])
    records = []
    for i, block in enumerate(blocks):
        stop = blocks[i + 1]["offset"] if i + 1 < len(blocks) else len(data)
        choices = []
        start = data.find(b"\x0a\x01", block["nameEnd"], stop)
        while start >= 0:
            points, end = legacy.contour(data, start, stop, key)
            if len(points) >= 3:
                choices.append((points, start, end))
            start = data.find(b"\x0a\x01", max(start + 2, end), stop)
        if not choices:
            raise ValueError(f"No decodable contour in named record @{block['offset']}")
        points, start, end = max(choices, key=lambda candidate: len(candidate[0]))
        record = dict(block, contourOffset=start, contourEnd=end, blockEnd=stop,
                      points=points, **legacy.dimensions(points))
        cached = all(p["pointId"] is None for p in points)
        record["recordKind"] = "cached_full_size" if cached else "editable_source"
        if cached:
            record.update(read_cached_header(data, block["offset"], key, len(info["sizes"])))
            if record["declaredPointCount"] != len(points):
                raise ValueError("Cached contour vertex count differs from its binary header")
            if record["partIndex"] != next(j for j, p in enumerate(info["pieces"]) if p["name"] == record["name"]):
                raise ValueError("Binary part index does not match the declared piece table")
            record["sizeName"] = info["sizes"][record["sizeIndex"]]["name"]
            segments = natural_chord_segments(points)
            record["spline"] = {"method": "natural cubic/chord, split at corners; experimentally reconstructed",
                                "vendorAlgorithmConfirmed": False, "segments": segments,
                                "metrics": bezier_metrics(segments), "boundsMm": legacy.curve_bounds(segments)}
        records.append(record)
    marks = legacy.cached_notches(data, records, key)
    by_offset = {r["offset"]: r for r in records}
    for mark in marks:
        mark["sizeIndex"] = by_offset[mark["contourRecordOffset"]]["sizeIndex"]
        mark["sizeName"] = by_offset[mark["contourRecordOffset"]]["sizeName"]
    patterns = []
    for size_index, size in enumerate(info["sizes"]):
        for piece in info["pieces"]:
            family = [r for r in records if r["recordKind"] == "cached_full_size"
                      and r["name"] == piece["name"] and r["sizeIndex"] == size_index]
            if len(family) != 2:
                raise ValueError(f"Expected two source outlines for {piece['name']} / {size['name']}")
            inner, outer = sorted(family, key=lambda r: r["spline"]["metrics"]["areaM2"])
            measure = measures[(piece["name"], size["name"])]
            check = rounded_header_check(inner["spline"]["metrics"], measure["areaM2"], measure["perimeterCm"])
            if not check["bothWithinHeaderRounding"]:
                raise ValueError(f"Native header measurement mismatch for {piece['name']} / {size['name']}")
            if inner["quantity"] != piece.get("quantity", 1) or outer["quantity"] != piece.get("quantity", 1):
                raise ValueError("Binary piece quantity mismatch")
            inner_marks = [m for m in marks if m["contourRecordOffset"] == inner["offset"]]
            outer_marks = [m for m in marks if m["contourRecordOffset"] == outer["offset"]]
            patterns.append({"name": piece["name"], "sizeName": size["name"], "sizeIndex": size_index,
                             "quantity": piece.get("quantity", 1), "inner": inner, "outer": outer,
                             "notchPairs": pair_marks(inner_marks, outer_marks),
                             "sourceHeaderMeasurements": measure, "nativeHeaderCheck": check,
                             "classification": "smaller/larger cached source outlines, interpreted as stitch/cut"})
    # The binary size-name chain and following base-size field are retained.
    chain = b"\x03" + b"\x00\x03".join(s["name"].encode("cp1251") for s in info["sizes"]) + b"\x00\x05"
    where = data.find(chain, body, blocks[0]["offset"])
    base_index = None
    if where >= 0 and where + len(chain) + 2 <= len(data):
        base_index = struct.unpack_from("<H", data, where + len(chain))[0]
        if not 0 <= base_index < len(info["sizes"]):
            raise ValueError("Base-size field is outside the declared size table")
    info.update({"sourceName": source.name, "sourceSize": len(data), "sourceSha256": hashlib.sha256(data).hexdigest(),
                 "binaryOffset": body, "coordinateKey": f"0x{key:08X}",
                 "coordinateUnit": "source centimetres converted to millimetres",
                 "scaleValidation": "each size independently matches both native header area and perimeter; no control square in this sample",
                 "baseSizeIndex": base_index, "baseSizeName": info["sizes"][base_index]["name"] if base_index is not None else None,
                 "baseSizeFieldStatus": "observed binary field; source contour equality audited separately",
                 "contourRecords": records, "cachedNotches": marks, "patterns": patterns,
                 "experimental": True, "sizesGeneratedByScaling": False,
                 "warnings": ["Curve interpolation is experimentally reconstructed, not an official DSN specification.",
                              "Full cached size contours are exported directly; grade arrays are researched separately.",
                              "Physical notch pairs are inferred geometrically; sewing partners are not decoded."]})
    return info, data[bmp:bmp + bmp_size]


def export(info, preview, output):
    output.mkdir(parents=True, exist_ok=True)
    (output / "inspection.json").write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")
    (output / "notches.json").write_text(json.dumps(info["cachedNotches"], ensure_ascii=False, indent=2), encoding="utf-8")
    (output / "embedded-preview.bmp").write_bytes(preview)
    with (output / "dimensions.csv").open("w", encoding="utf-8-sig", newline="") as handle:
        writer = csv.writer(handle, delimiter=";")
        writer.writerow(["size", "piece", "quantity", "cut_width_mm", "cut_height_mm", "stitch_width_mm", "stitch_height_mm", "notch_pairs", "stitch_area_m2", "stitch_perimeter_cm", "native_header_check"])
        for pattern in info["patterns"]:
            inner, outer = pattern["inner"], pattern["outer"]
            ib, ob = inner["spline"]["boundsMm"], outer["spline"]["boundsMm"]
            writer.writerow([pattern["sizeName"], pattern["name"], pattern["quantity"],
                             *[f"{v:.4f}" for v in (ob[2] - ob[0], ob[3] - ob[1], ib[2] - ib[0], ib[3] - ib[1])],
                             len(pattern["notchPairs"]), f"{inner['spline']['metrics']['areaM2']:.9f}",
                             f"{inner['spline']['metrics']['perimeterCm']:.6f}", "PASS"])
    for size in info["sizes"]:
        slug = re.sub(r"[^\w-]", "_", size["name"])
        folder = output / "sizes" / slug
        folder.mkdir(parents=True, exist_ok=True)
        patterns = [p for p in info["patterns"] if p["sizeName"] == size["name"]]
        # Reuse the already audited cubic SVG writer, with size-explicit labels.
        labeled = [dict(p, name=p["name"] + "_" + p["sizeName"]) for p in patterns]
        legacy.export_patterns({"patterns": labeled, "cachedNotches": info["cachedNotches"]}, folder)
    render_families(info, output / "size-families.png")
    lines = ["DSN: комплект по всем сохранённым размерам", "", "Размеры: " + ", ".join(s["name"] for s in info["sizes"]),
             "Базовый размер: " + str(info["baseSizeName"]),
             f"Комплектов: {len(info['sizes'])}; деталей по размерам: {len(info['patterns'])}.",
             f"Полных исходных контуров реза/стачивания: {sum(r['recordKind'] == 'cached_full_size' for r in info['contourRecords'])}.",
             f"Исходных штрихов надсечек: {len(info['cachedNotches'])}.", "",
             "Все размеры прочитаны из отдельных бинарных контуров. Масштабированные копии не создавались.",
             f"Для всех {len(info['patterns'])} сочетаний деталь/размер площади и периметры отдельно сверены с собственными числами заголовка; несовпадение останавливает экспорт.",
             "SVG лежат в sizes/<размер>. Красный — рез; синий — стачивание; оранжевые штрихи — исходные надсечки.",
             "Размеры холста SVG заданы в миллиметрах, 1:1. Окружающее белое поле не является припуском.",
             "В dimensions.csv указаны габариты лекал, а не мерки человека или готового изделия.",
             "Рукав имеет количество 2; SVG содержит одно исходное лекало рукава. Зеркальность второй стороны следует проверить.",
             "Планка горловины сохранена отдельно. В шаблоне Vanya Tools 1.2.94 для неё пока нет собственной роли.",
             "Кривые восстановлены экспериментальным методом; до производства сверить с исходной САПР.",
             "Исходные связи сшивания между разными деталями не заявляются расшифрованными.",
             "Исходный DSN не изменялся; пользовательская геометрия не отправлялась в публичный репозиторий."]
    (output / "README-ru.txt").write_text("\n".join(lines) + "\n", encoding="utf-8-sig")


def render_families(info, path):
    from PIL import Image, ImageDraw, ImageFont
    image = Image.new("RGB", (1400, 1150), "white")
    draw = ImageDraw.Draw(image)
    try:
        font = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 23)
        small = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 17)
    except OSError:
        font,small=ImageFont.load_default(size=23),ImageFont.load_default(size=17)
    draw.text((20, 12), "DSN: исходная размерная сетка " + " / ".join(s["name"] for s in info["sizes"]), fill="#173f59", font=font)
    draw.text((20, 47), "Сохранены отдельные контуры каждого размера. Здесь показан рез; SVG также содержат стачивание и надсечки.", fill="#555555", font=small)
    colors = ["#7756b3", "#0f8a9d", "#24864c", "#d39b00", "#e06b24", "#cc4562", "#274f9d"]
    for i, size in enumerate(info["sizes"]):
        x = 25 + i * 185
        draw.line((x, 91, x + 36, 91), fill=colors[i % len(colors)], width=3)
        draw.text((x + 45, 77), size["name"], fill="#333333", font=small)
    for index, piece in enumerate(info["pieces"]):
        family = [p for p in info["patterns"] if p["name"] == piece["name"]]
        points = [sample_segments(p["outer"]["spline"]["segments"], 64) for p in family]
        all_points = [point for contour in points for point in contour]
        left, right = min(p[0] for p in all_points), max(p[0] for p in all_points)
        bottom, top = min(p[1] for p in all_points), max(p[1] for p in all_points)
        x0, y0 = (index % 2) * 700 + 20, (index // 2) * 505 + 132
        scale = min(650 / (right - left), 435 / (top - bottom))
        draw.text((x0, y0), piece["name"] + " · " + str(piece.get("quantity", 1)) + " шт.", fill="#173f59", font=font)
        for i, contour in enumerate(points):
            placed = [(x0 + 10 + (p[0] - left) * scale, y0 + 43 + (top - p[1]) * scale) for p in contour]
            draw.line(placed + placed[:1], fill=colors[i % len(colors)], width=2)
    image.save(path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    info, preview = extract(args.source)
    export(info, preview, args.output)
    print(json.dumps({"sizes": [s["name"] for s in info["sizes"]], "baseSize": info["baseSizeName"],
                      "patterns": len(info["patterns"]), "cachedContours": sum(r["recordKind"] == "cached_full_size" for r in info["contourRecords"]),
                      "notchStrokes": len(info["cachedNotches"]), "headerChecksPassed": len(info["patterns"])}, ensure_ascii=True))
