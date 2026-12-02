"""Read-only byte-coverage/size audit of the already inspected legacy DSN sample.

This supplements inspect-optitex-dsn.py; it is not a general DSN decoder and
never manufactures sizes. Supply its inspection.json and the original source.
Unknown field semantics remain explicitly unknown even when their byte length
or repeated record structure can be established.
"""
import argparse
import collections
import hashlib
import json
import math
import re
import struct
import sys
from pathlib import Path


def audit(source, inspection, output):
    data = source.read_bytes()
    info = json.loads(inspection.read_text(encoding="utf-8-sig"))
    digest = hashlib.sha256(data).hexdigest()
    if digest != info["sourceSha256"]:
        raise ValueError("Inspection belongs to a different source")
    output.mkdir(parents=True, exist_ok=True)
    key = int(info["coordinateKey"], 16)
    body = info["binaryOffset"]
    spans = []

    def span(start, end, kind, **metadata):
        if not (0 <= start < end <= len(data)):
            raise ValueError((start, end, kind))
        spans.append(dict(start=start, end=end, length=end-start, kind=kind, **metadata))

    def u16(pos):
        return struct.unpack_from("<H", data, pos)[0]

    def u32(pos):
        return struct.unpack_from("<I", data, pos)[0]

    def number(pos):
        value = struct.unpack("<f", struct.pack("<I", u32(pos) ^ key))[0]
        if not math.isfinite(value):
            raise ValueError("Nonfinite keyed float")
        return value

    def xy(pos):
        return [number(pos) * 10, number(pos + 4) * 10]

    def parent_record(pos):
        return next((r for r in info["contourRecords"] if r["offset"] <= pos < r["blockEnd"]), None)

    header_end = data.index(b"@ End") + 5
    preview = data.index(b"BM", header_end)
    preview_end = preview + u32(preview + 2)
    span(0, header_end, "text-header")
    span(preview, preview_end, "embedded-BMP")
    # Padding is byte-verified, not treated as an unexplained compressed payload.
    for start, end in [(header_end, preview), (preview_end, body)]:
        for match in re.finditer(rb"\x00{4,}", data[start:end]):
            span(start + match.start(), start + match.end(), "zero-padding")

    heads = []
    attributes = []
    version_bytes = struct.pack("<I", struct.unpack("<I", struct.pack("<f", 9.0))[0] ^ key)
    for r in info["contourRecords"]:
        # Observed structure: 6f float, 01 partIndex, 08 pointCount,
        # optional object IDs, 03 sizeIndex, optional71, 04 quantity, 02 name.
        start = data.rfind(b"\x6f" + version_bytes + b"\x01", max(body, r["offset"] - 50), r["offset"])
        if start < 0:
            raise ValueError("Unknown contour header")
        pos = start + 5
        if data[pos] != 1 or data[pos + 3] != 8:
            raise ValueError("Unknown part/count fields")
        part_index, declared_points = u16(pos + 1), u16(pos + 4)
        pos += 6
        ids = {}
        for tag in (0x54, 0x37):
            if data[pos] == tag:
                ids["field%02X" % tag] = u32(pos + 1)
                pos += 5
        if data[pos] != 3:
            raise ValueError("No observed size-index field")
        size_index_offset, size_index = pos + 1, u16(pos + 1)
        pos += 3
        flag71 = data[pos] == 0x71
        if flag71:
            pos += 1
        if data[pos] != 4 or pos + 3 != r["offset"]:
            raise ValueError("Unexpected final contour header field")
        heads.append(dict(offset=start, nameOffset=r["offset"], name=r["name"],
                          partIndex=part_index, sizeIndex=size_index, sizeIndexOffset=size_index_offset,
                          declaredPointCount=declared_points, decodedPointCount=len(r["points"]),
                          quantity=u16(pos + 1), optional71=flag71, objectIds=ids,
                          field6F=number(start + 1), field6FSemantics="unknown; repeated 9.0"))
        span(start, r["nameEnd"], "contour-record-header-and-name", name=r["name"])
        span(r["contourOffset"], r["contourEnd"], "decoded-contour-vertices", name=r["name"])
        pos = r["nameEnd"]
        attr = dict(contourRecordOffset=r["offset"], name=r["name"], fields={},
                    semantics="Observed scalar framing; attribute meanings remain unconfirmed")
        for tag in (0x19, 0x1A):
            if data[pos] == tag:
                stop = data.index(0, pos + 1, r["contourOffset"])
                attr["fields"]["field%02X" % tag] = data[pos+1:stop].decode("cp1251")
                pos = stop + 1
        if data[pos] != 0x41:
            raise ValueError("Unknown piece scalar prefix")
        attr["fields"]["field41"] = number(pos + 1)
        attr["fields"]["implicitXYMm"] = xy(pos + 5)
        attr["fields"]["implicitAngle"] = number(pos + 13)
        pos += 17
        for tag, kind in [(5, "u16"), (0x3E, "u16"), (0x1E, "u16"), (0x31, "u16"),
                          (0x0F, "float"), (0x51, "u16"), (0x21, "u16")]:
            if data[pos] == tag:
                attr["fields"]["field%02X" % tag] = number(pos+1) if kind == "float" else u16(pos+1)
                pos += 5 if kind == "float" else 3
        if pos < r["contourOffset"] and data[pos] == 0x62:
            attr["fields"]["flag62"] = True
            pos += 1
            for tag, kind in [(0x5E, "u16"), (0x5F, "i16"), (0x5D, "i16"), (0x5C, "float")]:
                if data[pos] == tag:
                    attr["fields"]["field%02X" % tag] = (number(pos+1) if kind == "float" else
                        struct.unpack_from("<h" if kind == "i16" else "<H", data, pos+1)[0])
                    pos += 5 if kind == "float" else 3
            if data[pos] != 0x14:
                raise ValueError("Unknown baseline prefix")
            attr["fields"]["field14BaselineMm"] = [xy(pos+1), xy(pos+9)]
            pos += 17
        if pos != r["contourOffset"]:
            raise ValueError("Unparsed piece prefix bytes")
        attributes.append(attr)
        span(r["nameEnd"], pos, "observed-piece-attribute-scalars", semantics="unconfirmed")

    # The only tagged size-name in the style header; the tag is observed, not
    # a blanket parser for arbitrary occurrences of byte03 in binary payloads.
    style_header_end = heads[0]["offset"]
    size_names = [dict(offset=body+m.start(), value=m[1].decode("ascii"))
                  for m in re.finditer(rb"\x03([A-Z0-9._-]{1,15})\x00", data[body:style_header_end])]
    for s in size_names:
        span(s["offset"], s["offset"] + len(s["value"]) + 2, "tagged-size-name")

    notches, baselines, parse_errors = [], [], []
    for match in re.finditer(rb"\x0d\x01([\x06\x0a])\x00", data[body:]):
        start = body + match.start()
        r = parent_record(start)
        if r is None or start < r["contourEnd"]:
            continue
        pos = start + 4
        kind = data[start + 2]
        row = dict(offset=start, contourRecordOffset=r["offset"], name=r["name"],
                   editable=any(p["pointId"] is not None for p in r["points"]))
        try:
            if kind == 10:
                if data[pos] == 0x38:
                    row["objectId"] = u32(pos + 1)
                    pos += 5
                    if data[pos] != 0x37:
                        raise ValueError("No notch field37")
                    row["field37"] = u16(pos + 1)
                    pos += 3
                if data[pos] != 10 or data[pos + 5] != 11:
                    raise ValueError("No notch length/index")
                row.update(declaredLengthMm=number(pos + 1) * 10, vertexIndex=u16(pos + 6))
                pos += 8
                if data[pos:pos + 6] == bytes.fromhex("0c0000050100"):
                    row["fields0C05"] = [0, 1]
                    pos += 6
                if data[pos] != 0x26:
                    raise ValueError("No field26")
                row["field26"] = u32(pos + 1)
                pos += 5
                if data[pos] == 0x10:
                    row["field10"] = number(pos + 1)
                    pos += 5
                if data[pos] != 7 or data[pos + 5] != 9 or data[pos + 10] != 2 or data[pos + 19] != 3 or data[pos + 28] != 0:
                    raise ValueError("Unknown notch coordinate structure")
                row.update(field07=number(pos + 1), field09=number(pos + 6),
                           baseMm=xy(pos + 11), tipMm=xy(pos + 20))
                row["measuredLengthMm"] = math.dist(row["baseMm"], row["tipMm"])
                if abs(row["measuredLengthMm"] - row["declaredLengthMm"]) > .02:
                    raise ValueError("Notch length disagrees with coordinates")
                pos += 29
                notches.append(row)
                span(start, pos, "decoded-notch-record", name=r["name"], editable=row["editable"])
            else:
                for tag, name in [(0x20, "startId"), (0x18, "endId")]:
                    if data[pos] == tag:
                        row[name] = u32(pos + 1)
                        pos += 5
                    coordinate_tag = 2 if tag == 0x20 else 3
                    if data[pos] != coordinate_tag:
                        raise ValueError("Unknown baseline coordinate structure")
                    row["startMm" if coordinate_tag == 2 else "endMm"] = xy(pos + 1)
                    pos += 9
                if data[pos] != 0x26:
                    raise ValueError("No baseline field26")
                row["field26"] = u32(pos + 1)
                pos += 5
                if data[pos] == 0x54:
                    row["field54"] = u32(pos + 1)
                    pos += 5
                if data[pos] != 0:
                    raise ValueError("No baseline terminator")
                pos += 1
                baselines.append(row)
                span(start, pos, "decoded-baseline-record", name=r["name"], editable=row["editable"])
            row["end"] = pos
        except ValueError as ex:
            parse_errors.append(dict(offset=start, error=str(ex)))

    # Unknown semantics of first zero pair are retained. The ID and four
    # coordinates empirically identify these records as notch-linked data.
    pattern = (rb"\x38(.{4})\x3f\x12(.{8})\x00\x00\x09(.{4})\x08\x0a\x01\x00"
               rb"\x10(.{4})\x0b(.{4})\x0c(.{4})\x0d(.{4})\x0e(.{4})\x0f(.{4})\x00\x00\x00")
    links = []
    for m in re.finditer(pattern, data[body:], re.S):
        start = body + m.start()
        notch_id = struct.unpack("<I", m[3])[0]
        notch = next((n for n in notches if n.get("objectId") == notch_id), None)
        if notch is None:
            raise ValueError("Notch link has no source notch")
        values = {"field%02X" % tag: number(start + offset)
                  for tag, offset in [(0x10, 27), (0x0B, 32), (0x0C, 37), (0x0D, 42), (0x0E, 47), (0x0F, 52)]}
        link_base = [values["field0C"] * 10, values["field0E"] * 10]
        link_tip = [values["field0D"] * 10, values["field0F"] * 10]
        residual = max(math.dist(link_base, notch["baseMm"]), math.dist(link_tip, notch["tipMm"]))
        if residual > .00001:
            raise ValueError("Linked coordinates do not reproduce the source notch")
        parent = next(r for r in info["contourRecords"] if r["offset"] == notch["contourRecordOffset"])
        source_id = u32(start + 1)
        links.append(dict(offset=start, end=body+m.end(), sourceVertexId=source_id, notchId=notch_id,
                          notchOffset=notch["offset"], contourRecordOffset=notch["contourRecordOffset"],
                          sourceVertexPresentInContour=any(p["pointId"] == source_id for p in parent["points"]),
                          linkScope="within one contour record / one garment piece; not a cross-piece sewing link",
                          field3F12=[number(start + 7), number(start + 11)],
                          unknownField3F12Semantics=True, coordinateResidualMm=residual, fields=values))
        span(start, body + m.end(), "decoded-notch-linked-record", notchId=notch_id)

    # Cover simple constant tags adjoining decoded structures without assigning
    # vendor meaning. All other bytes are emitted as unknown exact ranges.
    for r in info["contourRecords"]:
        pos = r["contourEnd"]
        if data[pos:pos+8] == b"\x57" + struct.pack("<I", key) + b"\x58\x65\x00":
            span(pos, pos + 9, "observed-default-fields57-58-zero-101")
            pos += 9
        if data[pos] == 0x0C:
            span(pos, pos + 3, "declared-child-count", value=u16(pos+1))

    covered = bytearray(len(data))
    for s in spans:
        covered[s["start"]:s["end"]] = b"\x01" * s["length"]
    unknown = []
    pos = 0
    while pos < len(data):
        if covered[pos]:
            pos += 1
            continue
        start = pos
        while pos < len(data) and not covered[pos]:
            pos += 1
        raw = data[start:pos]
        unknown.append(dict(start=start, end=pos, length=pos-start, hex=raw.hex(" "),
                            allZero=not any(raw), region="style-header" if body <= start < heads[0]["offset"] else
                            "record-prefix-or-trailer" if start >= heads[0]["offset"] else "asset-framing"))

    strings = []
    # Exhaustive byte runs by these stated filters, including false positives.
    for encoding, pattern in [("ascii", rb"[\x20-\x7e]{3,}"), ("cp1251", rb"[\x20-\x7e\xc0-\xff]{4,}")]:
        for start, end in [(0, preview), (preview_end, len(data))]:
            for m in re.finditer(pattern, data[start:end]):
                strings.append(dict(offset=start+m.start(), end=start+m.end(), encoding=encoding,
                                    value=m.group().decode(encoding), classification="raw-candidate; not necessarily text"))
    for parity in (0, 1):
        start = body + parity
        units = [u16(p) for p in range(start, len(data)-1, 2)]
        run = []
        for index, value in enumerate(units + [0]):
            if 32 <= value <= 126 or 0x400 <= value <= 0x4FF:
                run.append(chr(value))
            else:
                if len(run) >= 3:
                    strings.append(dict(offset=start+2*(index-len(run)), end=start+2*index, encoding="utf-16le",
                                        value="".join(run), classification="raw-candidate; may be numeric bytes"))
                run = []
    strings.sort(key=lambda s: (s["offset"], s["encoding"]))
    text_paths = [s for s in strings if s["encoding"] in ("ascii", "cp1251") and
                  re.search(r"(?i)\.(?:dsn|pds|pdml|grd|rul|des|txt)|[a-z]:\\", s["value"])]
    vertex_offsets = {p["offset"] for r in info["contourRecords"] for p in r["points"]}
    unexplained_markers = [body+m.start() for m in re.finditer(rb"\x0a\x01", data[body:])
                          if body+m.start() not in vertex_offsets and
                          not any(n["offset"] <= body+m.start() < n["end"] for n in links)]
    angle_values = collections.Counter(round(p["attributes"]["field11"], 9)
                   for r in info["contourRecords"] for p in r["points"] if "field11" in p["attributes"])
    report = dict(sourceName=source.name, sourceSha256=digest, sourceSize=len(data),
                  binaryOffset=body, binaryLength=len(data)-body, coordinateKey=info["coordinateKey"],
                  taggedSizeNames=size_names, textHeaderSizes=info["sizes"],
                  observedContourSizeIndices=sorted({h["sizeIndex"] for h in heads}), contourHeaders=heads,
                  observedPieceAttributeScalars=attributes,
                  contourCount=len(heads), decodedVertexCount=sum(len(r["points"]) for r in info["contourRecords"]),
                  pointIdRange=[min(p["pointId"] for r in info["contourRecords"] for p in r["points"] if p["pointId"] is not None),
                                max(p["pointId"] for r in info["contourRecords"] for p in r["points"] if p["pointId"] is not None)],
                  decodedNotches=notches, decodedBaselines=baselines, decodedNotchLinks=links,
                  optionalVertexField11Values=[dict(value=value, count=count) for value,count in angle_values.items()],
                  unknownSemantics=["style header fields including repeated 666", "piece-prefix attributes",
                                    "field6F (constant 9.0)", "field3F12 zero pairs in notch-linked records",
                                    "vertex field11 (angle-like per-piece values, no identified size axis)"],
                  parseErrors=parse_errors, byteSpans=sorted(spans, key=lambda s:s["start"]),
                  unexplainedContourStartMarkers=unexplained_markers,
                  knownByteCount=sum(covered), unknownByteCount=len(data)-sum(covered),
                  unknownBinaryByteCount=sum(s["length"] for s in unknown if s["start"] >= body),
                  unknownRanges=unknown, stringCandidateCount=len(strings), externalReferenceCandidates=text_paths,
                  conclusion="Established named sizes: " + ", ".join(s["value"] for s in size_names) +
                    "; observed contour size indices: " + str(sorted({h["sizeIndex"] for h in heads})) +
                    ". No further size contours or usable grade-rule table identified. Unknown fields prevent a universal absence claim; no scaling or invented sizes performed.")
    (output / "grading-audit.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    (output / "all-string-candidates.json").write_text(json.dumps(strings, ensure_ascii=False, indent=2), encoding="utf-8")
    (output / "unknown-ranges.txt").write_text("\n\n".join(
        f"{r['start']}..{r['end']} ({r['length']} bytes; {r['region']})\n{r['hex']}" for r in unknown), encoding="utf-8")
    lines = ["Legacy DSN: size/gradation byte audit", f"SHA256: {digest}",
             f"Binary body: {body}..{len(data)} ({len(data)-body} bytes)",
             f"Contour headers decoded: {len(heads)}; vertices: {report['decodedVertexCount']}",
             "Tagged size names: " + ", ".join(s["value"] + " @" + str(s["offset"]) for s in size_names),
             "Contour size-index values: " + str(report["observedContourSizeIndices"]),
             f"Notches decoded: {len(notches)} (cached {sum(not n['editable'] for n in notches)}, editable {sum(n['editable'] for n in notches)})",
             f"Baselines decoded: {len(baselines)}; notch-linked metadata records: {len(links)}",
             f"All {len(links)} linked records match an existing notch ID and its exact base/tip coordinates; no size identity was found in them.",
             "Linked records stay inside one contour/piece and do not identify a sewing partner on another piece.",
             f"Unexplained contour-start byte markers: {len(unexplained_markers)} (raw pattern scan, not proof of extra geometry).",
             f"Unclassified bytes: {report['unknownByteCount']} total / {report['unknownBinaryByteCount']} in binary body.",
             "All unknown byte ranges and raw string candidates are retained separately.", report["conclusion"]]
    (output / "grading-audit.txt").write_text("\n".join(lines) + "\n", encoding="utf-8-sig")
    print("\n".join(lines))
    if parse_errors:
        raise ValueError("Some detected child records remain unparsed; inspect parseErrors")
    return report


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("inspection", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    audit(args.source, args.inspection, args.output)
