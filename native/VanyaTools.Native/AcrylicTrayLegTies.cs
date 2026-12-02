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
        public double Y, Height;
        public double Top { get { return Height; } }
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
            double height = SideLugWidth + 2 * t + gap;
            double start = Floors[0].StartY, end = Floors.Last().EndY;
            var sample = NewWedge("leg-tie-fit", -1, 0, t);
            double front = start + t - sample.Shape.Bounds.Left, rear = end - t - sample.Shape.Bounds.Right;
            double headDepth = sample.Shape.Bounds.Width;
            Wedges.Remove(sample);
            if (rear < front)
                throw new InvalidOperationException("Для нижних стяжек недостаточно глубины лотка. Увеличьте глубину ячейки.");
            var positions = rear - front >= headDepth + t ? new[] { front, rear } : new[] { (front + rear) / 2 };
            for (int i = 0; i < positions.Length; i++)
                LegTies.Add(new AcrylicTrayLegTie { Id = "leg-tie-" + (i + 1), Y = positions[i], Height = height });

            // Reserve real room for the whole rigid head, not just the bar.
            // Raise only the upper assembly if a flat/low tray would otherwise
            // intersect it. Cheeks still rest at z=0; cell dimensions stay exact.
            double required = height + Math.Max(0.3, gap);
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
                    shape = Difference(shape, Box(tie.Y - (t + gap) / 2, -(height + SideLugWidth + gap) / 2,
                        t + gap, SideLugWidth + gap));
                Parts[i] = new AcrylicTrayPart(part.Id, part.Name, part.Kind, shape);
            }
            foreach (var tie in LegTies)
            {
                double middle = -height / 2;
                Geometry shape = Box(0, -height, InnerWidth, height);
                foreach (int side in new[] { -1, 1 })
                {
                    var opening = SideEyelet(middle, side);
                    shape = Difference(Union(shape, SideLug(middle, side)), opening);
                    var key = NewWedge(tie.Id, -1, LegTies.IndexOf(tie), t);
                    double x = side < 0 ? -1.5 * t - Options.RetainerThicknessClearance / 2 :
                        InnerWidth + 1.5 * t + Options.RetainerThicknessClearance / 2;
                    key.Origin = new Point3D(x, tie.Y, height / 2 + _capWidth / 2);
                    key.U = new Vector3D(0, 1, 0); key.V = new Vector3D(0, 0, -1); key.Side = true;
                    key.Opening = opening; key.Opening.Freeze();
                    Parts.Add(new AcrylicTrayPart(key.Id, "Грибочек " + key.Number + " · " + tie.Id, "wedge", key.Shape));
                }
                Parts.Add(new AcrylicTrayPart(tie.Id, "Нижняя стяжка " + (LegTies.IndexOf(tie) + 1), "tie", shape));
            }
        }
    }
}
