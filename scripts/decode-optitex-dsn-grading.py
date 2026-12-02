"""Read-only per-point grading-array audit, preserving exact source offsets."""
import argparse
import collections
import hashlib
import json
import math
import re
import struct
import sys
import importlib.util
from pathlib import Path


def cumulative_increments(pairs, base_index):
    """Convert observed outward-from-base adjacent steps to base offsets."""
    if not pairs or not isinstance(base_index,int) or not 0 <= base_index < len(pairs) or any(
            len(pair)!=2 or not all(math.isfinite(value) for value in pair) for pair in pairs):
        raise ValueError("Invalid grading steps or base index")
    if math.dist(pairs[base_index],[0,0]) > 1e-8:
        raise ValueError("Named base vector is not zero")
    result=[]
    for size_index in range(len(pairs)):
        indices=range(size_index,base_index) if size_index<base_index else range(base_index+1,size_index+1)
        result.append([sum(pairs[index][axis] for index in indices) for axis in (0,1)])
    return result


def decode(source, inventory, output):
    raw = source.read_bytes()
    initial = json.loads(inventory.read_text(encoding="utf-8-sig"))
    if "contourRecords" in initial:
        records,body,key=initial["contourRecords"],initial["binaryOffset"],int(initial["coordinateKey"],16)
        sizes=[s["name"] for s in initial["sizes"]]
        base_index=initial["baseSizeIndex"]
        if hashlib.sha256(raw).hexdigest()!=initial["sourceSha256"]:
            raise ValueError("Inspection does not belong to this source")
    else:
        records,body,key=initial["records"],initial["body"],initial["key"]
        sizes=[s["name"] for s in initial["header"]["sizes"]]
        # Older private inventory has no base field; infer a uniquely shared
        # zero slot from all observed arrays instead of assuming a size name.
        zero_candidates=set(range(len(sizes)))
        for match in re.finditer(rb"\x38(.{4})\x3f([\x11\x12])",raw[body:],re.S):
            pos=body+match.start()+7+(5 if match[2]==b"\x11" else 0)
            zero_candidates&={index for index in range(len(sizes)) if all(
                struct.unpack_from("<I",raw,pos+8*index+4*axis)[0]==key for axis in (0,1))}
        if len(zero_candidates)!=1:
            raise ValueError("Base-size zero slot is not uniquely established")
        base_index=next(iter(zero_candidates))
    count = len(sizes)

    def number(pos):
        value = struct.unpack_from("<I", raw, pos)[0] ^ key
        decoded=struct.unpack("<f", struct.pack("<I", value))[0]
        if not math.isfinite(decoded):
            raise ValueError("Nonfinite keyed-float grading value")
        return decoded

    rows = []
    for match in re.finditer(rb"\x38(.{4})\x3f([\x11\x12])", raw[body:], re.S):
        start = body + match.start()
        pos = start + 6
        angle = None
        if raw[pos] == 0x11:
            angle = number(pos+1)
            pos += 5
        if raw[pos] != 0x12:
            raise ValueError("No observed vector-array marker")
        pos += 1
        array_end = pos + count*8
        if raw[array_end:array_end+2] != b"\x00\x00":
            raise ValueError("Unknown grading-array terminator")
        parent = next(r for r in records if r["offset"] <= start < r["blockEnd"])
        point_id = struct.unpack("<I", match[1])[0]
        vertex = next(p for p in parent["points"] if p["pointId"] == point_id)
        pairs = [[number(pos+i*8)*10, number(pos+i*8+4)*10] for i in range(count)]
        cumulative=cumulative_increments(pairs,base_index)
        row = dict(offset=start, arrayOffset=pos, arrayEnd=array_end, sourcePointId=point_id,
                   parentOffset=parent["offset"], parentName=parent["name"],
                   sourceVertexIndex=parent["points"].index(vertex), sourceXYMm=vertex["xyMm"],
                   subtype=raw[start+6], angleRadians=angle, stepIncrementsMm=pairs,
                   hypothesizedCumulativeMm=cumulative, suffixTag=raw[array_end+2], suffixOffset=array_end+2)
        comparisons = []
        for size_index, size in enumerate(sizes):
            cached = [r for r in records if r["name"] == parent["name"] and
                      all(p["pointId"] is None for p in r["points"]) and
                      struct.unpack_from("<H",raw,r["offset"]-5)[0] == size_index]
            cached.sort(key=lambda r:r["polylineAreaM2"])
            if len(cached) != 2:
                raise ValueError("Cached inner/outer pair is ambiguous")
            target = cached[0 if row["subtype"] == 17 else -1]
            predicted = [vertex["xyMm"][axis]+cumulative[size_index][axis] for axis in (0,1)]
            distance, target_index = min((math.dist(predicted,p["xyMm"]),index) for index,p in enumerate(target["points"]))
            comparisons.append(dict(size=size,errorMm=distance,targetIndex=target_index,targetRecordOffset=target["offset"]))
        row["worldStepComparison"] = comparisons
        if row["suffixTag"] == 9:
            pos = row["suffixOffset"]
            notch_id = struct.unpack_from("<I",raw,pos+1)[0]
            if raw[pos+5] != 8:
                raise ValueError("Unknown notch-link marker")
            pos += 6
            states = []
            for size_index,size in enumerate(sizes):
                if raw[pos:pos+3] != b"\x0a\x01\x00":
                    raise ValueError("Unknown notch-state framing")
                state = dict(size=size,sizeIndex=size_index,offset=pos)
                pos += 3
                for tag in (0x10,0x0B,0x0C,0x0D,0x0E,0x0F):
                    if raw[pos] == tag:
                        state["field%02X" % tag] = number(pos+1)
                        pos += 5
                if not all("field%02X" % tag in state for tag in (0x0B,0x0C,0x0D,0x0E,0x0F)):
                    raise ValueError("Incomplete notch-state coordinates")
                state["baseMm"] = [state["field0C"]*10,state["field0E"]*10]
                state["tipMm"] = [state["field0D"]*10,state["field0F"]*10]
                state["end"] = pos
                states.append(state)
            if raw[pos:pos+3] != b"\x00\x00\x00":
                raise ValueError("Unknown end of notch states")
            row["notchLink"] = dict(offset=row["suffixOffset"],end=pos+3,notchId=notch_id,states=states,
                                    scope="same source contour, graded notch data; no cross-piece sewing relationship")
            row["end"] = pos+3
        elif row["suffixTag"] == 0:
            row["end"] = row["suffixOffset"]+1
        else:
            raise ValueError("Unknown grade-rule suffix")
        rows.append(row)
    summary = []
    for parent in records:
        if not any(p["pointId"] is not None for p in parent["points"]):
            continue
        rules = [r for r in rows if r["parentOffset"] == parent["offset"]]
        grade_points = [p for p in parent["points"] if 5 in p["flags"]]
        missing = {p["pointId"] for p in grade_points} - {r["sourcePointId"] for r in rules}
        extra = {r["sourcePointId"] for r in rules} - {p["pointId"] for p in grade_points}
        if extra:
            raise ValueError("A rule addresses a non-grade05 point")
        fixed_points = []
        for missing_id in missing:
            vertex = next(p for p in grade_points if p["pointId"] == missing_id)
            errors = []
            for size_index,size in enumerate(sizes):
                cached = [r for r in records if r["name"] == parent["name"] and
                          all(p["pointId"] is None for p in r["points"]) and
                          struct.unpack_from("<H",raw,r["offset"]-5)[0] == size_index]
                target = max(cached,key=lambda r:r["polylineAreaM2"])
                distance,index = min((math.dist(vertex["xyMm"],p["xyMm"]),index) for index,p in enumerate(target["points"]))
                errors.append(dict(size=size,errorMm=distance,targetIndex=index))
            fixed_points.append(dict(pointId=missing_id,sourceOffset=vertex["offset"],sourceXYMm=vertex["xyMm"],
                                      serializedRulePresent=False,constantPositionVerifiedInAllCachedSizes=all(e["errorMm"]<1e-8 for e in errors),comparison=errors))
        summary.append(dict(name=parent["name"],sourceRecordOffset=parent["offset"],
                            vertexCount=len(parent["points"]),gradePointCount=len(grade_points),ruleCount=len(rules),
                            missingRulePointIds=sorted(missing),pointsWithoutSerializedRules=fixed_points))
    # Independently connect the explicit per-size notch states to cached marks.
    script = Path(__file__).with_name("inspect-optitex-dsn.py")
    if not script.exists():
        script=Path.cwd()/"scripts"/"inspect-optitex-dsn.py"
    sys.path.insert(0,str(script.parent))
    spec=importlib.util.spec_from_file_location("legacy_inspector",script)
    inspector=importlib.util.module_from_spec(spec);spec.loader.exec_module(inspector)
    cached_notches=inspector.cached_notches(raw,records,key)
    for row in rows:
        if "notchLink" not in row:
            continue
        for state,comparison in zip(row["notchLink"]["states"],row["worldStepComparison"]):
            candidates=[n for n in cached_notches if n["contourRecordOffset"]==comparison["targetRecordOffset"]]
            notch=min(candidates,key=lambda n:max(math.dist(n["baseMm"],state["baseMm"]),math.dist(n["tipMm"],state["tipMm"])))
            residual=max(math.dist(notch["baseMm"],state["baseMm"]),math.dist(notch["tipMm"],state["tipMm"]))
            if residual>0.001:
                raise ValueError("Explicit notch state disagrees with cached source notch")
            state["cachedNotchOffset"]=notch["offset"]
            state["cachedBaseTipMaximumResidualMm"]=residual
    if not rows:
        raise ValueError("No supported grading arrays were found")
    if max(e["errorMm"] for r in rows for e in r["worldStepComparison"]) > .001:
        raise ValueError("Grading arithmetic does not reproduce cached size vertices within0.001mm")
    result = dict(sourceName=source.name,sourceSha256=hashlib.sha256(raw).hexdigest(),sourceBytes=len(raw),
                  key=hex(key),sizeOrder=sizes,baseSizeIndex=base_index,baseSizeName=sizes[base_index],
                  rules=rows,sourceContours=summary,
                  maximumWorldStepComparisonErrorMm=max(e["errorMm"] for r in rows for e in r["worldStepComparison"]),
                  rawSchema="38 uint32-point-id 3f [11 keyed-f32-angle] 12 N*(keyed-f32-x,keyed-f32-y) 0000 (00 | 09 uint32-notch-id 08 N*(0a0100 [10 keyedfloat] 0b keyedfloat 0c keyedfloat 0d keyedfloat 0e keyedfloat 0f keyedfloat) 000000)",
                  gradeIncrementUnits="mm after keyedf32 decode *10; source table stored cm",
                  formulaVerified="Add cumulative WORLD XY step increments to source base-size vertex; do not rotate by optional11 angle",
                  cumulativeFormulaBySize={sizes[i]:list(range(i,base_index) if i<base_index else range(base_index+1,i+1)) for i in range(count)},
                  serializedRuleCount=len(rows),gradePointCount=sum(s["gradePointCount"] for s in summary),
                  gradedNotchLinkCount=sum("notchLink" in r for r in rows),
                  gradedNotchStateCount=sum(len(r.get("notchLink",{}).get("states",[])) for r in rows),
                  cachedNotchCount=len(cached_notches),
                  maximumNotchStateToCachedResidualMm=max((s["cachedBaseTipMaximumResidualMm"] for r in rows if "notchLink" in r for s in r["notchLink"]["states"]),default=0),
                  sourceModified=False)
    output.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf-8")
    print("Total rules:",len(rows),"types:",collections.Counter(r["subtype"] for r in rows))
    print("Angles:",collections.Counter(round(r["angleRadians"],8) if r["angleRadians"] is not None else None for r in rows))
    print("Per source:",summary)
    print("World-step maximum:",result["maximumWorldStepComparisonErrorMm"])
    print("Worst:",sorted([(e["errorMm"],r["sourcePointId"],r["parentName"],e["size"],r["angleRadians"])
                           for r in rows for e in r["worldStepComparison"]],reverse=True)[:10])
    if source.read_bytes() != raw:
        raise ValueError("Source changed")
    return result


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source",type=Path);parser.add_argument("inventory",type=Path);parser.add_argument("output",type=Path)
    args=parser.parse_args();decode(args.source,args.inventory,args.output)
