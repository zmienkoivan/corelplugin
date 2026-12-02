"""Read-only inspection of the observed legacy DSN structure.

This is an experimental geometry inspector, not a general DSN/CAD importer.
It preserves byte offsets and raw point flags and never edits the input file.
"""

import argparse
import hashlib
import itertools
import json
import math
import re
import struct
from pathlib import Path
from xml.sax.saxutils import escape

from dsn_natural_chord import natural_chord_segments, bezier_metrics, rounded_header_check, sample_segments, bezier_point


def keyed_float(data, offset, key):
    value = struct.unpack_from("<I", data, offset)[0] ^ key
    result = struct.unpack("<f", struct.pack("<I", value))[0]
    if not math.isfinite(result) or abs(result) > 100_000:
        raise ValueError("Invalid coordinate")
    return result


def xy(data, offset, key):
    return [keyed_float(data, offset, key) * 10, keyed_float(data, offset + 4, key) * 10]


def contour(data, start, end, key):
    points = []
    pos = start
    while pos + 12 <= end and data[pos : pos + 2] == b"\x0a\x01":
        begin = pos
        try:
            coordinate = xy(data, pos + 2, key)
        except ValueError:
            break
        pos += 10
        point_id = None
        attributes = {}
        flags = []
        for _ in range(12):
            if pos >= end or data[pos] == 0:
                break
            tag = data[pos]
            if tag in (3, 5):
                flags.append(tag)
                pos += 1
            elif tag == 0x38 and pos + 5 <= end:
                point_id = struct.unpack_from("<I", data, pos + 1)[0]
                pos += 5
            elif tag == 0x11 and pos + 5 <= end:
                attributes["field11"] = keyed_float(data, pos + 1, key)
                pos += 5
            elif tag == 7 and pos + 10 <= end and data[pos + 1] == 0x57 and data[pos + 6] == 0x58:
                attributes["field07"] = {"field57": keyed_float(data, pos + 2, key),
                                         "field58": struct.unpack_from("<H", data, pos + 7)[0]}
                pos += 9
            elif tag == 0x57 and pos + 9 <= end and data[pos + 5] == 0x58:
                # The last vertex of an editable mirrored contour can carry
                # 57/58 directly, without wrapper07 or an intermediate zero.
                # Retain this observed framing separately; its semantics are
                # not assumed identical to the wrapped seam-allowance object.
                attributes["unwrapped57_58"] = {"field57": keyed_float(data, pos + 1, key),
                                                "field58": struct.unpack_from("<H", data, pos + 6)[0]}
                pos += 8
            else:
                break
        if not flags or pos >= end or data[pos] != 0:
            break
        points.append({"offset": begin, "xyMm": coordinate, "flags": flags,
                       "pointId": point_id, "attributes": attributes})
        pos += 1
    return points, pos


def dimensions(points):
    coords = [p["xyMm"] for p in points]
    left = min(p[0] for p in coords)
    right = max(p[0] for p in coords)
    top = max(p[1] for p in coords)
    bottom = min(p[1] for p in coords)
    area = abs(sum(coords[i][0] * coords[(i + 1) % len(coords)][1] -
                   coords[(i + 1) % len(coords)][0] * coords[i][1] for i in range(len(coords)))) / 2
    perimeter = sum(math.dist(coords[i], coords[(i + 1) % len(coords)]) for i in range(len(coords)))
    return {"boundsMm": [left, bottom, right, top], "widthMm": right - left,
            "heightMm": top - bottom, "polylineAreaM2": area / 1e6,
            "polylinePerimeterCm": perimeter / 10}


def curve_bounds(segments):
    values = []
    for segment in segments:
        values.extend([segment["start"], segment["end"]])
        for axis in (0, 1):
            p, c, d, q = (segment[k][axis] for k in ("start", "control1", "control2", "end"))
            a, b, c0 = 3 * (-p + 3 * c - 3 * d + q), 6 * (p - 2 * c + d), 3 * (c - p)
            roots = []
            if abs(a) < 1e-10:
                if abs(b) > 1e-10:
                    roots.append(-c0 / b)
            else:
                discriminant = b * b - 4 * a * c0
                if discriminant >= 0:
                    roots.extend([(-b - math.sqrt(discriminant)) / (2 * a), (-b + math.sqrt(discriminant)) / (2 * a)])
            values.extend(bezier_point(segment, t) for t in roots if 0 < t < 1)
    return [min(p[0] for p in values), min(p[1] for p in values),
            max(p[0] for p in values), max(p[1] for p in values)]


def svg_path(record, place):
    if "spline" not in record:
        points = [place(p["xyMm"]) for p in record["points"]]
        return "M " + " L ".join(f"{x:.6f},{y:.6f}" for x, y in points) + " Z"
    segments = record["spline"]["segments"]
    first = place(segments[0]["start"])
    commands = [f"M {first[0]:.6f},{first[1]:.6f}"]
    for segment in segments:
        end = place(segment["end"])
        if segment["straight"]:
            commands.append(f"L {end[0]:.6f},{end[1]:.6f}")
        else:
            c, d = place(segment["control1"]), place(segment["control2"])
            commands.append(f"C {c[0]:.6f},{c[1]:.6f} {d[0]:.6f},{d[1]:.6f} {end[0]:.6f},{end[1]:.6f}")
    return " ".join(commands) + " Z"


def metadata(header):
    result = {"sizes": [], "pieces": []}
    for line in header.splitlines():
        if line.startswith("-F"):
            result["style"] = line[2:].strip()
        match = re.match(r"-S\s+(\S+)\s+(\d+)", line)
        if match:
            result["sizes"].append({"name": match[1], "quantity": int(match[2])})
        match = re.match(r'-P\s+"([^"]+)"\s+"([^"]*)"\s+"([^"]*)"', line)
        if match:
            result["pieces"].append({"name": match[1], "labelFields": [match[2], match[3]]})
        match = re.match(r"-Q\s+(.+?)\s+(\d+)\s*$", line)
        if match:
            for piece in result["pieces"]:
                if piece["name"] == match[1]:
                    piece["quantity"] = int(match[2])
        match = re.match(r"-E\s+(.+?)\s+(\S+)\s+(\d+)\s+([\d.]+)\s+([\d.]+)", line)
        if match:
            for piece in result["pieces"]:
                if piece["name"] == match[1]:
                    piece["headerAreaM2"] = float(match[4])
                    piece["headerPerimeterCm"] = float(match[5])
    return result


def cached_notches(data, blocks, key):
    result = []
    for match in re.finditer(rb"\x0d\x01\x0a\x00\x0a", data):
        pos = match.start() + 4
        if pos + 42 > len(data) or data[pos + 5] != 0x0B or data[pos + 8 : pos + 13] != bytes.fromhex("26204e0000"):
            continue
        length = keyed_float(data, pos + 1, key) * 10
        index = struct.unpack_from("<H", data, pos + 6)[0]
        cursor = pos + 13
        extra = None
        if data[cursor] == 0x10:
            extra = keyed_float(data, cursor + 1, key)
            cursor += 5
        if cursor + 29 > len(data):
            continue
        if data[cursor] != 7 or data[cursor + 5] != 9 or data[cursor + 10] != 2 or data[cursor + 19] != 3 or data[cursor + 28] != 0:
            continue
        parent = next((b for b in blocks if b["contourEnd"] <= match.start() < b["blockEnd"]), None)
        if parent is None or any(p["pointId"] is not None for p in parent["points"]):
            continue
        base, tip = xy(data, cursor + 11, key), xy(data, cursor + 20, key)
        measured = math.dist(base, tip)
        if not (0.1 <= length <= 50 and abs(length - measured) <= 0.02 and index < len(parent["points"])):
            raise ValueError(f"Invalid notch record at {match.start()}")
        result.append({"offset": match.start(), "partName": parent["name"],
                       "contourRecordOffset": parent["offset"], "contourVertexIndex": index,
                       "baseMm": base, "tipMm": tip, "lengthMm": measured,
                       "declaredLengthMm": length, "field07": keyed_float(data, cursor + 1, key),
                       "offsetAlongCm": keyed_float(data, cursor + 6, key), "field10": extra,
                       "distanceToIndexedVertexMm": math.dist(base, parent["points"][index]["xyMm"])})
    return result


def select_patterns(info):
    result = []
    for piece in info["pieces"]:
        records = [r for r in info["contourRecords"] if r["name"] == piece["name"] and all(p["pointId"] is None for p in r["points"])]
        if len(records) not in (1, 2):
            raise ValueError(f"Ambiguous cached contour count for {piece['name']}: {len(records)}")
        records.sort(key=lambda r: r["polylineAreaM2"])
        inner, outer = records[0], records[-1]
        inner_marks = [m for m in info["cachedNotches"] if m["contourRecordOffset"] == inner["offset"]]
        outer_marks = [m for m in info["cachedNotches"] if m["contourRecordOffset"] == outer["offset"]]
        pairs = []
        if inner is not outer and len(inner_marks) == len(outer_marks) and len(inner_marks) <= 8:
            assignments = itertools.permutations(outer_marks)
            best = min(assignments, key=lambda permutation: sum(math.dist(a["baseMm"], b["baseMm"]) ** 2 for a, b in zip(inner_marks, permutation)), default=())
            for index, (a, b) in enumerate(zip(inner_marks, best), 1):
                distance = math.dist(a["baseMm"], b["baseMm"])
                pairs.append({"number": index, "inner": a, "outer": b,
                              "distanceMm": distance, "pairing": "nearest 1:1 geometric inference"})
        result.append({"name": piece["name"], "quantity": piece.get("quantity", 1), "inner": inner,
                       "outer": outer, "notchPairs": pairs,
                       "classification": "smaller/larger cached outlines; interpreted as stitch/cut, not original record names"})
    return result


def inspect(source, output):
    data = source.read_bytes()
    if not data.startswith(b"\x0b\r\n@ Begin\x00"):
        raise ValueError("This inspector only recognizes the observed legacy @ Begin DSN variant")
    end = data.index(b"@ End") + len(b"@ End")
    header = data[:end].decode("cp1251", errors="replace")
    info = metadata(header)
    output.mkdir(parents=True, exist_ok=True)
    bmp = data.find(b"BM", end)
    if bmp < 0 or bmp + 54 >= len(data):
        raise ValueError("No valid embedded preview")
    bmp_size = struct.unpack_from("<I", data, bmp + 2)[0]
    if bmp_size < 54 or bmp + bmp_size > len(data):
        raise ValueError("Invalid preview size")
    (output / "embedded-preview.bmp").write_bytes(data[bmp : bmp + bmp_size])
    body = bmp + bmp_size
    while body < len(data) and data[body] == 0:
        body += 1
    if data[body : body + 2] != b"\x01\x00":
        raise ValueError("Unknown binary section header")
    # In this observed legacy header the zero-float field gives the keyed-float mask.
    key = struct.unpack_from("<I", data, body + 12)[0]
    info.update({"sourceName": source.name, "sourceSize": len(data),
                 "sourceSha256": hashlib.sha256(data).hexdigest(), "binaryOffset": body,
                 "coordinateKey": f"0x{key:08X}", "coordinateUnit": "centimeter; calibration square verified separately",
                 "experimental": True, "warnings": ["Natural cubic/chord interpolation is independently inferred; its area/perimeter must match rounded native header measurements.",
                                                       "Repeated contour records are retained, not silently classified as cut or stitch.",
                                                       "No grading rules or seam-pair relationships are claimed decoded."]})
    blocks = []
    for piece in info["pieces"]:
        tokens = re.split(r"[_ ]+", piece["name"])
        pattern = b"\x02" + b"[ _]+".join(re.escape(t.encode("cp1251")) for t in tokens) + b"\x00"
        for match in re.finditer(pattern, data[body:]):
            blocks.append({"name": piece["name"], "offset": body + match.start(), "nameEnd": body + match.end()})
    blocks.sort(key=lambda item: item["offset"])
    decoded = []
    for i, block in enumerate(blocks):
        stop = blocks[i + 1]["offset"] if i + 1 < len(blocks) else len(data)
        choices = []
        start = data.find(b"\x0a\x01", block["nameEnd"], stop)
        while start >= 0:
            candidate, point_end = contour(data, start, stop, key)
            if len(candidate) >= 3:
                choices.append((candidate, start, point_end))
            start = data.find(b"\x0a\x01", max(start + 2, point_end), stop)
        if not choices:
            continue
        points, start, point_end = max(choices, key=lambda c: len(c[0]))
        if len(points) < 3:
            continue
        item = dict(block, contourOffset=start, contourEnd=point_end, blockEnd=stop,
                    points=points, **dimensions(points))
        decoded.append(item)
    info["contourRecords"] = decoded
    for record in decoded:
        if all(p["pointId"] is None for p in record["points"]):
            segments = natural_chord_segments(record["points"])
            record["spline"] = {"method": "natural cubic x(t),y(t), chord-length knots, split at points without flag03",
                                "vendorAlgorithmConfirmed": False, "segments": segments,
                                "metrics": bezier_metrics(segments), "boundsMm": curve_bounds(segments)}
    info["cachedNotches"] = cached_notches(data, decoded, key)
    info["patterns"] = select_patterns(info)
    for pattern in info["patterns"]:
        piece = next(p for p in info["pieces"] if p["name"] == pattern["name"])
        check = rounded_header_check(pattern["inner"]["spline"]["metrics"], piece["headerAreaM2"], piece["headerPerimeterCm"])
        pattern["nativeHeaderCheck"] = check
        if not check["bothWithinHeaderRounding"]:
            raise ValueError(f"Reconstructed curves do not match native header for {pattern['name']}; stop before SVG export")
    calibration = next((p for p in info["patterns"] if "квадрат" in p["name"].lower()), None)
    if calibration is None or abs(calibration["outer"]["widthMm"] - 100) > 0.01 or abs(calibration["outer"]["heightMm"] - 100) > 0.01:
        raise ValueError("Calibration square is not 100 x 100 mm; do not use guessed scale")
    (output / "inspection.json").write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")
    (output / "notches.json").write_text(json.dumps(info["cachedNotches"], ensure_ascii=False, indent=2), encoding="utf-8")
    render_svg(info, output / "contours-inspection.svg")
    export_patterns(info, output)
    render_overview(info, output / "patterns-overview.png")
    report(info, output / "report.txt")
    for item in decoded:
        print(f'{item["name"]} @{item["offset"]}: {len(item["points"])} vertices; '
              f'{item["widthMm"]:.2f} x {item["heightMm"]:.2f} mm; '
              f'poly area {item["polylineAreaM2"]:.5f} m2; perimeter {item["polylinePerimeterCm"]:.2f} cm')
    print(f"Decoded {len(decoded)} contour records, {len(info['cachedNotches'])} cached notch strokes, "
          f"{sum(len(p['notchPairs']) for p in info['patterns'])} inner/outer notch pairs; key=0x{key:08X}; output={output}")
    return info


def render_svg(info, path):
    records = info["contourRecords"]
    cols = 4
    width = 1400
    cell_w, cell_h = 350, 480
    rows = (len(records) + cols - 1) // cols
    svg = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{rows * cell_h + 50}" viewBox="0 0 {width} {rows * cell_h + 50}">',
           '<rect width="100%" height="100%" fill="white"/>',
           '<text x="12" y="24" font-family="Arial" font-size="16">Legacy DSN: cached cubic splines + editable source vertices (experimental inspection)</text>']
    for i, record in enumerate(records):
        x, y = (i % cols) * cell_w, (i // cols) * cell_h + 50
        left, bottom, right, top = record["boundsMm"]
        scale = min((cell_w - 35) / max(1, right - left), (cell_h - 80) / max(1, top - bottom))
        def place(p):
            return (x + 15 + (p[0] - left) * scale, y + 65 + (top - p[1]) * scale)
        coords = [place(p["xyMm"]) for p in record["points"]]
        path_data = svg_path(record, place)
        svg += [f'<text x="{x + 12}" y="{y + 18}" font-family="Arial" font-size="14">{escape(record["name"])} @{record["offset"]}</text>',
                f'<text x="{x + 12}" y="{y + 38}" font-family="Arial" font-size="12">{record["widthMm"]:.1f} x {record["heightMm"]:.1f} mm; {len(coords)} vertices</text>',
                f'<path d="{path_data}" fill="#f0f5f8" stroke="#154b70" stroke-width="1"/>']
        for (a, b), point in zip(coords, record["points"]):
            color = "#e25420" if point["flags"][0] == 5 else "#339965"
            svg.append(f'<circle cx="{a:.3f}" cy="{b:.3f}" r="1.7" fill="{color}"/>')
    svg.append("</svg>")
    path.write_text("\n".join(svg), encoding="utf-8")


def export_patterns(info, output):
    for index, pattern in enumerate(info["patterns"], 1):
        outer, inner = pattern["outer"], pattern["inner"]
        left, bottom, right, top = outer["spline"]["boundsMm"]
        margin = 12
        width, height = outer["widthMm"] + 2 * margin, outer["heightMm"] + 2 * margin
        svg = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{width:.5f}mm" height="{height:.5f}mm" viewBox="0 0 {width:.5f} {height:.5f}">',
               f'<title>{escape(pattern["name"])} — reconstructed natural/chord cubic curves; native header rounding verified</title>',
               '<desc>Red: larger cached contour. Blue: smaller cached contour. Orange: original notch strokes. Units: mm. Reconstructed curves match rounded native area/perimeter; vendor algorithm is not officially specified.</desc>']
        for kind, record, color in [("outer", outer, "#d34827"), ("inner", inner, "#2573a9")]:
            if kind == "inner" and inner is outer:
                continue
            path_data = svg_path(record, lambda p: (margin + p[0] - left, margin + top - p[1]))
            svg.append(f'<path id="{kind}" data-record-offset="{record["offset"]}" d="{path_data}" fill="none" stroke="{color}" stroke-width="0.2"/>')
            for number, mark in enumerate((m for m in info["cachedNotches"] if m["contourRecordOffset"] == record["offset"]), 1):
                a, b = mark["baseMm"], mark["tipMm"]
                svg.append(f'<line id="{kind}-notch-{number}" data-source-offset="{mark["offset"]}" '
                           f'x1="{margin + a[0] - left:.5f}" y1="{margin + top - a[1]:.5f}" '
                           f'x2="{margin + b[0] - left:.5f}" y2="{margin + top - b[1]:.5f}" stroke="#d57c00" stroke-width="0.35"/>')
        svg.append("</svg>")
        slug = "".join(c if c.isalnum() or c in "_-" else "-" for c in pattern["name"])
        (output / f"{index:02d}-{slug}-inspection-1to1.svg").write_text("\n".join(svg), encoding="utf-8")


def render_overview(info, path):
    try:
        from PIL import Image, ImageDraw, ImageFont
    except ImportError:
        return
    cell_w, cell_h, columns = 500, 650, 3
    patterns = info["patterns"]
    rows = (len(patterns) + columns - 1) // columns
    image = Image.new("RGB", (columns * cell_w, rows * cell_h + 75), "white")
    draw = ImageDraw.Draw(image)
    font_file = Path("C:/Windows/Fonts/segoeui.ttf")
    font = ImageFont.truetype(str(font_file), 18) if font_file.exists() else ImageFont.load_default()
    small = ImageFont.truetype(str(font_file), 14) if font_file.exists() else ImageFont.load_default()
    draw.text((15, 10), "DSN: извлечённые контуры и исходные надсечки", font=font, fill="#173f59")
    draw.text((15, 40), "Кубические кривые: площади и периметры сверены с заголовком. Оранжевые метки — исходные надсечки.", font=small, fill="#555555")
    for index, pattern in enumerate(patterns):
        origin_x, origin_y = (index % columns) * cell_w, (index // columns) * cell_h + 75
        outer = pattern["outer"]
        left, bottom, right, top = outer["spline"]["boundsMm"]
        scale = min((cell_w - 45) / max(1, right - left), (cell_h - 125) / max(1, top - bottom))
        draw.text((origin_x + 12, origin_y + 5), f'{pattern["name"]} · {pattern["quantity"]} шт.', font=font, fill="#173f59")
        draw.text((origin_x + 12, origin_y + 33), f'{outer["widthMm"]:.1f} × {outer["heightMm"]:.1f} мм · надсечек {len(pattern["notchPairs"])}', font=small, fill="#555555")
        def place(p):
            return (origin_x + 20 + (p[0] - left) * scale, origin_y + 85 + (top - p[1]) * scale)
        for record, color in [(outer, "#d34827"), (pattern["inner"], "#2573a9")]:
            points = [place(p) for p in sample_segments(record["spline"]["segments"], 48)]
            draw.line(points + points[:1], fill=color, width=2)
            for mark in info["cachedNotches"]:
                if mark["contourRecordOffset"] == record["offset"]:
                    draw.line([place(mark["baseMm"]), place(mark["tipMm"])], fill="#d57c00", width=3)
        for pair in pattern["notchPairs"]:
            p = place(pair["outer"]["baseMm"])
            draw.text((p[0] + 4, p[1] - 18), str(pair["number"]), font=small, fill="#a25a00")
    image.save(path)


def report(info, path):
    lines = ["DSN: результат экспериментального разбора", "", f"Исходник: {info['sourceName']}",
             f"SHA256: {info['sourceSha256']}", "Размеры в заголовке: " + ", ".join(s["name"] for s in info["sizes"]),
             "Масштаб проверен по квадрату 100 × 100 мм.", "", "Детали (внешний контур):"]
    for pattern in info["patterns"]:
        outer = pattern["outer"]
        lines.append(f'{pattern["name"]}: {outer["widthMm"]:.2f} × {outer["heightMm"]:.2f} мм, '
                     f'{pattern["quantity"]} шт., надсечек {len(pattern["notchPairs"])}.')
    lines += ["", f"Извлечено исходных линий надсечек: {len(info['cachedNotches'])}.",
              "Внешние/внутренние метки сопоставлены геометрически; они не считаются разными физическими надсечками.",
              "Сохранены индекс вершины, смещение по контуру, длина и байтовая позиция каждого штриха.",
              "Редактируемая половина переда и полный зеркальный кэш сохранены отдельно, не складываются.",
              "", "Кривые восстановлены натуральными кубическими сплайнами по длинам хорд.",
              "Площади и периметры всех пяти меньших контуров совпадают с заголовком DSN до его округления.",
              "SVG содержит гладкие кубические кривые, а не полилинии или растры. Алгоритм восстановлен по данным, официальная спецификация не известна.",
              "", "Что пока НЕ расшифровано:",
              "- правила градации и переходы на другие размеры; наличие отметки Grade не подтверждает полную размерную сетку;",
              "- связи сшивания между разными деталями и соответствие их надсечек.",
              "", "SVG — экспериментальная векторная выгрузка 1:1. Перед производством сверьте размеры и контуры с исходной САПР."]
    path.write_text("\n".join(lines) + "\n", encoding="utf-8-sig")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    inspect(args.source, args.output)
