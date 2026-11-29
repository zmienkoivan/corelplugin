using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace VanyaTools.Native
{
    internal static class LoftPartitionFlatOutput
    {
        private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
        private static string N(double n) { return n.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture); }
        private static XElement Root(double w, double h, string title)
        {
            return new XElement(Svg + "svg", new XAttribute("version", "1.1"), new XAttribute("width", N(w) + "mm"),
                new XAttribute("height", N(h) + "mm"), new XAttribute("viewBox", "0 0 " + N(w) + " " + N(h)),
                new XElement(Svg + "title", title));
        }
        private static XElement Layer(string id, string color)
        {
            return new XElement(Svg + "g", new XAttribute("id", id), new XAttribute("fill", "none"),
                new XAttribute("stroke", color), new XAttribute("stroke-width", "0.01"));
        }
        private static void Draw(XElement cut, XElement bends, XElement marks, LoftFlatPart p, string transform)
        {
            cut.Add(new XElement(Svg + "path", new XAttribute("id", p.Id), new XAttribute("d", p.Path),
                new XAttribute("fill-rule", "evenodd"), new XAttribute("transform", transform)));
            if (bends == null) return;
            DrawBends(bends, p, transform);
            DrawMark(marks, p, transform);
        }
        private static void DrawBends(XElement bends, LoftFlatPart p, string transform)
        {
            var bg = new XElement(Svg + "g", new XAttribute("id", "fold-" + p.Id), new XAttribute("transform", transform));
            bends.Add(bg);
            foreach (var line in p.Bends)
                bg.Add(new XElement(Svg + "path", new XAttribute("id", line.Id), new XAttribute("d",
                    "M " + N(line.A.X) + " " + N(line.A.Y) + " L " + N(line.B.X) + " " + N(line.B.Y)),
                    new XElement(Svg + "title", line.Instruction)));
        }
        private static void DrawMark(XElement marks, LoftFlatPart p, string transform)
        {
            var mg = new XElement(Svg + "g", new XAttribute("id", "mark-" + p.Id), new XAttribute("transform", transform));
            marks.Add(mg);
            if (p.MarkGeometry == null) throw new InvalidOperationException("Не построена маркировка: " + p.Id);
            mg.Add(new XElement(Svg + "path", new XAttribute("d", LoftFlatGeometry.Path(p.MarkGeometry)),
                new XAttribute("fill", "none"), new XAttribute("stroke-width", "0.01"),
                new XAttribute("stroke-linecap", "round"), new XAttribute("stroke-linejoin", "round"),
                new XAttribute("data-code", p.MarkCode), new XAttribute("data-operation", "vector-mark"),
                new XAttribute("data-feature", p.MarkFeature), new XAttribute("data-font", "Vanya Draft Single Stroke"),
                new XAttribute("data-height-mm", N(p.MarkTextHeight))));
        }
        public static XDocument Part(LoftFlatPart p, bool technical)
        {
            var root = Root(p.Bounds.Width + 20, p.Bounds.Height + 20, p.Id + (technical ? " · рез / гиб / маркировка · мм" : " · только рез · мм"));
            var cut = Layer("CUT", "#ff0000"); root.Add(cut);
            var bends = technical ? Layer("BEND-NOT-CUT", "#d65a17") : null;
            var marks = technical ? Layer("MARK-NOT-CUT", "#20713b") : null;
            if (technical) root.Add(bends, marks);
            Draw(cut, bends, marks, p, "translate(" + N(10 - p.Bounds.X) + " " + N(10 - p.Bounds.Y) + ")");
            return new XDocument(root);
        }
        public static XDocument Layout(LoftPartitionFabrication f, bool beads, bool technical)
        {
            return NestOverview(LoftNestLayout.Build(f, f.Parts.Where(p => (p.CellId != null) == beads)), technical);
        }
        public static XDocument PartMark(LoftFlatPart p)
        {
            var root = Root(p.Bounds.Width + 20, p.Bounds.Height + 20, p.MarkCode + " · только маркировка · мм");
            var marks = Layer("MARK-NOT-CUT", "#20713b"); root.Add(marks);
            DrawMark(marks, p, "translate(" + N(10 - p.Bounds.X) + " " + N(10 - p.Bounds.Y) + ")");
            return new XDocument(root);
        }
        public static XDocument NestMark(LoftNestSheet sheet)
        {
            var root = Root(sheet.Width, sheet.Height, "Лист " + sheet.Number + " · только маркировка · мм");
            var marks = Layer("MARK-NOT-CUT", "#20713b"); root.Add(marks);
            foreach (var placement in sheet.Placements) DrawMark(marks, placement.Part, Transform(placement.Transform));
            return new XDocument(root);
        }
        public static XDocument PartBend(LoftFlatPart p)
        {
            var root = Root(p.Bounds.Width + 20, p.Bounds.Height + 20, p.MarkCode + " · линии сгиба · мм");
            var bends = Layer("BEND-NOT-CUT", "#d65a17"); root.Add(bends);
            DrawBends(bends, p, "translate(" + N(10 - p.Bounds.X) + " " + N(10 - p.Bounds.Y) + ")");
            return new XDocument(root);
        }
        public static XDocument NestBend(LoftNestSheet sheet)
        {
            var root = Root(sheet.Width, sheet.Height, "Лист " + sheet.Number + " · линии сгиба · мм");
            var bends = Layer("BEND-NOT-CUT", "#d65a17"); root.Add(bends);
            foreach (var p in sheet.Placements) DrawBends(bends, p.Part, Transform(p.Transform));
            return new XDocument(root);
        }
        public static XDocument NestOverview(LoftNestLayout layout, bool technical)
        {
            double header = technical ? 28 : 0;
            double width = layout.Sheets.Max(s => s.Width), height = layout.Sheets.Sum(s => s.Height + header + 30) - 30;
            var root = Root(width, height, "Обзор раскладки по листам · 1:1 мм");
            var sheets = technical ? Layer("SHEET-NOT-CUT", "#607d8b") : null;
            if (technical) root.Add(sheets);
            var cut = Layer("CUT", "#ff0000"); root.Add(cut);
            var bends = technical ? Layer("BEND-NOT-CUT", "#d65a17") : null;
            var marks = technical ? Layer("MARK-NOT-CUT", "#20713b") : null;
            if (technical) root.Add(bends, marks);
            double y = 0;
            foreach (var sheet in layout.Sheets)
            {
                if (technical)
                {
                    Text(sheets, 10, y + 18, "Лист " + sheet.Number + " · " + N(sheet.Width) + " × " + N(sheet.Height) +
                        " мм · деталей: " + sheet.Placements.Count, 10, false, "#445b6b");
                    sheets.Add(new XElement(Svg + "rect", new XAttribute("x", "0"), new XAttribute("y", N(y + header)),
                        new XAttribute("width", N(sheet.Width)), new XAttribute("height", N(sheet.Height)),
                        new XAttribute("stroke-width", "0.4"), new XAttribute("stroke-dasharray", "8 4")));
                }
                foreach (var placement in sheet.Placements)
                {
                    var matrix = placement.Transform; matrix.Translate(0, y + header);
                    Draw(cut, bends, marks, placement.Part, Transform(matrix));
                }
                y += sheet.Height + header + 30;
            }
            return new XDocument(root);
        }
        public static XDocument NestSheet(LoftNestSheet sheet, bool technical)
        {
            var single = new LoftNestLayout(); single.Sheets.Add(sheet); return NestOverview(single, technical);
        }
        private static string Transform(Matrix m) { return "matrix(" + N(m.M11) + " " + N(m.M12) + " " + N(m.M21) + " " + N(m.M22) + " " + N(m.OffsetX) + " " + N(m.OffsetY) + ")"; }
        public static XDocument GlazingSection(LoftPartitionModel p)
        {
            var o = p.Options; const double s = 5, ox = 55;
            double oy = 50 + Math.Max(20, Math.Max(o.BeadWidth, o.RearBeadWidth)) * s;
            double footer = oy + o.HorizontalFace * s + 25;
            double z = o.HorizontalOffset + o.HorizontalDepth / 2, front = z - o.GlassThickness / 2 - o.GasketThickness - o.SheetThickness,
                back = z + o.GlassThickness / 2 + o.GasketThickness;
            var root = Root(Math.Max(320, (o.HorizontalOffset + o.HorizontalDepth) * s + 120), footer + 60, "Посадка стекла · нижний край ячейки · схема 5:1");
            Text(root, 15, 15, "Посадка стекла · нижний край · 5:1", 6);
            Text(root, 15, 29, "Лицо слева, тыл справа · основной штапик и мини-упор", 4);
            Action<double, double, double, double, string> rect = (x, y, w, h, fill) => root.Add(new XElement(Svg + "rect",
                new XAttribute("x", N(ox + x * s)), new XAttribute("y", N(oy - (y + h) * s)),
                new XAttribute("width", N(w * s)), new XAttribute("height", N(h * s)), new XAttribute("fill", fill)));
            rect(o.HorizontalOffset, -o.HorizontalFace, o.SheetThickness, o.HorizontalFace, "#30383d");
            rect(o.HorizontalOffset, -o.SheetThickness, o.HorizontalDepth, o.SheetThickness, "#30383d");
            if (o.PerimeterWallFacing) rect(o.HorizontalOffset + o.HorizontalFace - o.SheetThickness, -o.HorizontalDepth, o.SheetThickness, o.HorizontalDepth, "#30383d");
            else rect(o.HorizontalOffset, -o.HorizontalFace, o.HorizontalDepth, o.SheetThickness, "#30383d");
            rect(z - o.GlassThickness / 2, o.GlassEdgeGap, o.GlassThickness, 18, "#9bcedb");
            rect(front, 0, o.SheetThickness, o.BeadWidth, "#e7b36f");
            rect(back, 0, o.SheetThickness, o.RearBeadWidth, "#a9bb8a");
            if (o.GasketThickness > 0)
            {
                rect(front + o.SheetThickness, o.GlassEdgeGap, o.GasketThickness, Math.Max(.1, o.BeadWidth - o.GlassEdgeGap), "#71808a");
                rect(back - o.GasketThickness, o.GlassEdgeGap, o.GasketThickness, Math.Max(.1, o.RearBeadWidth - o.GlassEdgeGap), "#71808a");
            }
            Text(root, 15, footer, "Стекло " + N(o.GlassThickness) + " мм · прокладки " + N(o.GasketThickness) + " мм с каждой стороны", 4);
            Text(root, 15, footer + 13, "Лицевой штапик " + N(o.BeadWidth) + " мм · задний упор " + N(o.RearBeadWidth) + " мм", 4);
            Text(root, 15, footer + 26, "Край стекла: зазор " + N(o.GlassEdgeGap) + " мм · горизонталь утоплена на " + N(o.HorizontalOffset) + " мм", 4);
            Text(root, 15, footer + 41, "Разрез между шипами; радиусы и отогнутые ушки условно не показаны", 3.5);
            return new XDocument(root);
        }
        public static void Save(string folder, LoftPartitionFabrication f)
        {
            Layout(f, false, false).Save(Path.Combine(folder, "04-cut-frame.svg"));
            Layout(f, true, false).Save(Path.Combine(folder, "05-cut-beads.svg"));
            Layout(f, false, true).Save(Path.Combine(folder, "06-map-frame.svg"));
            Layout(f, true, true).Save(Path.Combine(folder, "07-map-beads.svg"));
            GlazingSection(f.Model).Save(Path.Combine(folder, "08-glazing-section.svg"));
            var coupon = Coupons(f);
            Layout(coupon, false, false).Save(Path.Combine(folder, "12-test-cut.svg"));
            Layout(coupon, false, true).Save(Path.Combine(folder, "13-test-map.svg"));
            string cuts = Path.Combine(folder, "parts-cut"), tech = Path.Combine(folder, "parts-tech"), marks = Path.Combine(folder, "parts-mark");
            Directory.CreateDirectory(cuts); Directory.CreateDirectory(tech); Directory.CreateDirectory(marks);
            string foldFiles = Path.Combine(folder, "parts-bend"); Directory.CreateDirectory(foldFiles);
            foreach (var group in f.Groups)
            {
                Part(group.Template, false).Save(Path.Combine(cuts, group.Code + ".svg"));
                Part(group.Template, true).Save(Path.Combine(tech, group.Code + ".svg"));
                PartMark(group.Template).Save(Path.Combine(marks, group.Code + ".svg"));
                PartBend(group.Template).Save(Path.Combine(foldFiles, group.Code + ".svg"));
            }
            var csv = new StringBuilder("Код;Количество;Тип;Длина в сборке мм;Габарит развёртки X мм;Габарит развёртки Y мм;Толщина мм;Позиции\r\n");
            foreach (var g in f.Groups) { var p = g.Template; csv.AppendLine(String.Join(";", new[] { g.Code, g.Quantity.ToString(), p.CellId == null ? "рама" : "штапик/упор", N(p.Length),
                N(p.Bounds.Width), N(p.Bounds.Height), N(p.Thickness), String.Join(", ", g.Instances.Select(q => q.Id)) })); }
            File.WriteAllText(Path.Combine(folder, "09-parts.csv"), csv.ToString(), new UTF8Encoding(true));
            var glass = new StringBuilder("ID;Ширина стекла мм;Высота стекла мм;Толщина мм;Зазор по краю мм\r\n");
            foreach (var g in f.Model.Glass) glass.AppendLine(String.Join(";", new[] { g.Id, N(g.Width), N(g.Height), N(g.Thickness), N(f.Model.Options.GlassEdgeGap) }));
            File.WriteAllText(Path.Combine(folder, "10-glass.csv"), glass.ToString(), new UTF8Encoding(true));
            var byId = f.Parts.ToDictionary(p => p.Id);
            var joints = new StringBuilder("ID;Тип;Позиция с шипом;Ответная позиция;Код детали с шипом;Код ответной;Шип;Паз;Положение вдоль ответной детали мм;Глубина от лица мм;Ход вниз мм\r\n");
            foreach (var j in f.Connections) joints.AppendLine(String.Join(";", new[] { j.Id, j.Kind, j.Source, j.Target, byId[j.Source].MarkCode, byId[j.Target].MarkCode, j.TabId, j.SlotId, N(j.Position), N(j.Depth), N(j.Travel) }));
            File.WriteAllText(Path.Combine(folder, "11-joints.csv"), joints.ToString(), new UTF8Encoding(true));
            var positions = new StringBuilder("Позиция;Код;Назначение;Ячейка\r\n");
            foreach (var p in f.Parts) positions.AppendLine(String.Join(";", new[] { p.Id, p.MarkCode, p.Name, p.CellId ?? "" }));
            File.WriteAllText(Path.Combine(folder, "14-positions.csv"), positions.ToString(), new UTF8Encoding(true));
            var mount = new StringBuilder("Позиция;Код;Вдоль профиля мм;Глубина от лица мм;Диаметр мм\r\n");
            foreach (var h in f.MountHoles) mount.AppendLine(String.Join(";", new[] { h.PartId, byId[h.PartId].MarkCode, N(h.Axis), N(h.Depth), N(h.Diameter) }));
            File.WriteAllText(Path.Combine(folder, "15-wall-mounts.csv"), mount.ToString(), new UTF8Encoding(true));
            var allNest = LoftNestLayout.Build(f, f.Parts); string nestFolder = Path.Combine(folder, "nest"); Directory.CreateDirectory(nestFolder);
            foreach (var sheet in allNest.Sheets)
            {
                NestSheet(sheet, false).Save(Path.Combine(nestFolder, "sheet-" + sheet.Number.ToString("00") + "-cut.svg"));
                NestSheet(sheet, true).Save(Path.Combine(nestFolder, "sheet-" + sheet.Number.ToString("00") + "-map.svg"));
                NestMark(sheet).Save(Path.Combine(nestFolder, "sheet-" + sheet.Number.ToString("00") + "-mark.svg"));
                NestBend(sheet).Save(Path.Combine(nestFolder, "sheet-" + sheet.Number.ToString("00") + "-bend.svg"));
            }
            NestOverview(allNest, true).Save(Path.Combine(folder, "16-nest-overview.svg"));
            var marking = new StringBuilder("Позиция;Код;Место;Тип места;Центр X мм;Центр Y мм;Высота знака мм;Поворот градусов;Закрывающая горизонталь\r\n");
            foreach (var p in f.Parts) marking.AppendLine(String.Join(";", new[] { p.Id, p.MarkCode, p.MarkFeature, p.MarkKind,
                N(p.Mark.X), N(p.Mark.Y), N(p.MarkTextHeight), N(p.MarkAngle), p.MarkCoveringPart ?? "" }));
            File.WriteAllText(Path.Combine(folder, "17-marking.csv"), marking.ToString(), new UTF8Encoding(true));
            MarkingTest().Save(Path.Combine(folder, "18-marking-test.svg"));
            var process = new StringBuilder("Код;Количество;Рез 1 шт. мм;Рез всего мм;Гибов профиля всего;Ручных отгибов всего;Длина линий сгиба всего мм;Маркировка всего мм\r\n");
            double cutLength = 0, foldLength = 0, markLength = 0; int profileFolds = 0, earFolds = 0;
            foreach (var group in f.Groups)
            {
                var p = group.Template; int qty = group.Quantity;
                double cut = LoftFlatGeometry.Length(p.Geometry), folds = p.Bends.Sum(b => (b.B - b.A).Length), mark = LoftFlatGeometry.Length(p.MarkGeometry);
                int profile = p.Section == null ? 0 : p.Bends.Count * qty, ears = p.Section == null ? p.Bends.Count * qty : 0;
                cutLength += cut * qty; foldLength += folds * qty; markLength += mark * qty; profileFolds += profile; earFolds += ears;
                process.AppendLine(String.Join(";", new[] { group.Code, qty.ToString(), N(cut), N(cut * qty), profile.ToString(), ears.ToString(), N(folds * qty), N(mark * qty) }));
            }
            process.AppendLine(String.Join(";", new[] { "ИТОГО", f.Parts.Count.ToString(), "", N(cutLength), profileFolds.ToString(), earFolds.ToString(), N(foldLength), N(markLength) }));
            File.WriteAllText(Path.Combine(folder, "19-process-estimate.csv"), process.ToString(), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(folder, "СБОРКА.txt"), String.Join("\r\n\r\n", f.Notes) +
                "\r\n\r\nМарки Rxxx — профили рамы, Bxxx — штапики. Совпадающие развёртки и гибы имеют одну марку; количество в 09-parts.csv. " +
                "14-positions.csv связывает общую марку с позицией в сборке. В позициях BF/BR — лицевая полоса/задний упор; далее зона, столбец, ряд и B/T/L/R (низ/верх/лево/право). " +
                "Столбцы слева направо, ряды снизу вверх при взгляде с лица. Обратную сторону не перенумеровывать зеркально.\r\n" +
                "Сверяйте код на детали с 01-assembly.svg и 09-parts.csv. На стойках код закрывается горизонталью, на штапике находится на центральном язычке. Место, высота и закрывающий профиль — в 17-marking.csv.\r\n" +
                "CUT — замкнутые контуры резки; BEND-NOT-CUT — линии гиба; MARK-NOT-CUT — однолинейные векторные траектории маркировки. 0,01 мм — толщина линии в SVG, не обещанная ширина следа лазера.\r\n" +
                "18-marking-test.svg — отдельный пробник шрифта высотой 1 / 1,5 / 2 / 2,5 / 3 мм. Режим поверхностной маркировки подбирается на станке, без сквозного прорезания язычка.\r\n" +
                "parts-mark и nest/sheet-XX-mark.svg — только маркировка, в координатах соответствующих файлов реза. Импортировать без масштабирования и центрирования по объектам: совмещать страницы/начала координат.\r\n" +
                "parts-bend и nest/sheet-XX-bend.svg — отдельные линии сгиба, совмещённые с резом. Для картона режим биговки/надсечки подбирается отдельно. 19-process-estimate.csv — длины траекторий и количество гибов без стоимости и без дополнительных пробников 12/13/18.\r\n" +
                "CAPTIONS-NOT-FOR-LASER — внешние подписи карты; SHEET-NOT-CUT — границы и размеры листов. В задание станку их не включать. Для резки по листам использовать nest/sheet-XX-cut.svg. 04/05 и parts-cut — альтернативные выдачи тех же деталей, не добавлять их повторно.\r\n" +
                "Раскладка учитывает формат, поле и междетальный зазор; одинаковые штапики размещаются встречно. Количество уникальных SVG умножать на количество в 09-parts.csv.\r\n" +
                "Крепёжные отверстия периметра — в 15-wall-mounts.csv. Дюбели и дверная фурнитура в комплект не входят.\r\n");
            File.AppendAllText(Path.Combine(folder, "СБОРКА.txt"),
                "\r\n12-test-cut.svg и 13-test-map.svg — проба: фрагменты стойки/горизонтали с реальными зацепами, по одному лицевому штапику и заднему упору и плоские полосы с их ответными пазами. " +
                "Это отдельные образцы TEST-*, не детали основной рамы. Сначала проверить их гибку, вставку/сдвиг и отгибание ушек. Полосы штапиков и плоские ответные образцы совмещать по центральному шипу.\r\n");
        }
        public static LoftPartitionFabrication Coupons(LoftPartitionFabrication f)
        {
            var sample = new LoftPartitionFabrication { Model = f.Model };
            var byId = f.Parts.ToDictionary(p => p.Id);
            var joint = f.Connections.FirstOrDefault(j => j.Kind == "frame-flange" && j.TabLevel > 0 && !j.AtEnd &&
                f.Model.Members.First(m => m.Id == j.Source).Y > 0);
            if (joint != null)
            {
                var beam = f.Model.Members.First(m => m.Id == joint.Source);
                var post = f.Model.Members.First(m => m.Id == joint.Target);
                var a = byId[joint.Source]; var b = byId[joint.Target];
                double start = Math.Max(0, beam.Y - post.Y - 12), finish = Math.Min(b.Length, beam.Y - post.Y + beam.Height + joint.Travel + 12);
                sample.Parts.Add(Crop(b, "TEST-POST", new Rect(start, b.Bounds.Y, finish - start, b.Bounds.Height), true));
                sample.Parts.Add(Crop(a, "TEST-RAIL", new Rect(a.Bounds.X, a.Bounds.Y, Math.Min(90, a.Bounds.Width), a.Bounds.Height), true));
            }
            foreach (bool rear in new[] { false, true })
            {
                var bead = f.Model.Beads.FirstOrDefault(b => b.Rear == rear && b.Edge == "B");
                if (bead == null) continue;
                var a = byId[bead.Id]; var b = byId[bead.HostId];
                var locator = f.Connections.First(j => j.Source == bead.Id && j.Kind == "bead-locator");
                var receiver = f.Model.Members.First(m => m.Id == bead.HostId);
                double v = f.ReceiverV(receiver, b.Section, locator.Depth, locator.TargetRightOrTop);
                string prefix = rear ? "TEST-REAR" : "TEST-FRONT";
                sample.Parts.Add(Crop(a, prefix, a.Bounds, true));
                double margin = Math.Min(8, f.Model.Options.BeadEndInset / 3);
                var strip = Crop(b, prefix + "-SLOTS", new Rect(margin, v - 3.1, b.Length - 2 * margin, 6.2), false);
                strip.Mark = new Point(strip.Bounds.X + strip.Bounds.Width / 2, v - 1.4);
                sample.Parts.Add(strip);
            }
            for (int i = 0; i < sample.Parts.Count; i++) sample.Parts[i].MarkCode = "T" + (i + 1).ToString("000");
            LoftPartitionMarking.Assign(sample);
            return sample;
        }
        private static LoftFlatPart Crop(LoftFlatPart source, string id, Rect bounds, bool folds)
        {
            var shape = LoftFlatGeometry.Combine(source.Geometry, new RectangleGeometry(bounds), GeometryCombineMode.Intersect);
            var p = new LoftFlatPart { Id = id, Name = "Проба " + source.Id, Kind = "test-coupon", Length = bounds.Width,
                Face = folds ? source.Face : bounds.Height, Depth = source.Depth, Thickness = source.Thickness, Base = shape, Section = folds ? source.Section : null,
                Mark = new Point(bounds.X + bounds.Width / 2, folds ? source.Mark.Y : bounds.Y + bounds.Height / 2) };
            if (folds)
                foreach (var line in source.Bends)
                {
                    if (Math.Abs(line.A.Y - line.B.Y) < .001)
                        p.Bends.Add(new LoftFlatLine { Id = id + "-" + p.Bends.Count, A = new Point(Math.Max(bounds.Left, line.A.X), line.A.Y),
                            B = new Point(Math.Min(bounds.Right, line.B.X), line.B.Y), Instruction = line.Instruction });
                    else p.Bends.Add(new LoftFlatLine { Id = id + "-" + p.Bends.Count, A = line.A, B = line.B, Instruction = line.Instruction });
                }
            p.Finish();
            foreach (var zone in source.MarkZones)
            {
                var clipped = LoftFlatGeometry.Combine(zone.Shape, p.Geometry, GeometryCombineMode.Intersect);
                if (clipped.GetArea() > .01) p.MarkZones.Add(new LoftMarkZone { Feature = zone.Feature, Kind = zone.Kind, Shape = clipped,
                    CoveringPart = zone.CoveringPart, CoveredBounds = zone.CoveredBounds });
            }
            return p;
        }
        public static XDocument MarkingTest()
        {
            var root = Root(80, 45, "Пробник однолинейной маркировки · мм");
            var cut = Layer("CUT", "#ff0000"); root.Add(cut);
            cut.Add(new XElement(Svg + "rect", new XAttribute("x", "0"), new XAttribute("y", "0"), new XAttribute("width", "80"), new XAttribute("height", "45")));
            var marks = Layer("MARK-NOT-CUT", "#20713b"); root.Add(marks);
            marks.SetAttributeValue("stroke-linecap", "round"); marks.SetAttributeValue("stroke-linejoin", "round");
            var captions = new XElement(Svg + "g", new XAttribute("id", "CAPTIONS-NOT-FOR-LASER")); root.Add(captions);
            int row = 0;
            foreach (double height in new[] { 1.0, 1.5, 2.0, 2.5, 3.0 })
            {
                double y = 6 + row++ * 8;
                foreach (var item in new[] { new { Code = "R001", X = 13.0 }, new { Code = "B789", X = 33.0 } })
                    marks.Add(new XElement(Svg + "path", new XAttribute("d", LoftFlatGeometry.Path(LoftDraftFont.Draw(item.Code, height, new Point(item.X, y), 0))),
                        new XAttribute("data-height-mm", N(height)), new XAttribute("data-operation", "vector-mark")));
                Text(captions, 48, y + .8, "h = " + N(height) + " мм", 2.5);
            }
            return new XDocument(root);
        }
        private static void Text(XElement root, double x, double y, string text, double size, bool centered = false, string fill = "#30383d")
        {
            root.Add(new XElement(Svg + "text", new XAttribute("x", N(x)), new XAttribute("y", N(y)),
                new XAttribute("font-family", "Arial"), new XAttribute("font-size", N(size)), new XAttribute("fill", fill),
                new XAttribute("stroke", "none"), new XAttribute("text-anchor", centered ? "middle" : "start"), text));
        }
    }
}
