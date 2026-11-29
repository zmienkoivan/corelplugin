using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml.Linq;

namespace VanyaTools.Native
{
    internal static class LoftPartitionOutput
    {
        private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
        private static string N(double n) { return LoftPartitionModel.F(n); }

        public static XDocument Assembly(LoftPartitionModel p, LoftPartitionFabrication fabrication = null)
        {
            var o = p.Options;
            var codes = fabrication?.Parts.ToDictionary(q => q.Id, q => q.MarkCode);
            const double ox = 150, oy = 180;
            double sheetWidth = Math.Max(o.Width + 350, Math.Max(3100, 850 + 5 * (o.VerticalFace + o.HorizontalFace)));
            double sheetHeight = o.Height + 800 + 5 * Math.Max(o.VerticalDepth, o.HorizontalDepth);
            var root = new XElement(Svg + "svg", new XAttribute("version", "1.1"),
                new XAttribute("width", N(sheetWidth) + "mm"),
                new XAttribute("height", N(sheetHeight) + "mm"),
                new XAttribute("viewBox", "0 0 " + N(sheetWidth) + " " + N(sheetHeight)),
                new XElement(Svg + "title", "Лофт-перегородка — компоновка, не файл резки"));
            Text(root, ox, 45, "Лофт-перегородка · вид с лицевой стороны · 1:1", 38);
            Dim(root, ox, 115, ox + o.Width, 115, N(o.Width));
            Dim(root, 70, oy, 70, oy + o.Height, N(o.Height), true);
            var glass = new XElement(Svg + "g", new XAttribute("id", "clear-apertures-not-glass-cut-sizes"));
            var metal = new XElement(Svg + "g", new XAttribute("id", "assembled-profile-envelopes-not-cut-paths"));
            var labels = new XElement(Svg + "g", new XAttribute("id", "assembly-labels"));
            root.Add(glass, metal, labels);
            foreach (var c in p.Cells)
            {
                double x = ox + c.X, y = oy + o.Height - c.Y - c.Height;
                Rect(glass, x, y, c.Width, c.Height, "#dceef1");
                double fs = Math.Min(30, Math.Min(c.Width / 9, c.Height / 3));
                Text(labels, x + c.Width / 2, y + c.Height / 2 - fs / 3, c.Id, fs, true);
                Text(labels, x + c.Width / 2, y + c.Height / 2 + fs, N(c.Width) + " × " + N(c.Height), fs, true);
            }
            foreach (var m in p.Members)
            {
                double x = ox + m.X, y = oy + o.Height - m.Y - m.Height;
                Rect(metal, x, y, m.Width, m.Height, "#30383d");
                var t = Text(labels, x + m.Width / 2, y + m.Height / 2, codes == null ? m.Id : codes[m.Id],
                    Math.Min(14, (m.Vertical ? m.Width : m.Height) * 0.55), true);
                t.SetAttributeValue("fill", "#ffffff");
                t.SetAttributeValue("dominant-baseline", "central");
                if (m.Vertical) t.SetAttributeValue("transform", "rotate(-90 " + N(x + m.Width / 2) + " " + N(y + m.Height / 2) + ")");
            }
            var beads = new XElement(Svg + "g", new XAttribute("id", "front-beads")); root.Add(beads);
            foreach (var b in p.Beads.Where(b => !b.Rear))
            {
                var bounds = b.Bounds; double x = ox + bounds.X, y = oy + o.Height - bounds.Y - bounds.Height;
                Rect(beads, x, y, bounds.Width, bounds.Height, "#c29a64");
                var label = Text(beads, x + bounds.Width / 2, y + bounds.Height / 2, codes == null ? b.Id : codes[b.Id], Math.Min(6, b.Width * .65), true);
                label.SetAttributeValue("dominant-baseline", "central");
                if (b.Vertical) label.SetAttributeValue("transform", "rotate(-90 " + N(x + bounds.Width / 2) + " " + N(y + bounds.Height / 2) + ")");
            }
            if (o.DoorEnabled)
            {
                double x = ox + o.DoorX, y = oy + o.Height - o.DoorHeight;
                var opening = new XElement(Svg + "rect", new XAttribute("id", "clear-door-opening"),
                    new XAttribute("x", N(x)), new XAttribute("y", N(y)),
                    new XAttribute("width", N(o.DoorWidth)), new XAttribute("height", N(o.DoorHeight)),
                    new XAttribute("fill", "none"), new XAttribute("stroke", "#68777c"),
                    new XAttribute("stroke-width", "2"), new XAttribute("stroke-dasharray", "12 12"));
                root.Add(opening);
                Text(root, x + o.DoorWidth / 2, y + o.DoorHeight / 2 - 30, "Чистый дверной проём", 30, true);
                Text(root, x + o.DoorWidth / 2, y + o.DoorHeight / 2 + 15,
                    N(o.DoorWidth) + " × " + N(o.DoorHeight), 36, true);
                if (o.DoorX > 0)
                    Dim(root, ox, oy + o.Height + 90, x, oy + o.Height + 90,
                        "До края проёма: " + N(o.DoorX));
                else Text(root, ox, oy + o.Height + 90, "Дверь вплотную к левой стене · отступ 0 мм", 30);
            }
            double noteY = oy + o.Height + 190;
            Text(root, ox, noteY, "Лист " + N(o.SheetThickness) + " мм · вертикали " + N(o.VerticalFace) + " × " + N(o.VerticalDepth) +
                " · горизонтали " + N(o.HorizontalFace) + " × " + N(o.HorizontalDepth) + " мм", 30);
            Text(root, ox, noteY + 50, "Размеры ячеек — чистые проёмы. BF — лицевые штапики; BR — задние мини-упоры (показаны на карте деталей).", 28);
            Text(root, ox, noteY + 100, "Стекло " + N(o.GlassThickness) + " мм · штапик " + N(o.BeadWidth) + " мм · задний упор " + N(o.RearBeadWidth) + " мм · зазор по краю " + N(o.GlassEdgeGap) + " мм", 28);
            double sectionY = noteY + 220;
            Text(root, ox, sectionY - 40, "Сечения профилей · 5:1 · открытая сторона сзади (у горизонталей предварительно)", 28);
            Section(root, ox + 50, sectionY, o.VerticalFace, o.VerticalDepth, o.SheetThickness, "Вертикаль");
            Section(root, ox + Math.Max(650, o.VerticalFace * 5 + 350), sectionY,
                o.HorizontalFace, o.HorizontalDepth, o.SheetThickness, "Горизонталь");
            return new XDocument(root);
        }

        public static string Save(string parent, LoftPartitionModel p)
        {
            // Complete and validate all mating geometry before creating files.
            var fabrication = LoftPartitionFabrication.Build(p);
            string folder = Path.Combine(parent, "Перегородка-" + N(p.Options.Width) + "x" + N(p.Options.Height) + "-" +
                DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(folder);
            string marker = Path.Combine(folder, "НЕ_ЗАВЕРШЕНО.txt");
            File.WriteAllText(marker, "Сохранение не завершено. Повторите экспорт.");
            Assembly(p, fabrication).Save(Path.Combine(folder, "01-assembly.svg"));
            var json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            File.WriteAllText(Path.Combine(folder, "model.json"), json.Serialize(new
            {
                schema = 4, product = "loft-partition", stage = "parametric-flat-patterns", units = "mm",
                origin = "external-bottom-left; x-right; y-up; z-from-front; horizontal-web-offset=HorizontalOffset",
                doorDimensions = "clear-opening; DoorX-to-left-clear-edge", options = p.Options,
                wallSupports = p.WallSupports.ToArray(),
                members = p.Members.Select(m => new { m.Id, m.Role, m.Vertical, m.X, m.Y, m.Width, m.Height, m.Depth,
                    assembledLength = m.Length, m.StartSupport, m.EndSupport, m.Orientation }).ToArray(),
                apertures = p.Cells.Select(c => new { c.Id, c.Zone, c.Column, c.Row, c.X, c.Y, c.Width, c.Height,
                    c.Left, c.Right, c.Bottom, c.Top }).ToArray(),
                beads = p.Beads.Select(b => new { b.Id, b.CellId, b.HostId, b.Edge, b.Rear, b.Vertical, b.X, b.Y, b.Length, b.Width, b.DepthCenter }).ToArray(),
                glass = p.Glass.ToArray(),
                flatParts = fabrication.Parts.Select(q => new { q.Id, q.MarkCode, q.Kind, q.CellId, q.Length, q.Thickness,
                    minX = q.Bounds.X, minY = q.Bounds.Y, flatWidth = q.Bounds.Width, flatHeight = q.Bounds.Height,
                    marking = new { feature = q.MarkFeature, kind = q.MarkKind, x = q.Mark.X, y = q.Mark.Y, height = q.MarkTextHeight,
                        angle = q.MarkAngle, coveringPart = q.MarkCoveringPart, font = "Vanya Draft Single Stroke", operation = "vector-mark" },
                    bends = q.Bends.Select(l => new { l.Id, x1 = l.A.X, y1 = l.A.Y, x2 = l.B.X, y2 = l.B.Y, l.Instruction }).ToArray(),
                    tabs = q.Tabs.Select(t => new { t.Id, t.Kind, t.Mate }).ToArray(),
                    cuts = q.Cuts.Select(t => new { t.Id, t.Kind, t.Mate }).ToArray() }).ToArray(),
                connections = fabrication.Connections.Select(j => new { j.Id, j.Kind, j.Source, j.Target, j.TabId, j.SlotId,
                    j.Position, j.Depth, j.Span, j.Travel, j.AtEnd, j.TargetRightOrTop, j.TabLevel, j.SourceOrigin, j.SourceSlope, j.SourceSurface }).ToArray(),
                partTypes = fabrication.Groups.Select(g => new { g.Code, g.Quantity, template = g.Template.Id, positions = g.Instances.Select(q => q.Id).ToArray() }).ToArray(),
                mountingHoles = fabrication.MountHoles.Select(h => new { h.PartId, h.Axis, h.Depth, h.Diameter }).ToArray(),
                fabricationNotes = fabrication.Notes.ToArray()
            }), new UTF8Encoding(false));
            var members = new StringBuilder("ID;Назначение;X мм;Y мм;Длина в сборке мм;Лицевая ширина мм;Глубина мм;Опора начала;Опора конца\r\n");
            foreach (var m in p.Members)
                members.AppendLine(String.Join(";", new[] { m.Id, m.Role, N(m.X), N(m.Y), N(m.Length),
                    N(m.Vertical ? m.Width : m.Height), N(m.Depth), m.StartSupport ?? "", m.EndSupport ?? "" }));
            File.WriteAllText(Path.Combine(folder, "02-members.csv"), members.ToString(), new UTF8Encoding(true));
            var cells = new StringBuilder("ID;X мм;Y мм;Чистая ширина мм;Чистая высота мм;Слева;Справа;Снизу;Сверху\r\n");
            foreach (var c in p.Cells)
                cells.AppendLine(String.Join(";", new[] { c.Id, N(c.X), N(c.Y), N(c.Width), N(c.Height), c.Left, c.Right, c.Bottom, c.Top }));
            File.WriteAllText(Path.Combine(folder, "03-apertures.csv"), cells.ToString(), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(folder, "ПРОЧИТАЙ.txt"),
                "Параметрическая компоновка лофт-перегородки. Все размеры в мм.\r\n" +
                "01-assembly.svg — сборочный вид спереди 1:1, сечения 5:1; не файл для лазерной резки.\r\n" +
                "model.json — параметры для повторного открытия и связи деталей с ячейками.\r\n" +
                "02-members.csv — габариты профилей в сборке, без шипов и припусков гибки.\r\n" +
                "03-apertures.csv — чистые проёмы ячеек, НЕ размеры стекла.\r\n" +
                "G-L/R/T/M-столбец-ряд — ячейки слева, справа, над дверью и без двери; ряды снизу вверх.\r\n" +
                "V-L/R — крайние стойки; V-DL/DR — дверные; H-D — цельная дверная перемычка.\r\n" +
                "В режиме без двери используются количество столбцов и ширины из левой зоны.\r\n" +
                "Числовые списки разделяются пробелом или точкой с запятой; десятичная запятая допустима.\r\n" +
                "Пустой список делит проём поровну; один * забирает оставшийся чистый размер.\r\n" +
                "DoorX измеряется от наружного левого края перегородки до левого края ЧИСТОГО проёма.\r\n" +
                "DoorX=0 — дверь у левой стены; DoorX=Width-DoorWidth — у правой. Между дверью и стеной стойки нет.\r\n" +
                "WALL-L/R — опоры перемычки на стене, не металлические детали; крайняя стойка остаётся только над дверью.\r\n" +
                "При выравнивании верхнего ряда его высота берётся из верхней ячейки над дверью; список боковых высот задаёт только нижние ряды.\r\n" +
                "Горизонтали утоплены от лица вертикалей на " + N(p.Options.HorizontalOffset) + " мм. " + (p.Options.PerimeterWallFacing ? "Периметр открыт к стенам, полу и потолку; внутренние профили назад." : "Швеллеры открыты назад.") + "\r\n" +
                "04/05-cut-*.svg — только контуры резки рамы и штапиков. 06/07-map-*.svg — те же позиции с маркировкой и гибами.\r\n" +
                "parts-cut — одна развёртка каждого уникального кода; количество — в 09-parts.csv. parts-tech — рез, гиб и маркировка.\r\n" +
                "08-glazing-section.svg — разрез посадки стекла; 09-parts.csv — весь комплект; 10-glass.csv — размеры стекла; 11-joints.csv — пары шип/паз.\r\n" +
                "Порядок сборки и особенности крайних узлов — в СБОРКА.txt. Отверстия периметра — в 15-wall-mounts.csv; сами крепления и дверная фурнитура не моделируются.\r\n");
            LoftPartitionFlatOutput.Save(folder, fabrication);
            File.Delete(marker); return folder;
        }

        public static LoftPartitionOptions Load(string path)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            var data = json.Deserialize<ParameterFile>(File.ReadAllText(path));
            if (data == null || data.schema < 1 || data.schema > 4 || data.product != "loft-partition" || data.options == null)
                throw new InvalidOperationException("Выберите model.json лофт-перегородки версии 1–4.");
            if (data.schema < 3) data.options.PerimeterWallFacing = false;
            if (data.schema < 4) data.options.AutoTopColumns = data.options.FitDoorToColumns = false;
            // Validate before changing a working form.
            LoftPartitionModel.Build(data.options); return data.options;
        }
        public sealed class ParameterFile
        {
            public int schema { get; set; }
            public string product { get; set; }
            public LoftPartitionOptions options { get; set; }
        }
        public static void OpenInCorel(string path)
        {
            object app = CorelApp.Get();
            app.GetType().InvokeMember("OpenDocument", BindingFlags.InvokeMethod, null, app,
                new object[] { new BStrWrapper(Path.GetFullPath(path)), 0 });
        }
        private static void Section(XElement root, double x, double y, double face, double depth, double t, string name)
        {
            const double s = 5;
            Rect(root, x, y, t * s, (depth - t) * s, "#30383d");
            Rect(root, x + (face - t) * s, y, t * s, (depth - t) * s, "#30383d");
            Rect(root, x, y + (depth - t) * s, face * s, t * s, "#30383d");
            Text(root, x, y - 10, "Тыл / открытая сторона", 22);
            Text(root, x, y + depth * s + 35, name + " " + N(face) + " × " + N(depth) + " · лицо снизу", 24);
        }
        private static XElement Text(XElement root, double x, double y, string text, double size, bool middle = false)
        {
            var node = new XElement(Svg + "text", new XAttribute("x", N(x)), new XAttribute("y", N(y)),
                new XAttribute("font-family", "Arial"), new XAttribute("font-size", N(size)),
                new XAttribute("fill", "#30383d"), new XAttribute("text-anchor", middle ? "middle" : "start"), text);
            root.Add(node); return node;
        }
        private static void Rect(XElement root, double x, double y, double w, double h, string fill)
        {
            root.Add(new XElement(Svg + "rect", new XAttribute("x", N(x)), new XAttribute("y", N(y)),
                new XAttribute("width", N(w)), new XAttribute("height", N(h)), new XAttribute("fill", fill)));
        }
        private static void Dim(XElement root, double x1, double y1, double x2, double y2, string label, bool vertical = false)
        {
            var g = new XElement(Svg + "g", new XAttribute("stroke", "#68777c"), new XAttribute("stroke-width", "2"));
            root.Add(g);
            g.Add(new XElement(Svg + "path", new XAttribute("fill", "none"), new XAttribute("d",
                "M " + N(x1) + " " + N(y1) + " L " + N(x2) + " " + N(y2))));
            foreach (var pt in new[] { new[] { x1, y1 }, new[] { x2, y2 } })
                g.Add(new XElement(Svg + "path", new XAttribute("d", "M " + N(pt[0] - 12) + " " + N(pt[1] + 12) +
                    " l 24 -24")));
            double x = (x1 + x2) / 2 - (vertical ? 15 : 0), y = (y1 + y2) / 2 - (vertical ? 0 : 18);
            var node = Text(root, x, y, label, 30, true);
            if (vertical) node.SetAttributeValue("transform", "rotate(-90 " + N(x) + " " + N(y) + ")");
        }
    }
}
