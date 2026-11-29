using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace VanyaTools.Native
{
    internal sealed class LoftPartitionBead
    {
        public string Id { get; set; }
        public string CellId { get; set; }
        public string HostId { get; set; }
        public string Edge { get; set; }
        public bool Rear { get; set; }
        public bool Vertical { get; set; }
        public bool HostRightOrTopFlange { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Length { get; set; }
        public double Width { get; set; }
        public double DepthCenter { get; set; }
        public Rect Bounds { get { return new Rect(X, Y, Vertical ? Width : Length, Vertical ? Length : Width); } }
    }
    internal sealed class LoftPartitionGlass
    {
        public string Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Thickness { get; set; }
        public double DepthCenter { get; set; }
    }
    internal sealed class LoftFlatLine
    {
        public string Id;
        public Point A, B;
        public string Instruction;
    }
    internal sealed class LoftFlatFeature
    {
        public string Id, Kind, Mate;
        public Geometry Shape;
    }
    internal sealed class LoftFlatPart
    {
        public string Id, Kind, Name, CellId;
        public string MarkCode;
        public double Length, Face, Depth, Thickness;
        public Geometry Base, Geometry;
        public Rect Bounds;
        public string Path;
        public LoftChannelSection Section;
        public readonly List<LoftFlatFeature> Tabs = new List<LoftFlatFeature>();
        public readonly List<LoftFlatFeature> Cuts = new List<LoftFlatFeature>();
        public readonly List<LoftFlatLine> Bends = new List<LoftFlatLine>();
        public Point Mark;
        public Geometry MarkGeometry;
        public string MarkFeature, MarkKind, MarkCoveringPart;
        public double MarkTextHeight, MarkAngle;
        public readonly List<LoftMarkZone> MarkZones = new List<LoftMarkZone>();
        public void Finish()
        {
            Geometry g = Base;
            foreach (var tab in Tabs) g = LoftFlatGeometry.Combine(g, tab.Shape, GeometryCombineMode.Union);
            foreach (var cut in Cuts) g = LoftFlatGeometry.Combine(g, cut.Shape, GeometryCombineMode.Exclude);
            Geometry = g.GetFlattenedPathGeometry(.001, ToleranceType.Absolute);
            Bounds = Geometry.Bounds;
            if (Bounds.IsEmpty || Geometry.GetArea() <= 0) throw new InvalidOperationException("Пустая развёртка: " + Id);
            // No detached material, including islands left by the hook windows.
            var areas = LoftFlatGeometry.Areas(Geometry).Where(a => Math.Abs(a) > .00001).ToArray();
            double outer = areas.OrderByDescending(Math.Abs).First();
            if (areas.Count(a => a * outer > 0) != 1) throw new InvalidOperationException("Развёртка " + Id + ": вырез отделяет островок металла. Измените узел или деление.");
            Geometry.Freeze(); Path = LoftFlatGeometry.Path(Geometry);
        }
    }
    internal sealed class LoftChannelSection
    {
        public double Face, Depth, Thickness, Radius, Allowance, Deduction, Flange, Web, Width, Bend1, Bend2;
        public LoftChannelSection(double face, double depth, LoftPartitionOptions o)
        {
            Face = face; Depth = depth; Thickness = o.SheetThickness; Radius = o.BendRadius;
            double setback = Radius + Thickness;
            Allowance = Math.PI / 2 * (Radius + o.KFactor * Thickness);
            Deduction = 2 * setback - Allowance;
            Flange = Depth - setback; Web = Face - 2 * setback;
            if (Flange <= 0 || Web <= 0) throw new InvalidOperationException("Радиус гиба слишком велик для заданного сечения.");
            Width = 2 * Flange + Web + 2 * Allowance;
            Bend1 = Flange + Allowance / 2; Bend2 = Flange + Web + 1.5 * Allowance;
        }
        public double FlangeAt(double z, bool rightOrTop)
        {
            if (z < Radius + Thickness + .3 || z > Depth - .3)
                throw new InvalidOperationException("Паз попадает в зону гиба или на край полки. Измените глубину, отступ горизонтали или положение стекла.");
            return rightOrTop ? Width - Depth + z : Depth - z;
        }
        public double WebAt(double transverse)
        {
            if (transverse < Radius + Thickness || transverse > Face - Radius - Thickness)
                throw new InvalidOperationException("Шип попадает в радиус гиба лицевой стенки.");
            return Flange + Allowance + transverse - Radius - Thickness;
        }
    }
    internal sealed class LoftFlatConnection
    {
        public string Id, Kind, Source, Target, TabId, SlotId;
        public double Position, Depth, Span, Travel;
        public bool AtEnd, TargetRightOrTop;
        public double TabLevel;
        public double SourceOrigin, SourceSlope = 1;
        public string SourceSurface;
    }
    internal sealed class LoftMountHole
    {
        public string PartId;
        public double Axis, Depth, Diameter;
    }
    internal sealed class LoftPartitionFabrication
    {
        public LoftPartitionModel Model;
        public readonly List<LoftFlatPart> Parts = new List<LoftFlatPart>();
        public readonly List<LoftFlatConnection> Connections = new List<LoftFlatConnection>();
        public readonly List<string> Notes = new List<string>();
        public readonly List<LoftMountHole> MountHoles = new List<LoftMountHole>();
        public readonly List<LoftPartGroup> Groups = new List<LoftPartGroup>();
        private Dictionary<string, LoftFlatPart> _parts;
        private Dictionary<string, LoftPartitionMember> _members;
        private LoftPartitionOptions O { get { return Model.Options; } }

        public static void PopulateBeads(LoftPartitionModel model)
        {
            var o = model.Options;
            Range(o.BeadWidth, 1, 100, "Ширина лицевого штапика"); Range(o.RearBeadWidth, 1, 100, "Ширина заднего упора");
            Range(o.GlassEdgeGap, 0, 10, "Зазор стекла по краю"); Range(o.GasketThickness, 0, 5, "Толщина прокладки");
            Range(o.BeadCornerGap, 0, 5, "Зазор стыка штапиков");
            double z = o.HorizontalOffset + o.HorizontalDepth / 2;
            foreach (var c in model.Cells)
            {
                if (c.Width <= 2 * o.GlassEdgeGap || c.Height <= 2 * o.GlassEdgeGap)
                    throw new InvalidOperationException(c.Id + ": не хватает места для стекла с заданным зазором.");
                model.Glass.Add(new LoftPartitionGlass { Id = c.Id, X = c.X + o.GlassEdgeGap, Y = c.Y + o.GlassEdgeGap,
                    Width = c.Width - 2 * o.GlassEdgeGap, Height = c.Height - 2 * o.GlassEdgeGap,
                    Thickness = o.GlassThickness, DepthCenter = z });
                foreach (bool rear in new[] { false, true })
                {
                    double w = rear ? o.RearBeadWidth : o.BeadWidth, gap = o.BeadCornerGap;
                    if (c.Width <= 2 * w + 2 * gap || c.Height <= 2 * w + 2 * gap)
                        throw new InvalidOperationException(c.Id + ": ячейка мала для заданной ширины штапиков.");
                    double depth = z + (rear ? 1 : -1) * (o.GlassThickness / 2 + o.GasketThickness + o.SheetThickness / 2);
                    foreach (string edge in new[] { "B", "T", "L", "R" })
                    {
                        bool vertical = edge == "L" || edge == "R";
                        model.Beads.Add(new LoftPartitionBead { Id = (rear ? "BR-" : "BF-") + c.Id.Substring(2) + "-" + edge,
                            CellId = c.Id, Rear = rear, Vertical = vertical, Edge = edge, Width = w, DepthCenter = depth,
                            Length = vertical ? c.Height - 2 * w - 2 * gap : c.Width - 2 * gap,
                            X = vertical ? (edge == "L" ? c.X : c.X + c.Width - w) : c.X + gap,
                            Y = vertical ? c.Y + w + gap : (edge == "B" ? c.Y : c.Y + c.Height - w),
                            HostId = edge == "B" ? c.Bottom : edge == "T" ? c.Top : edge == "L" ? c.Left : c.Right,
                            HostRightOrTopFlange = edge == "B" || edge == "L" });
                    }
                }
            }
        }

        public static LoftPartitionFabrication Build(LoftPartitionModel model)
        {
            var f = new LoftPartitionFabrication { Model = model }; var o = model.Options;
            Range(o.BendRadius, .1, 30, "Внутренний радиус гиба"); Range(o.KFactor, .1, .6, "K-фактор");
            Range(o.HorizontalOffset, 0, o.VerticalDepth - o.HorizontalDepth, "Утопление горизонтали");
            Range(o.GlassThickness, 1, 20, "Толщина стекла"); Range(o.SlotClearance, .05, 1, "Полный зазор пазов");
            Range(o.JointTravel, o.SheetThickness + o.SlotClearance + .3, 10, "Ход зацепления вниз");
            Range(o.JointTabWidth, 4, 60, "Ширина шипа рамы"); Range(o.JointPinWidth, 2, o.JointTabWidth - 2, "Ширина ответного язычка");
            Range(o.JointProjection, o.SheetThickness + o.SlotClearance + 1, 30, "Выступ шипа рамы");
            Range(o.BeadTabWidth, 4, 40, "Ширина фиксирующего шипа");
            Range(o.BeadEarWidth, (o.SheetThickness + o.SlotClearance) / 2 + .5, (o.BeadTabWidth - 2) / 2, "Ширина отгибаемого ушка");
            Range(o.BeadProjection, o.SheetThickness + o.SlotClearance + 2, 25, "Выступ фиксаторов штапика");
            Range(o.BeadLocatorWidth, 2, 20, "Ширина центровочного шипа");
            Range(o.BeadLocatorProjection, o.BeadLocatorWidth / 2, 20, "Выступ центровочного шипа");
            Range(o.BeadEndInset, o.BeadTabWidth / 2 + 1, 100, "Отступ фиксаторов от торца");
            if (o.GlassThickness + 2 * o.GasketThickness <= 2 * o.BeadEarWidth + o.SlotClearance)
                throw new InvalidOperationException("Отогнутые ушки лицевого штапика и заднего упора могут встретиться. Уменьшите ушки или увеличьте расстояние между полосами.");
            if (Math.Min(o.BeadWidth, o.RearBeadWidth) <= o.GlassEdgeGap)
                throw new InvalidOperationException("Штапик и задний упор должны перекрывать край стекла: их ширина больше зазора стекла.");
            if (model.Members.Count + model.Beads.Count > 4000) throw new InvalidOperationException("Разделите проект: один комплект поддерживает до 4000 деталей.");
            f._members = model.Members.ToDictionary(m => m.Id);
            foreach (var m in model.Members)
            {
                var section = new LoftChannelSection(m.Vertical ? o.VerticalFace : o.HorizontalFace, m.Depth, o);
                var p = new LoftFlatPart { Id = m.Id, Name = m.Role, Kind = m.Vertical ? "vertical" : "horizontal",
                    Length = m.Length, Face = section.Face, Depth = m.Depth, Thickness = o.SheetThickness, Section = section,
                    Base = LoftFlatGeometry.Rect(0, 0, m.Length, section.Width), Mark = new Point(m.Length / 2, section.Width / 2) };
                p.Bends.Add(new LoftFlatLine { Id = m.Id + "-bend-1", A = new Point(0, section.Bend1), B = new Point(m.Length, section.Bend1), Instruction = "90° · полка назад" });
                p.Bends.Add(new LoftFlatLine { Id = m.Id + "-bend-2", A = new Point(0, section.Bend2), B = new Point(m.Length, section.Bend2), Instruction = "90° · полка назад" });
                f.Parts.Add(p);
            }
            f._parts = f.Parts.ToDictionary(p => p.Id);
            foreach (var m in model.Members.Where(m => !m.Vertical))
            { f.FrameEnd(m, false, m.StartSupport); f.FrameEnd(m, true, m.EndSupport); }
            foreach (var m in model.Members.Where(m => m.Vertical && m.StartSupport != null)) f.ShortPost(m);
            foreach (var b in model.Beads) f.Bead(b);
            f.AddMountHoles();
            foreach (var p in f.Parts) p.Finish();
            f.CheckCutConflicts();
            LoftPartCatalog.Assign(f);
            LoftPartitionMarking.Assign(f);
            f.Notes.Add("Рама: вставить горизонтали в приподнятом положении и опустить на " + LoftPartitionModel.F(o.JointTravel) + " мм.");
            f.Notes.Add(o.PerimeterWallFacing ? "Периметр открыт к основанию: боковые стойки к стенам, нижние профили к полу, верхние к потолку. Внутренние швеллеры открыты назад. Зацепы крайних профилей учитывают этот поворот." : "Швеллеры открыты назад (режим совместимости с прежней моделью).");
            f.Notes.Add("Короткие стойки над дверью входят прямыми установочными шипами в перемычку и удерживаются собранным верхним поясом; их шипы не загибать.");
            f.Notes.Add("BF — лицевой штапик; BR — узкий задний упор. Вначале установить задние упоры, затем прокладки и стекло, затем лицевые штапики. Центральный шип не гнуть; крайние ушки отогнуть в стороны.");
            f.Notes.Add("Углы штапиков встык: горизонтальные полосы полной длины ячейки с зазором по торцам, вертикальные укорочены на две ширины полосы и зазоры.");
            f.Notes.Add("Стартовые радиус, K-фактор и зазоры требуют пробы на выбранном листе и гибочном станке. Лазерный керф компенсируется в CAM, а не повторно в этих контурах.");
            f.Notes.Add("Сначала согнуть профили. Раму собирать до окончательного крепления стоек: надвигать стойки на торцы горизонталей в приподнятом положении, затем опускать горизонтали до зацепления. Прямые шипы коротких стоек установить до закрытия верхнего пояса.");
            f.Notes.Add("Зазор под стеклом обеспечивается опорными прокладками; металлические шипы не должны служить опорой кромки стекла. Прокладки и крепления к помещению не вырезаются из этих развёрток.");
            return f;
        }

        private void FrameEnd(LoftPartitionMember beam, bool end, string supportId)
        {
            if (supportId == null || supportId.StartsWith("WALL-", StringComparison.Ordinal)) return;
            var post = _members[supportId]; var a = _parts[beam.Id]; var b = _parts[post.Id];
            if (!post.Vertical) throw new InvalidOperationException("Горизонталь должна входить в боковую полку стойки: " + beam.Id);
            double t = O.SheetThickness, c = O.SlotClearance, w = O.JointTabWidth, p = O.JointProjection;
            bool rightFlange = !end;
            string root = "J-" + beam.Id + (end ? "-E" : "-S");
            foreach (var surface in Surfaces(beam, a.Section))
            {
                if (w + 1 > surface.Max - surface.Min) throw new InvalidOperationException(beam.Id + ": шип не помещается на прямом участке профиля.");
                double center = (surface.Min + surface.Max) / 2;
                double vs = surface.Origin + surface.Slope * center;
                string id = root + "-" + surface.Name;
                var tab = EndRect(a, end, 0, p, vs - w / 2, w);
                LoftFlatConnection joint;
                if (!surface.Horizontal)
                {
                    double low = center - w / 2, z = surface.Level;
                    double notch1 = surface.Origin + surface.Slope * low;
                    double notch2 = surface.Origin + surface.Slope * (low + O.JointTravel);
                    var notch = EndRect(a, end, -c / 2, t + c, Math.Min(notch1, notch2), O.JointTravel);
                    double v = ReceiverV(post, b.Section, z, rightFlange);
                    ReceiverV(post, b.Section, z - (t + c) / 2, rightFlange);
                    ReceiverV(post, b.Section, z + (t + c) / 2, rightFlange);
                    var slot = LoftFlatGeometry.Rect(beam.Y + low + O.JointTravel - post.Y - c / 2, v - (t + c) / 2, w + c, t + c);
                    joint = Connect(a, b, id, "frame-web", tab, slot, beam.Y - post.Y, z, w, end, rightFlange, low);
                    a.Cuts.Add(new LoftFlatFeature { Id = id + "-notch", Kind = "hook-notch", Shape = notch });
                }
                else
                {
                    double level = surface.Level, z = center;
                    if (beam.Y + level - post.Y < c / 2 + .5) continue;
                    var window = EndRect(a, end, -c / 2, t + c, vs - (O.JointPinWidth + c) / 2, O.JointPinWidth + c);
                    double v = ReceiverV(post, b.Section, z, rightFlange);
                    ReceiverV(post, b.Section, z - (w + c) / 2, rightFlange);
                    ReceiverV(post, b.Section, z + (w + c) / 2, rightFlange);
                    var opening = LoftFlatGeometry.Rect(beam.Y + level - post.Y - c / 2, v - (w + c) / 2, t + O.JointTravel + c, w + c);
                    var tongue = LoftFlatGeometry.Rect(beam.Y + level - post.Y - c / 2, v - O.JointPinWidth / 2, t + c, O.JointPinWidth);
                    joint = Connect(a, b, id, "frame-flange", tab, LoftFlatGeometry.Combine(opening, tongue, GeometryCombineMode.Exclude), beam.Y - post.Y, z, w, end, rightFlange, level);
                    a.Cuts.Add(new LoftFlatFeature { Id = id + "-window", Kind = "hook-window", Shape = window });
                }
                joint.SourceOrigin = surface.Origin; joint.SourceSlope = surface.Slope; joint.SourceSurface = surface.Name;
            }
        }
        private sealed class Surface
        {
            public string Name; public bool Horizontal; public double Min, Max, Level, Origin, Slope;
        }
        private IEnumerable<Surface> Surfaces(LoftPartitionMember beam, LoftChannelSection s)
        {
            double t = O.SheetThickness, r = s.Radius + t, z0 = O.HorizontalOffset;
            if (beam.Orientation == "rear")
            {
                yield return new Surface { Name = "W", Min = r, Max = s.Face - r, Level = z0 + t / 2, Origin = s.Flange + s.Allowance - r, Slope = 1 };
                yield return new Surface { Name = "B", Horizontal = true, Min = z0 + r, Max = z0 + s.Depth, Level = 0, Origin = s.Depth + z0, Slope = -1 };
                yield return new Surface { Name = "T", Horizontal = true, Min = z0 + r, Max = z0 + s.Depth, Level = s.Face - t, Origin = s.Width - s.Depth - z0, Slope = 1 };
            }
            else if (beam.Orientation == "wall-bottom")
            {
                yield return new Surface { Name = "W", Horizontal = true, Min = z0 + r, Max = z0 + s.Face - r, Level = s.Depth - t, Origin = s.Flange + s.Allowance - r - z0, Slope = 1 };
                yield return new Surface { Name = "B", Min = 0, Max = s.Depth - r, Level = z0 + t / 2, Origin = 0, Slope = 1 };
                yield return new Surface { Name = "T", Min = 0, Max = s.Depth - r, Level = z0 + s.Face - t / 2, Origin = s.Width, Slope = -1 };
            }
            else
            {
                yield return new Surface { Name = "W", Horizontal = true, Min = z0 + r, Max = z0 + s.Face - r, Level = 0, Origin = s.Flange + s.Allowance + s.Face + z0 - r, Slope = -1 };
                yield return new Surface { Name = "B", Min = r, Max = s.Depth, Level = z0 + t / 2, Origin = s.Width - s.Depth, Slope = 1 };
                yield return new Surface { Name = "T", Min = r, Max = s.Depth, Level = z0 + s.Face - t / 2, Origin = s.Depth, Slope = -1 };
            }
        }
        public double ReceiverV(LoftPartitionMember member, LoftChannelSection section, double z, bool rightOrTop)
        {
            double local = z - (member.Vertical ? 0 : O.HorizontalOffset);
            if (member.Orientation == "rear") return section.FlangeAt(local, rightOrTop);
            if (local < section.Radius + section.Thickness + .3 || local > section.Face - section.Radius - section.Thickness - .3)
                throw new InvalidOperationException(member.Id + ": отверстие попадает в радиус стенки периметра.");
            bool reverse = member.Orientation == "wall-right" || member.Orientation == "wall-top";
            return section.WebAt(reverse ? section.Face - local : local);
        }
        private static Geometry EndRect(LoftFlatPart part, bool end, double projection, double length, double v, double width)
        {
            return LoftFlatGeometry.Rect(end ? part.Length + projection : -projection - length, v, length, width);
        }
        private LoftFlatConnection Connect(LoftFlatPart source, LoftFlatPart target, string id, string kind, Geometry tab, Geometry slot,
            double position, double depth, double span, bool end, bool targetFlange, double tabLevel = 0)
        {
            string tabId = id + "-tab", slotId = id + "-slot";
            source.Tabs.Add(new LoftFlatFeature { Id = tabId, Kind = kind, Mate = slotId, Shape = tab });
            target.Cuts.Add(new LoftFlatFeature { Id = slotId, Kind = kind, Mate = tabId, Shape = slot });
            var result = new LoftFlatConnection { Id = id, Kind = kind, Source = source.Id, Target = target.Id,
                TabId = tabId, SlotId = slotId, Position = position, Depth = depth, Span = span,
                Travel = kind.StartsWith("frame-", StringComparison.Ordinal) ? O.JointTravel : 0,
                AtEnd = end, TargetRightOrTop = targetFlange, TabLevel = tabLevel };
            Connections.Add(result); return result;
        }
        private void ShortPost(LoftPartitionMember post)
        {
            var host = _members[post.StartSupport]; var a = _parts[post.Id]; var b = _parts[host.Id];
            if (host.Vertical) throw new InvalidOperationException("Опора короткой стойки должна быть горизонтальной.");
            double t = O.SheetThickness, c = O.SlotClearance;
            double z = O.HorizontalOffset + (O.BendRadius + t + host.Depth) / 2;
            double w = Math.Min(O.JointTabWidth, b.Section.Flange - 1), projection = O.BeadLocatorProjection;
            bool wall = post.Orientation != "rear";
            foreach (bool right in wall ? new[] { true } : new[] { false, true })
            {
                double cross = ReceiverV(post, a.Section, z, right);
                double axis = post.X + (wall ? (post.Orientation == "wall-left" ? post.Width - t / 2 : t / 2) : (right ? post.Width - t / 2 : t / 2)) - host.X;
                double targetV = ReceiverV(host, b.Section, z, true);
                var joint = Connect(a, b, "JP-" + post.Id + (wall ? "-W" : right ? "-R" : "-L"), "post-locator",
                    LoftFlatGeometry.Rect(-projection, cross - w / 2, projection, w),
                    LoftFlatGeometry.Rect(axis - (t + c) / 2, targetV - (w + c) / 2, t + c, w + c),
                    axis, z, w, false, true);
                joint.SourceSurface = wall ? "W" : right ? "R" : "L";
            }
        }
        private void Bead(LoftPartitionBead bead)
        {
            var host = _members[bead.HostId]; var target = _parts[host.Id];
            double t = O.SheetThickness, c = O.SlotClearance, w = O.BeadTabWidth, ear = O.BeadEarWidth;
            double minimum = 2 * O.BeadEndInset + w + O.BeadLocatorWidth + 2;
            if (bead.Length < minimum) throw new InvalidOperationException(bead.Id + ": мало длины для трёх шипов. Уменьшите отступ фиксаторов или деление на ячейки.");
            var part = new LoftFlatPart { Id = bead.Id, Kind = bead.Rear ? "rear-stop" : "front-bead",
                Name = (bead.Rear ? "Задний упор " : "Лицевой штапик ") + bead.CellId + " " + bead.Edge,
                CellId = bead.CellId, Length = bead.Length, Face = bead.Width, Thickness = t,
                Base = LoftFlatGeometry.Rect(0, 0, bead.Length, bead.Width), Mark = new Point(bead.Length / 2, bead.Width / 2) };
            Parts.Add(part);
            double slotV = ReceiverV(host, target.Section, bead.DepthCenter, bead.HostRightOrTopFlange);
            // Require the entire kerf-independent opening on the straight flange.
            ReceiverV(host, target.Section, bead.DepthCenter - (t + c) / 2, bead.HostRightOrTopFlange);
            ReceiverV(host, target.Section, bead.DepthCenter + (t + c) / 2, bead.HostRightOrTopFlange);
            for (int i = 0; i < 3; i++)
            {
                bool locator = i == 1;
                double u = locator ? bead.Length / 2 : i == 0 ? O.BeadEndInset : bead.Length - O.BeadEndInset;
                double width = locator ? O.BeadLocatorWidth : w;
                double projection = locator ? O.BeadLocatorProjection : O.BeadProjection;
                Geometry shape = locator ? LoftFlatGeometry.RoundTab(u, width, projection) : LoftFlatGeometry.Rect(u - w / 2, -projection, w, projection);
                if (!locator)
                {
                    // Free the roots of the two ears below the receiving wall.
                    part.Cuts.Add(new LoftFlatFeature { Id = bead.Id + "-" + i + "-relief-L", Kind = "ear-relief",
                        Shape = LoftFlatGeometry.Rect(u - w / 2, -t - c, ear, t + c + .01) });
                    part.Cuts.Add(new LoftFlatFeature { Id = bead.Id + "-" + i + "-relief-R", Kind = "ear-relief",
                        Shape = LoftFlatGeometry.Rect(u + w / 2 - ear, -t - c, ear, t + c + .01) });
                    foreach (int side in new[] { -1, 1 })
                        part.Bends.Add(new LoftFlatLine { Id = bead.Id + "-" + i + "-ear-" + side,
                            A = new Point(u + side * (w / 2 - ear), -projection),
                            B = new Point(u + side * (w / 2 - ear), -t - c), Instruction = "Отогнуть ушко после установки · центральный шип не гнуть" });
                }
                double position = (bead.Vertical ? bead.Y - host.Y : bead.X - host.X) + u;
                string id = bead.Id + (locator ? "-C" : i == 0 ? "-S" : "-E");
                Connect(part, target, id, locator ? "bead-locator" : "bead-fixer", shape,
                    LoftFlatGeometry.Rect(position - (width + c) / 2, slotV - (t + c) / 2, width + c, t + c),
                    position, bead.DepthCenter, width, false, bead.HostRightOrTopFlange);
            }
        }
        private void CheckCutConflicts()
        {
            foreach (var p in Parts)
            {
                var slots = p.Cuts.Where(c => c.Mate != null).ToArray();
                for (int i = 0; i < slots.Length; i++) for (int j = i + 1; j < slots.Length; j++)
                {
                    if (!slots[i].Shape.Bounds.IntersectsWith(slots[j].Shape.Bounds)) continue;
                    if (LoftFlatGeometry.Combine(slots[i].Shape, slots[j].Shape, GeometryCombineMode.Intersect).GetArea() > .0001)
                        throw new InvalidOperationException(p.Id + ": пересекаются ответные пазы " + slots[i].Id + " и " + slots[j].Id + ". Измените отступ шипов, ячейки или положение стекла.");
                }
            }
        }
        private void AddMountHoles()
        {
            Range(O.MountHoleDiameter, 2, 20, "Диаметр крепёжного отверстия");
            Range(O.MountHolePitch, 50, 1500, "Шаг крепёжных отверстий");
            Range(O.MountHoleEndInset, 10, 300, "Отступ крепежа от торца");
            foreach (var member in Model.Members.Where(m => m.Orientation != "rear"))
            {
                var p = _parts[member.Id]; double r = O.MountHoleDiameter / 2;
                if (O.MountHoleDiameter + 1 > p.Section.Web) throw new InvalidOperationException(member.Id + ": крепёжное отверстие не помещается в прямую стенку.");
                double depth = (member.Vertical ? 0 : O.HorizontalOffset) + p.Section.Face / 2;
                double v = ReceiverV(member, p.Section, depth, true);
                double inset = Math.Max(r + 2, Math.Min(O.MountHoleEndInset, member.Length / 4));
                int spans = Math.Max(1, (int)Math.Ceiling((member.Length - 2 * inset) / O.MountHolePitch));
                for (int i = 0; i <= spans; i++)
                {
                    double nominal = inset + i * (member.Length - 2 * inset) / spans;
                    Geometry hole = null; double chosen = 0;
                    for (int attempt = 0; attempt <= 30; attempt++)
                    {
                        double shift = attempt == 0 ? 0 : ((attempt + 1) / 2) * 5 * (attempt % 2 == 1 ? 1 : -1);
                        double axis = nominal + shift;
                        if (axis < r + 5 || axis > member.Length - r - 5) continue;
                        var reserve = new EllipseGeometry(new Point(axis, v), r + 1, r + 1);
                        if (p.Cuts.Any(c => c.Shape.Bounds.IntersectsWith(reserve.Bounds) && LoftFlatGeometry.Combine(c.Shape, reserve, GeometryCombineMode.Intersect).GetArea() > .0001)) continue;
                        // Moving a hole must not increase a mounting interval beyond the requested pitch.
                        var previous = MountHoles.LastOrDefault(h => h.PartId == member.Id);
                        if (previous != null && (axis <= previous.Axis || axis - previous.Axis > O.MountHolePitch + .001)) continue;
                        hole = new EllipseGeometry(new Point(axis, v), r, r); chosen = axis; break;
                    }
                    if (hole == null) throw new InvalidOperationException(member.Id + ": нет свободного места для крепежа без пересечения пазов. Уменьшите шаг или отступ крепежа.");
                    p.Cuts.Add(new LoftFlatFeature { Id = member.Id + "-M" + (i + 1), Kind = "mount-hole", Shape = hole });
                    MountHoles.Add(new LoftMountHole { PartId = member.Id, Axis = chosen, Depth = depth, Diameter = O.MountHoleDiameter });
                }
            }
        }
        private static void Range(double n, double min, double max, string title)
        {
            if (Double.IsNaN(n) || Double.IsInfinity(n) || n < min || n > max)
                throw new InvalidOperationException(title + ": от " + LoftPartitionModel.F(min) + " до " + LoftPartitionModel.F(max) + ".");
        }
    }
    internal static class LoftFlatGeometry
    {
        public static Geometry Rect(double x, double y, double width, double height)
        {
            if (width <= 0 || height <= 0) throw new InvalidOperationException("Отрицательный размер элемента развёртки.");
            return new RectangleGeometry(new Rect(x, y, width, height));
        }
        public static Geometry RoundTab(double u, double width, double projection)
        {
            double r = width / 2;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(u - r, 0), true, true);
                c.LineTo(new Point(u - r, -projection + r), true, false);
                c.ArcTo(new Point(u + r, -projection + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                c.LineTo(new Point(u + r, 0), true, false);
            }
            return g;
        }
        public static Geometry Combine(Geometry a, Geometry b, GeometryCombineMode mode)
        {
            const double s = 100;
            var ga = new GeometryGroup { Transform = new ScaleTransform(s, s) }; ga.Children.Add(a);
            var gb = new GeometryGroup { Transform = new ScaleTransform(s, s) }; gb.Children.Add(b);
            var result = Geometry.Combine(ga, gb, mode, null, .01, ToleranceType.Absolute);
            result.Transform = new ScaleTransform(1 / s, 1 / s);
            return result.GetFlattenedPathGeometry(.001, ToleranceType.Absolute);
        }
        public static IEnumerable<double> Areas(Geometry g)
        {
            foreach (var f in g.GetFlattenedPathGeometry(.001, ToleranceType.Absolute).Figures)
            {
                var pts = new List<Point> { f.StartPoint };
                foreach (var seg in f.Segments)
                {
                    if (seg is LineSegment line) pts.Add(line.Point);
                    else if (seg is PolyLineSegment poly) pts.AddRange(poly.Points);
                }
                double sum = 0;
                for (int i = 0; i < pts.Count; i++) { var q = pts[(i + 1) % pts.Count]; sum += pts[i].X * q.Y - q.X * pts[i].Y; }
                yield return sum / 2;
            }
        }
        public static double Length(Geometry g)
        {
            double length = 0;
            foreach (var fig in g.GetFlattenedPathGeometry(.001, ToleranceType.Absolute).Figures)
            {
                var current = fig.StartPoint;
                foreach (var segment in fig.Segments)
                {
                    if (segment is LineSegment line) { length += (line.Point - current).Length; current = line.Point; }
                    else if (segment is PolyLineSegment poly) foreach (var point in poly.Points)
                    { length += (point - current).Length; current = point; }
                }
                if (fig.IsClosed) length += (fig.StartPoint - current).Length;
            }
            return length;
        }
        public static string Path(Geometry g)
        {
            var b = new StringBuilder();
            foreach (var f in g.GetFlattenedPathGeometry(.001, ToleranceType.Absolute).Figures)
            {
                b.Append("M ").Append(N(f.StartPoint.X)).Append(' ').Append(N(f.StartPoint.Y));
                foreach (var seg in f.Segments)
                {
                    if (seg is LineSegment line) b.Append(" L ").Append(N(line.Point.X)).Append(' ').Append(N(line.Point.Y));
                    else if (seg is PolyLineSegment poly) foreach (var pt in poly.Points) b.Append(" L ").Append(N(pt.X)).Append(' ').Append(N(pt.Y));
                }
                if (f.IsClosed) b.Append(" Z ");
            }
            return b.ToString();
        }
        private static string N(double n) { return n.ToString("0.####", CultureInfo.InvariantCulture); }
    }
}
