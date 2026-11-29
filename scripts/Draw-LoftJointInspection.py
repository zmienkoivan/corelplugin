"""Dimensioned inspection drawings from the generator's exact clipped contours."""
import argparse
import html
import json
from pathlib import Path


def n(value):
    return f"{value:.3f}".rstrip("0").rstrip(".")


def mm(value):
    return n(value).replace(".", ",")


class Drawing:
    def __init__(self, width, height):
        self.width, self.height = width, height
        self.items = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}mm" height="{height}mm" viewBox="0 0 {width} {height}">',
                      f'<rect x="0" y="0" width="{width}" height="{height}" fill="white"/>']

    def text(self, x, y, text, size=3.8, color="#263645", anchor="start"):
        self.items.append(f'<text x="{n(x)}" y="{n(y)}" font-family="Arial" font-size="{size}" fill="{color}" text-anchor="{anchor}">{html.escape(str(text))}</text>')

    def line(self, points, color="#617183", width=.22, dash=None):
        path = "M " + " L ".join(f"{n(x)} {n(y)}" for x, y in points)
        extra = f' stroke-dasharray="{dash}"' if dash else ""
        self.items.append(f'<path d="{path}" fill="none" stroke="{color}" stroke-width="{width}"{extra}/>')

    def shape(self, shape, matrix, fill="#e8edf0", stroke="#384b5c", width=.25):
        transform = " ".join(n(v) for v in matrix)
        self.items.append(f'<g transform="matrix({transform})"><path d="{shape["path"]}" fill="{fill}" fill-rule="evenodd" stroke="{stroke}" stroke-width="{n(width / abs(matrix[1] or matrix[0]))}"/></g>')

    def arrow(self, x, y, direction):
        dx, dy = direction
        self.line([(x + dx * 1.8 - dy * .7, y + dy * 1.8 + dx * .7), (x, y),
                   (x + dx * 1.8 + dy * .7, y + dy * 1.8 - dx * .7)], width=.28)

    def dh(self, x1, x2, at, source_y, label):
        for x in [x1, x2]:
            self.line([(x, source_y), (x, at + (1 if at > source_y else -1))], width=.15)
        self.line([(x1, at), (x2, at)])
        self.arrow(x1, at, (1, 0)); self.arrow(x2, at, (-1, 0))
        self.text((x1 + x2) / 2, at - 1.8, label, 3.3, anchor="middle")

    def dv(self, y1, y2, at, source_x, label):
        for y in [y1, y2]:
            self.line([(source_x, y), (at + (1 if at > source_x else -1), y)], width=.15)
        self.line([(at, y1), (at, y2)])
        self.arrow(at, y1, (0, 1)); self.arrow(at, y2, (0, -1))
        self.text(at + 2.2, (y1 + y2) / 2 + 1, label, 3.3)

    def save(self, file):
        self.items.append("</svg>")
        file.write_text("\n".join(self.items), encoding="utf-8")


def frame_drawing(data, folder):
    f, o = data["frame"], data["options"]
    d = Drawing(360, 342)
    d.text(12, 14, "СОЕДИНЕНИЕ СТОЙКИ И ГОРИЗОНТАЛИ", 6)
    d.text(12, 22, f'Стойка {f["postId"]}: 40 × 40 · горизонталь {f["railId"]}: 30 × 30 · лист {mm(o["SheetThickness"])} мм', 4)
    d.text(12, 29, "Фактические контуры модели. Размеры в мм. Фрагменты обрезаны по длине; это контрольный чертёж.", 3.5)
    d.text(18, 45, "Развёртка стойки — выбран узел правой полки", 4)
    d.text(214, 45, "Развёртка горизонтали — левый торец", 4)
    origin, s, x, y = f["origin"], 1.28, 18, 154
    post_matrix = (0, -s, s, 0, x, y + origin * s)
    pp = lambda u, v: (x + s * v, y - s * (u - origin))
    d.shape(f["post"], post_matrix)
    top, bottom = pp(f["postHigh"], 0)[1], pp(f["postLow"], 0)[1]
    ps = f["postSection"]
    for b in [ps["bend1"], ps["bend2"]]:
        d.line([pp(f["postLow"], b), pp(f["postHigh"], b)], "#d47e25", .25, "2 1")
    d.dh(x, x + ps["width"] * s, 65, top, mm(ps["width"]))
    edges = [0, ps["bend1"], ps["bend2"], ps["width"]]
    for a, b in zip(edges, edges[1:]):
        d.dh(x + a * s, x + b * s, 78, top, mm(b - a))
    d.line([pp(origin, 0), pp(origin, ps["width"])], "#91a1b0", .17, "2 1")
    d.text(18, 188, "Штриховая горизонталь: Y = 0 — низ горизонтали после сдвига", 3.4)
    rs, t, rx, ry = f["railSection"], 1.2, 244, 190
    rail_matrix = (t, 0, 0, -t, rx, ry)
    rp = lambda u, v: (rx + t * u, ry - t * v)
    d.shape(f["rail"], rail_matrix)
    for b in [rs["bend1"], rs["bend2"]]:
        d.line([rp(-8, b), rp(34, b)], "#d47e25", .25, "2 1")
    d.dv(ry - rs["width"] * t, ry, 302, rx + 34 * t, mm(rs["width"]))
    d.text(214, 57, f'Оси гибов: {mm(rs["bend1"])} и {mm(rs["bend2"])}', 3.5)
    for j in sorted(f["joints"], key=lambda j: j["letter"]):
        d.shape(j["slot"], post_matrix, "#d4eaff", "#1671b7", .38)
        b = j["slot"]["bounds"]
        center = pp(b["x"] + b["width"] / 2, b["y"] + b["height"] / 2)
        label_y = center[1] + 1
        d.line([center, (168, label_y - 1)], "#1671b7", .25)
        d.text(170, label_y, j["letter"], 4.7, "#1671b7")
        d.shape(j["tab"], rail_matrix, "#c8e6dc", "#1a745a", .32)
        d.shape(j["window"], rail_matrix, "white", "#1671b7", .3)
        b = j["tab"]["bounds"]
        tx, ty = rp(-8, b["y"] + b["height"] / 2)
        d.text(tx - 5, ty + 1.5, j["letter"], 4.7, "#1a745a", "end")
    d.line([(176, 127), (176, 143)], "#1671b7", .4)
    d.arrow(176, 143, (0, -1))
    d.text(181, 131, "Вставить", 3.5)
    d.text(181, 138, f'↓ {mm(o["JointTravel"])} мм', 3.5)
    d.text(181, 145, "до зацепа", 3.5)
    d.text(18, 204, "Парные элементы: буквы на обоих фрагментах обозначают один зацеп", 4.3)
    for x1, text in [(18, "Узел"), (38, "Шип горизонтали"), (153, "Ответный паз стойки"), (290, "Полный зазор")]:
        d.text(x1, 215, text, 3.8)
    d.line([(18, 219), (342, 219)])
    rows = [
        ("A / C", "18 × 8; окно 8,2 × 2,2", "Фигурное 18,2 × 5,7; язычок 8", "+0,2 мм"),
        ("B", "18 × 8; вырез 2,2 × 3,5", "Прямой 2,2 × 18,2", "+0,2 мм"),
    ]
    for yy, row in zip([229, 240], rows):
        for xx, value in zip([18, 38, 153, 290], row):
            d.text(xx, yy, value, 3.7)
    d.text(18, 252, "Зазор 0,2 мм полный: по 0,1 мм с каждой стороны. Ход 3,5 мм уже включён в фигурные окна.", 3.6)
    d.text(18, 259, "Рама фиксируется сдвигом вниз. Эти шипы не загибать. Оранжевый пунктир — оси гибов.", 3.6)
    coordinates = ";  ".join(f'{j["letter"]}: {mm(j["lowY"])} … {mm(j["highY"])}' for j in sorted(f["joints"], key=lambda j: j["letter"]))
    d.text(18, 266, "Края ответных окон по Y от низа горизонтали: " + coordinates + " мм", 3.4)
    for letter, xx in [("A", 30), ("B", 190)]:
        j = next(j for j in f["joints"] if j["letter"] == letter)
        b = j["tab"]["bounds"]; scale = 2.3
        transform = (0, -scale, scale, 0, xx - b["y"] * scale, 287)
        d.text(xx, 274, f'Шип {letter} крупно', 4)
        d.shape(j["detail"], transform)
        d.shape(j["window"], transform, "white", "#1671b7", .3)
        d.dh(xx, xx + b["height"] * scale, 317, 305.4, "18")
        d.dv(287, 305.4, xx + 51, xx + 18 * scale, "8")
        d.text(xx + 65, 291, "Окно 8,2 × 2,2" if letter == "A" else "Вырез 2,2 × 3,5", 3.6)
        d.text(xx + 65, 298, "Принимает язычок" if letter == "A" else "Цепляется за стенку", 3.4)
    d.text(12, 334, "Геометрия и ход проверены расчётом. Посадку после лазера и гибки проверить на пробных фрагментах 12/13.", 3.4)
    d.save(folder / "01-frame-joint-dimensions.svg")


def bead_drawing(data, folder):
    b, o = data["bead"], data["options"]
    d = Drawing(360, 380)
    d.text(12, 14, "ЛИЦЕВОЙ И ОБРАТНЫЙ ШТАПИК — 5 ММ", 6)
    d.text(12, 22, f'Одинаковая развёртка · длина примера {mm(b["length"])} мм · лист {mm(o["SheetThickness"])} мм · размеры в мм', 4)
    d.text(12, 30, "Полоса и ответная полка показаны с разрывами длины. Синие линии — оси совпадающих шипов и пазов.", 3.5)
    s, y, row_y = 1.65, 61, 105
    source_positions = []
    for segment, xx in zip(b["segments"], [14, 142, 226]):
        start = segment["start"]
        source_matrix = (s, 0, 0, -s, xx - start * s, y)
        recv_matrix = (s, 0, 0, -s, xx - (start + b["shift"]) * s, row_y + b["slotV"] * s)
        d.shape(segment["bead"], source_matrix)
        d.shape(segment["receiver"], recv_matrix)
        for axis in b["axes"]:
            if start <= axis["source"] <= segment["finish"]:
                ax = xx + (axis["source"] - start) * s
                source_positions.append(ax)
                d.line([(ax, 45), (ax, 115)], "#1671b7", .17, "2 1")
                d.shape(axis["slot"], recv_matrix, "#d4eaff", "#1671b7", .3)
                d.text(ax, 42, mm(axis["source"]), 3.5, anchor="middle")
                d.text(ax, 121, mm(axis["receiver"]), 3.5, anchor="middle")
        for bend in b["bends"]:
            if start <= bend["x1"] <= segment["finish"]:
                d.line([(xx + (bend["x1"] - start) * s, y - bend["y1"] * s), (xx + (bend["x2"] - start) * s, y - bend["y2"] * s)], "#c94435", .3, "1 0.7")
    for xx in [102, 207]:
        for yy in [57, 105]:
            d.line([(xx, yy - 5), (xx - 2, yy + 5)], width=.4)
            d.line([(xx + 3, yy - 5), (xx + 1, yy + 5)], width=.4)
    d.dv(y - 5 * s, y, 311, 299, "5")
    d.dv(y, y + 8 * s, 311, 299, "8")
    d.text(14, 86, "Ответная полка горизонтали — та же система координат вдоль детали", 3.8)
    d.text(14, 133, f'Начало штапика смещено на {mm(b["shift"])} мм от начала горизонтали: угловой зазор.', 3.8)
    for yy, label, values in [
        (145, "Оси на штапике:", [a["source"] for a in b["axes"]]),
        (154, "Оси пазов на раме:", [a["receiver"] for a in b["axes"]]),
    ]:
        d.text(14, yy, label, 3.7)
        for xx, value in zip([125, 195, 265], values):
            d.text(xx, yy, mm(value), 3.7, anchor="middle")
    pitch = b["axes"][1]["source"] - b["axes"][0]["source"]
    d.text(14, 165, f'Межосевые расстояния совпадают: {mm(pitch)} + {mm(pitch)} мм. Средний шип остаётся прямым.', 3.8)
    d.text(14, 177, "Крайний фиксатор — два ушка", 4.6)
    d.text(209, 177, "Средний центровочный шип", 4.6)
    scale, cx, cy = 4.2, 71, 235
    center = o["BeadEndInset"]
    m = (scale, 0, 0, -scale, cx - center * scale, cy)
    d.shape(b["fixer"], m)
    for bend in b["bends"]:
        if center - 10 <= bend["x1"] <= center + 10:
            d.line([(cx + (bend["x1"] - center) * scale, cy - bend["y1"] * scale), (cx + (bend["x2"] - center) * scale, cy - bend["y2"] * scale)], "#c94435", .4, "2 1")
    left, right = cx - 6 * scale, cx + 6 * scale
    d.dh(left, right, 282, cy + 8 * scale, "12")
    d.dv(cy - 5 * scale, cy, 18, cx - 10 * scale, "5")
    d.dv(cy, cy + 8 * scale, 124, right, "8")
    d.dh(left, left + o["BeadEarWidth"] * scale, 296, cy + 8 * scale, mm(o["BeadEarWidth"]))
    d.dh(right - o["BeadEarWidth"] * scale, right, 296, cy + 8 * scale, mm(o["BeadEarWidth"]))
    d.text(142, 217, "Красный пунктир —", 3.6, "#b83c30")
    d.text(142, 224, "отогнуть в стороны", 3.6, "#b83c30")
    d.text(142, 231, "пассатижами", 3.6, "#b83c30")
    d.text(27, 309, "Шейка 7,4 · свободный вылет ушка 5,8", 3.5)
    scale2, mx, my = 5.3, 254, 235
    mid = b["length"] / 2
    m2 = (scale2, 0, 0, -scale2, mx - mid * scale2, my)
    d.shape(b["locator"], m2)
    d.dh(mx - 3 * scale2, mx + 3 * scale2, 282, my + 5 * scale2, "6")
    d.dv(my, my + 5 * scale2, 296, mx + 3 * scale2, "5")
    d.text(306, 252, "R3", 3.8)
    d.text(228, 300, "Не загибать", 4.2, "#1671b7")
    for axis, xx, factor in [(b["axes"][0], 45, 4.2), (b["axes"][1], 237, 5.3)]:
        slot = axis["slot"]; rect = slot["bounds"]
        transform = (factor, 0, 0, factor, xx - rect["x"] * factor, 324 - rect["y"] * factor)
        d.shape(slot, transform, "#d4eaff", "#1671b7", .35)
        d.text(xx - 10, 346, f'Паз {mm(rect["width"])} × {mm(rect["height"])}', 3.8)
    d.text(14, 361, "Паз шире шипа на 0,2 мм; толщина 2 мм входит в паз 2,2 мм. Передняя и задняя полосы взаимозаменяемы.", 3.5)
    d.text(14, 369, "Приведены реальные контуры с прорезями у корней ушек. Это контрольный чертёж, не файл для резки.", 3.5)
    d.save(folder / "02-bead-joint-dimensions.svg")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    geometry = json.loads((args.folder / "geometry.json").read_text(encoding="utf-8-sig"))
    frame_drawing(geometry, args.folder)
    bead_drawing(geometry, args.folder)
    print("Dimensioned exact-contour drawings:", args.folder)
