using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace VanyaTools.Native
{
    internal sealed class LoftPartitionOptions
    {
        public double Width { get; set; } = 3000;
        public double Height { get; set; } = 2500;
        public double SheetThickness { get; set; } = 2;
        public double VerticalFace { get; set; } = 40;
        public double VerticalDepth { get; set; } = 40;
        public double HorizontalFace { get; set; } = 30;
        public double HorizontalDepth { get; set; } = 30;
        public double GlassThickness { get; set; } = 4;
        public double BendRadius { get; set; } = 2;
        public double KFactor { get; set; } = 0.4;
        public double HorizontalOffset { get; set; } = 5;
        public bool PerimeterWallFacing { get; set; } = true;
        public bool LeftWallFacing { get; set; } = true;
        public double SlotClearance { get; set; } = 0.2;
        public double JointTravel { get; set; } = 3.5;
        public double JointTabWidth { get; set; } = 18;
        public double JointPinWidth { get; set; } = 8;
        public double JointProjection { get; set; } = 8;
        public double BeadWidth { get; set; } = 5;
        public double RearBeadWidth { get; set; } = 5;
        public double BeadTabWidth { get; set; } = 12;
        public double BeadEarWidth { get; set; } = 2.3;
        public double BeadProjection { get; set; } = 8;
        public double BeadLocatorWidth { get; set; } = 6;
        public double BeadLocatorProjection { get; set; } = 5;
        public double BeadEndInset { get; set; } = 20;
        public double BeadCornerGap { get; set; } = 0.5;
        public double GlassEdgeGap { get; set; } = 2;
        public double GasketThickness { get; set; } = 1;
        public double MountHoleDiameter { get; set; } = 8;
        public double MountHolePitch { get; set; } = 500;
        public double MountHoleEndInset { get; set; } = 80;
        public double NestSheetWidth { get; set; } = 1500;
        public double NestSheetHeight { get; set; } = 3000;
        public double NestGap { get; set; } = 2;
        public double NestMargin { get; set; } = 10;
        public double MarkHeight { get; set; } = 2.5;
        public double MarkPostHeight { get; set; } = 6;
        public double MarkEdgeInset { get; set; } = .35;
        public bool DoorEnabled { get; set; } = true;
        public bool AlignTopRowWithDoor { get; set; }
        public double DoorWidth { get; set; } = 800;
        public double DoorHeight { get; set; } = 2000;
        // External left edge -> LEFT CLEAR EDGE of the opening, not jamb centre.
        public double DoorX { get; set; } = 0;
        public int LeftColumns { get; set; } = 2;
        public int RightColumns { get; set; } = 2;
        public int TopColumns { get; set; } = 2;
        public int TotalColumns { get; set; } = 6;
        public double RequestedDoorWidth { get; set; } = 800;
        public bool AutoTopColumns { get; set; } = true;
        public bool FitDoorToColumns { get; set; } = true;
        public int Rows { get; set; } = 4;
        public int TopRows { get; set; } = 1;
        public string LeftWidths { get; set; } = "";
        public string RightWidths { get; set; } = "";
        public string TopWidths { get; set; } = "";
        public string RowHeights { get; set; } = "";
        public string TopHeights { get; set; } = "";
        public LoftPartitionOptions Copy() { return (LoftPartitionOptions)MemberwiseClone(); }
    }

    internal sealed class LoftPartitionMember
    {
        public string Id { get; set; }
        public string Role { get; set; }
        public bool Vertical { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Depth { get; set; }
        public string StartSupport { get; set; }
        public string EndSupport { get; set; }
        public string Orientation { get; set; } = "rear";
        public double Length { get { return Vertical ? Height : Width; } }
        public Rect Bounds { get { return new Rect(X, Y, Width, Height); } }
    }

    internal sealed class LoftPartitionCell
    {
        public string Id { get; set; }
        public string Zone { get; set; }
        public int Column { get; set; }
        public int Row { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public string Left { get; set; }
        public string Right { get; set; }
        public string Bottom { get; set; }
        public string Top { get; set; }
        public Rect Bounds { get { return new Rect(X, Y, Width, Height); } }
    }

    internal sealed class LoftPartitionWallSupport
    {
        public string Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get { return 0; } }
        public double Height { get; set; }
    }

    // Frame coordinates describe assembly envelopes; fabrication derives tabs,
    // mating slots and bend compensation without changing the clear apertures.
    internal sealed class LoftPartitionModel
    {
        private const double Eps = 0.00001;
        public LoftPartitionOptions Options { get; private set; }
        public List<LoftPartitionMember> Members { get; } = new List<LoftPartitionMember>();
        public List<LoftPartitionCell> Cells { get; } = new List<LoftPartitionCell>();
        public List<LoftPartitionBead> Beads { get; } = new List<LoftPartitionBead>();
        public List<LoftPartitionGlass> Glass { get; } = new List<LoftPartitionGlass>();
        // Wall connections are explicit supports, never fabricated metal parts.
        public List<LoftPartitionWallSupport> WallSupports { get; } = new List<LoftPartitionWallSupport>();
        public Rect Door { get; private set; } = Rect.Empty;

        public static LoftPartitionModel Build(LoftPartitionOptions input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (!input.AutoTopColumns) return BuildCore(input);
            var o = input.Copy(); o.AutoTopColumns = o.FitDoorToColumns = false;
            if (o.TotalColumns < 1 || o.TotalColumns > 20) throw new InvalidOperationException("Всего столбцов: целое число от 1 до 20.");
            double outer = o.PerimeterWallFacing ? o.VerticalDepth : o.VerticalFace;
            double leftOuter = o.PerimeterWallFacing && o.LeftWallFacing ? o.VerticalDepth : o.VerticalFace;
            double common = (o.Width - leftOuter - outer - (o.TotalColumns - 1) * o.VerticalFace) / o.TotalColumns;
            if (Double.IsNaN(common) || Double.IsInfinity(common) || common < 1) throw new InvalidOperationException("Недостаточно места для выбранного числа общих столбцов.");
            if (!o.DoorEnabled) { o.LeftColumns = o.TotalColumns; var full = BuildCore(o); full.Options.AutoTopColumns = true; full.Options.FitDoorToColumns = input.FitDoorToColumns; return full; }
            Range(o.DoorWidth, 1, o.Width, "Ширина дверного проёма");
            Range(o.RequestedDoorWidth, 1, o.Width, "Желаемая ширина проёма");
            Range(o.DoorX, 0, o.Width - o.DoorWidth, "Положение дверного проёма");
            bool wallLeft = Math.Abs(o.DoorX) < Eps, wallRight = Math.Abs(o.DoorX + o.DoorWidth - o.Width) < Eps;
            double border = (wallLeft ? leftOuter : 0) + (wallRight ? outer : 0), pitch = common + o.VerticalFace;
            double desired = input.FitDoorToColumns ? o.RequestedDoorWidth : o.DoorWidth;
            o.TopColumns = Math.Max(1, Math.Min(o.TotalColumns, (int)Math.Round((desired - border + o.VerticalFace) / pitch, MidpointRounding.AwayFromZero)));
            int minLeft = !input.FitDoorToColumns && o.DoorX > leftOuter + Eps ? 1 : 0;
            int minRight = !input.FitDoorToColumns && o.DoorX + o.DoorWidth < o.Width - outer - Eps ? 1 : 0;
            if (o.TotalColumns <= minLeft + minRight) throw new InvalidOperationException("Добавьте общие столбцы: нужны ячейки слева, справа и над дверью.");
            o.TopColumns = Math.Min(o.TopColumns, o.TotalColumns - minLeft - minRight);
            int remaining = o.TotalColumns - o.TopColumns;
            double doorSpan = o.TopColumns * common + (o.TopColumns - 1) * o.VerticalFace + border;
            int leftCount = wallLeft ? 0 : wallRight ? remaining : (int)Math.Round((o.DoorX + o.DoorWidth / 2 - doorSpan / 2 - leftOuter) / pitch, MidpointRounding.AwayFromZero);
            leftCount = Math.Max(minLeft, Math.Min(remaining - minRight, leftCount));
            o.LeftColumns = Math.Max(1, leftCount); o.RightColumns = Math.Max(1, remaining - leftCount); o.TopWidths = "";
            if (input.FitDoorToColumns)
            {
                if (!String.IsNullOrWhiteSpace(o.LeftWidths) || !String.IsNullOrWhiteSpace(o.RightWidths))
                    throw new InvalidOperationException("Для подгонки проёма очистите списки ширин слева/справа или снимите галочку «Выровнять проём по сетке».");
                o.DoorWidth = doorSpan;
                o.DoorX = wallLeft ? 0 : wallRight ? o.Width - doorSpan : leftOuter + leftCount * pitch;
            }
            var matched = BuildCore(o);
            matched.Options.AutoTopColumns = true; matched.Options.FitDoorToColumns = input.FitDoorToColumns;
            return matched;
        }

        private static LoftPartitionModel BuildCore(LoftPartitionOptions input)
        {
            var p = new LoftPartitionModel { Options = input.Copy() };
            var o = p.Options;
            Range(o.Width, 300, 20000, "Ширина перегородки");
            Range(o.Height, 300, 10000, "Высота перегородки");
            Range(o.SheetThickness, 0.1, 20, "Толщина листа");
            Range(o.VerticalFace, 2 * o.SheetThickness + 0.001, o.Width / 3, "Лицевая ширина вертикали");
            Range(o.HorizontalFace, 2 * o.SheetThickness + 0.001, o.Height / 3, "Лицевая ширина горизонтали");
            Range(o.VerticalDepth, o.SheetThickness + 0.001, Math.Min(500, o.Width / 3), "Глубина вертикали");
            Range(o.HorizontalDepth, o.SheetThickness + 0.001, Math.Min(500, o.Height / 3), "Глубина горизонтали");
            Range(o.GlassThickness, 0, 50, "Толщина стекла");
            double v = o.VerticalFace, h = o.HorizontalFace, outerV = o.PerimeterWallFacing ? o.VerticalDepth : o.VerticalFace;
            double leftV = o.PerimeterWallFacing && o.LeftWallFacing ? o.VerticalDepth : o.VerticalFace;
            bool wallLeft = false, wallRight = false;
            if (o.DoorEnabled)
            {
                Range(o.DoorWidth, 1, o.Width, "Ширина чистого дверного проёма");
                Range(o.DoorHeight, 1, o.Height - 2 * h - 1, "Высота чистого проёма (оставьте ячейку над дверью)");
                Range(o.DoorX, 0, o.Width - o.DoorWidth, "Отступ до левого края чистого проёма");
                if (Math.Abs(o.DoorX) < Eps) o.DoorX = 0;
                if (Math.Abs(o.DoorX + o.DoorWidth - o.Width) < Eps) o.DoorX = o.Width - o.DoorWidth;
                wallLeft = o.DoorX == 0;
                wallRight = Math.Abs(o.DoorX + o.DoorWidth - o.Width) < Eps;
                if (wallLeft && !o.LeftWallFacing) throw new InvalidOperationException("У свободного левого края дверному проёму нужна отдельная стойка: задайте отступ.");
                p.Door = new Rect(o.DoorX, 0, o.DoorWidth, o.DoorHeight);
            }
            // At a wall, retain the outside post only ABOVE the door header.
            // The clear door opening itself starts at x=0 or ends at x=Width.
            double leftBottom = wallLeft ? o.DoorHeight + h : 0;
            double rightBottom = wallRight ? o.DoorHeight + h : 0;
            var left = p.Add("V-L", wallLeft ? "Левая стойка над дверью" : "Левая крайняя стойка",
                true, 0, leftBottom, leftV, o.Height - leftBottom);
            var right = p.Add("V-R", wallRight ? "Правая стойка над дверью" : "Правая крайняя стойка",
                true, o.Width - outerV, rightBottom, outerV, o.Height - rightBottom);
            if (!o.DoorEnabled)
            {
                p.Zone("M", left, right, 0, o.Height, o.LeftColumns, o.Rows,
                    o.LeftWidths, o.RowHeights, null);
                p.Complete(); return p;
            }
            var dl = wallLeft || Math.Abs(o.DoorX - leftV) < Eps ? left :
                p.Add("V-DL", "Левая дверная стойка", true, o.DoorX - v, 0, v, o.Height);
            var dr = wallRight || Math.Abs(o.DoorX + o.DoorWidth - (o.Width - outerV)) < Eps ? right :
                p.Add("V-DR", "Правая дверная стойка", true, o.DoorX + o.DoorWidth, 0, v, o.Height);
            if (wallLeft) p.WallSupports.Add(new LoftPartitionWallSupport { Id = "WALL-L", X = 0, Height = o.Height });
            if (wallRight) p.WallSupports.Add(new LoftPartitionWallSupport { Id = "WALL-R", X = o.Width, Height = o.Height });
            double? alignedTop = o.AlignTopRowWithDoor ? (double?)Divide(o.Height - o.DoorHeight - h - (o.PerimeterWallFacing ? o.HorizontalDepth : h),
                h, o.TopRows, o.TopHeights, "Высоты ячеек T").Last() : null;
            if (dl != left)
                p.Zone("L", left, dl, 0, o.Height, o.LeftColumns, o.Rows, o.LeftWidths, o.RowHeights, null, alignedTop);
            if (dr != right)
                p.Zone("R", dr, right, 0, o.Height, o.RightColumns, o.Rows, o.RightWidths, o.RowHeights, null, alignedTop);
            var header = p.Add("H-D", "Перемычка дверного проёма", false,
                o.DoorX, o.DoorHeight, o.DoorWidth, h, wallLeft ? "WALL-L" : dl.Id, wallRight ? "WALL-R" : dr.Id);
            if (wallLeft) left.StartSupport = header.Id;
            if (wallRight) right.StartSupport = header.Id;
            p.Zone("T", dl, dr, o.DoorHeight + h, o.Height,
                o.TopColumns, o.TopRows, o.TopWidths, o.TopHeights, header);
            p.Complete(); return p;
        }

        private void Complete()
        {
            foreach (var m in Members)
            {
                if (!Options.PerimeterWallFacing) continue;
                if (m.Id == "V-L" && Options.LeftWallFacing) m.Orientation = "wall-left";
                else if (m.Id == "V-R") m.Orientation = "wall-right";
                else if (!m.Vertical && Math.Abs(m.Y) < Eps) m.Orientation = "wall-bottom";
                else if (!m.Vertical && Math.Abs(m.Y + m.Height - Options.Height) < Eps) m.Orientation = "wall-top";
            }
            LoftPartitionFabrication.PopulateBeads(this);
        }

        private LoftPartitionMember Add(string id, string role, bool vertical,
            double x, double y, double width, double height, string start = null, string end = null)
        {
            var m = new LoftPartitionMember { Id = id, Role = role, Vertical = vertical,
                X = x, Y = y, Width = width, Height = height,
                Depth = vertical ? Options.VerticalDepth : Options.HorizontalDepth,
                StartSupport = start, EndSupport = end };
            Members.Add(m); return m;
        }

        private void Zone(string zone, LoftPartitionMember left, LoftPartitionMember right,
            double bottom, double top, int columns, int rows, string widthsText, string heightsText,
            LoftPartitionMember existingBottom, double? alignedTop = null)
        {
            double v = Options.VerticalFace, h = Options.HorizontalFace;
            double x0 = left.X + left.Width, x1 = right.X;
            // The top transom stands ON the continuous door header. Its bottom
            // rail is shared, never split into loose pieces by short mullions.
            double outerH = Options.PerimeterWallFacing ? Options.HorizontalDepth : h;
            double y0 = existingBottom == null ? bottom + outerH : bottom;
            double y1 = top - outerH;
            var widths = Divide(x1 - x0, v, columns, widthsText, "Ширины ячеек " + zone);
            double[] heights;
            if (alignedTop.HasValue)
            {
                if (rows < 2 || rows > 20)
                    throw new InvalidOperationException("Для выравнивания верхнего ряда задайте от 2 до 20 боковых рядов.");
                heights = Divide(y1 - y0 - alignedTop.Value - h, h, rows - 1, heightsText,
                    "Высоты нижних рядов " + zone).Concat(new[] { alignedTop.Value }).ToArray();
            }
            else heights = Divide(y1 - y0, h, rows, heightsText, "Высоты ячеек " + zone);
            var supports = new List<LoftPartitionMember> { left };
            double x = x0;
            for (int c = 0; c < columns - 1; c++)
            {
                x += widths[c];
                supports.Add(Add(zone + "-V" + (c + 1).ToString("00"), "Стойка зоны " + zone,
                    true, x, bottom, v, top - bottom, existingBottom?.Id));
                x += v;
            }
            supports.Add(right);
            x = x0;
            for (int c = 0; c < columns; c++)
            {
                var rails = new List<LoftPartitionMember>();
                double y = existingBottom == null ? bottom : y0 - h;
                for (int r = 0; r <= rows; r++)
                {
                    double railHeight = r == rows || (r == 0 && existingBottom == null) ? outerH : h;
                    var rail = r == 0 && existingBottom != null ? existingBottom :
                        Add(zone + "-H" + (c + 1).ToString("00") + "-" + r.ToString("00"),
                            "Горизонталь зоны " + zone, false, x, y, widths[c], railHeight,
                            supports[c].Id, supports[c + 1].Id);
                    rails.Add(rail);
                    if (r < rows) y += (r == 0 && existingBottom != null ? h : railHeight) + heights[r];
                }
                y = y0;
                for (int r = 0; r < rows; r++)
                {
                    Cells.Add(new LoftPartitionCell { Id = "G-" + zone + "-" + (c + 1).ToString("00") + "-" + (r + 1).ToString("00"),
                        Zone = zone, Column = c + 1, Row = r + 1,
                        X = x, Y = y, Width = widths[c], Height = heights[r],
                        Left = supports[c].Id, Right = supports[c + 1].Id,
                        Bottom = rails[r].Id, Top = rails[r + 1].Id });
                    y += heights[r] + h;
                }
                x += widths[c] + v;
            }
        }

        // Counts and dimensions cannot both be free with a fixed outer size.
        // Empty = equal clear apertures; '*' = one automatically sized remainder.
        private static double[] Divide(double span, double face, int count, string text, string title)
        {
            if (count < 1 || count > 20) throw new InvalidOperationException(title + ": число ячеек от 1 до 20.");
            double available = span - face * (count - 1);
            if (available < count) throw new InvalidOperationException(title + ": не хватает места между профилями. Измените деление или положение двери.");
            if (String.IsNullOrWhiteSpace(text)) return Enumerable.Repeat(available / count, count).ToArray();
            var tokens = text.Trim().Split(new[] { ' ', ';', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != count) throw new InvalidOperationException(title + ": нужно " + count + " размеров через пробел; * означает остаток.");
            var values = new double[count]; int remainder = -1;
            for (int i = 0; i < count; i++)
            {
                if (tokens[i] == "*")
                {
                    if (remainder >= 0) throw new InvalidOperationException(title + ": разрешён только один *.");
                    remainder = i; continue;
                }
                double n;
                if (!Double.TryParse(tokens[i].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out n)
                    || Double.IsNaN(n) || Double.IsInfinity(n) || n < 1)
                    throw new InvalidOperationException(title + ": размеры должны быть числами от 1 мм.");
                values[i] = n;
            }
            if (remainder >= 0) values[remainder] = available - values.Sum();
            if (values.Any(n => n < 1) || Math.Abs(values.Sum() - available) > 0.001)
                throw new InvalidOperationException(title + ": сумма чистых размеров должна быть " + F(available) + " мм. Используйте * для остатка.");
            // Remove sub-micrometre input rounding so the final rail meets its post.
            values[count - 1] += available - values.Sum();
            return values;
        }

        private static void Range(double n, double min, double max, string title)
        {
            if (Double.IsNaN(n) || Double.IsInfinity(n) || n < min - Eps || n > max + Eps)
                throw new InvalidOperationException(title + ": допустимо " + F(min) + "–" + F(max) + " мм.");
        }
        internal static string F(double n) { return n.ToString("0.###", CultureInfo.InvariantCulture); }
    }
}
