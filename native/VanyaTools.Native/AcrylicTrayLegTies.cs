using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace VanyaTools.Native
{
    internal sealed class AcrylicTrayLegTie
    {
        public string Id;
        public double Y, Depth, Top;
    }

    internal sealed partial class AcrylicTrayPattern
    {
        public readonly List<AcrylicTrayLegTie> LegTies = new List<AcrylicTrayLegTie>();
        public double LegSupportLift { get; private set; }

        private void AddLegTies()
        {
            double t = Options.Thickness, gap = Options.SlotClearance;
            // The broad body bears against BOTH inner cheek faces. Narrower
            // end tenons pass through closed slots; outside keys resist splay.
            double depth = SideLugWidth + 2 * t + gap;
            double start = Floors[0].StartY, end = Floors.Last().EndY;
            if (end - start < depth + 2 * t)
                throw new InvalidOperationException("Для нижней стяжки нужна глубина лотка не меньше " + N(depth + 2 * t) + " мм. Увеличьте глубину или уменьшите ширину ушка.");
            double front = start + t + depth / 2, rear = end - t - depth / 2;
            var positions = rear - front >= depth + t ? new[] { front, rear } : new[] { (start + end) / 2 };
            double top = 2 * t + gap / 2; // at least one full sheet below each slot
            for (int i = 0; i < positions.Length; i++)
                LegTies.Add(new AcrylicTrayLegTie { Id = "leg-tie-" + (i + 1), Y = positions[i], Depth = depth, Top = top });

            // Reserve real room for the whole rigid head, not just the bar.
            // Raise only the upper assembly if a flat/low tray would otherwise
            // intersect it. Cheeks still rest at z=0; cell dimensions stay exact.
            var sample = NewWedge("leg-tie-fit", -1, 0, t);
            double required = Math.Max(top, top - t / 2 - sample.Shape.Bounds.Left) + Math.Max(0.3, gap);
            Wedges.Remove(sample);
            double lowest = Floors.Min(f => f.FrontZ - t * f.Cosine);
            foreach (var part in Parts.Where(p => p.Kind == "long" || p.Kind == "cross"))
                lowest = Math.Min(lowest, -part.AssemblyBounds.Bottom);
            foreach (var key in Wedges) foreach (var point in key.Outline)
                foreach (double w in new[] { -t / 2, t / 2 }) lowest = Math.Min(lowest, key.Point(point.X, point.Y, w).Z);
            LegSupportLift = Math.Max(0, required - lowest);
            if (LegSupportLift > 0.0001)
            {
                foreach (var f in Floors) { f.FrontZ += LegSupportLift; f.Slots.Clear(); }
                foreach (var cross in Crosses) { cross.Bottom += LegSupportLift; cross.JointZ += LegSupportLift; }
                Height += LegSupportLift;
                Parts.Clear(); Wedges.Clear(); CreateParts();
            }

            for (int i = 0; i < Parts.Count; i++) if (Parts[i].Kind == "side")
            {
                var part = Parts[i]; Geometry shape = part.AssemblyGeometry;
                foreach (var tie in LegTies)
                    shape = Difference(shape, Box(tie.Y - (SideLugWidth + gap) / 2, -top - gap / 2,
                        SideLugWidth + gap, t + gap));
                Parts[i] = new AcrylicTrayPart(part.Id, part.Name, part.Kind, shape);
            }
            foreach (var tie in LegTies)
            {
                Geometry shape = Box(0, tie.Y - depth / 2, InnerWidth, depth);
                foreach (int side in new[] { -1, 1 })
                {
                    var opening = SideEyelet(tie.Y, side);
                    shape = Difference(Union(shape, SideLug(tie.Y, side)), opening);
                    var key = NewWedge(tie.Id, -1, LegTies.IndexOf(tie), t);
                    double x = side < 0 ? -1.5 * t - Options.RetainerThicknessClearance / 2 :
                        InnerWidth + 1.5 * t + Options.RetainerThicknessClearance / 2;
                    key.Origin = new Point3D(x, tie.Y - _capWidth / 2, top - t / 2);
                    key.U = new Vector3D(0, 0, -1); key.V = new Vector3D(0, 1, 0); key.Side = true;
                    key.Opening = opening; key.Opening.Freeze();
                    Parts.Add(new AcrylicTrayPart(key.Id, "Грибочек " + key.Number + " · " + tie.Id, "wedge", key.Shape));
                }
                Parts.Add(new AcrylicTrayPart(tie.Id, "Нижняя стяжка " + (LegTies.IndexOf(tie) + 1), "tie", shape));
            }
        }
    }
}
