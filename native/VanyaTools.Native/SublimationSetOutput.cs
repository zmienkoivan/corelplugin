using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace VanyaTools.Native
{
    internal static class SublimationSetOutput
    {
        internal sealed class Panel
        {
            public string Path, Name;
            public int Width, Height;
            public SublimationPatternPiece Pattern;
        }

        public static void OpenInCorel(Panel[] panels)
        {
            if (panels == null || panels.Length != 4 || panels.Any(p => p == null || !File.Exists(p.Path) || p.Width <= 0 || p.Height <= 0))
                throw new InvalidDataException("Не все четыре развёртки готовы к вставке.");
            dynamic app = CorelApp.Get();
            dynamic document = app.CreateDocument();
            try
            {
                document.Unit = CorelConstants.CdrMillimeter;
                const double margin = 15, gap = 20;
                double columnWidth = Math.Max(panels[0].Width, panels[2].Width);
                double topHeight = Math.Max(panels[0].Height, panels[1].Height);
                double pageWidth = 2 * margin + columnWidth + gap + Math.Max(panels[1].Width, panels[3].Width);
                double pageHeight = 2 * margin + topHeight + gap + Math.Max(panels[2].Height, panels[3].Height);
                document.ActivePage.SetSize(pageWidth, pageHeight);
                object artworkLayer = document.ActiveLayer;
                dynamic guides = null;
                if (panels.Any(p => p.Pattern != null))
                {
                    guides = document.ActivePage.CreateLayer("Лекала · не печатать");
                    guides.Printable = false;
                }
                for (int i = 0; i < panels.Length; i++)
                {
                    var panel = panels[i];
                    object layer = artworkLayer;
                    object options = app.CreateStructImportOptions();
                    dynamic filter = layer.GetType().InvokeMember("ImportEx", BindingFlags.InvokeMethod, null, layer,
                        new object[] { new BStrWrapper(Path.GetFullPath(panel.Path)), 0, options });
                    filter.Finish();
                    dynamic shape = app.ActiveShape;
                    if (shape == null || Convert.ToInt32(shape.Type) != CorelConstants.CdrBitmapShape)
                        throw new InvalidOperationException("CorelDRAW не вернул растр: " + panel.Name + ".");
                    shape.SetSize(panel.Width, panel.Height);
                    double x = margin + (i % 2 == 0 ? 0 : columnWidth + gap);
                    double top = pageHeight - margin - (i < 2 ? 0 : topHeight + gap);
                    shape.Move(x - Convert.ToDouble(shape.LeftX), top - Convert.ToDouble(shape.TopY));
                    shape.Name = "Развёртка формы · " + panel.Name + " · " + panel.Width + " × " + panel.Height + " мм";
                    if (panel.Pattern != null)
                    {
                        AddContour(document, guides, panel.Pattern.Cut, x, top, "Рез · " + panel.Name, false);
                        AddContour(document, guides, panel.Pattern.Stitch, x, top, "Стачивание · " + panel.Name, true);
                        foreach (var mark in panel.Pattern.NotchMarks)
                            AddNotch(document, guides, mark, x, top, panel.Name);
                    }
                }
            }
            catch
            {
                // This document contains only our new output. Remove a partial set
                // before offering retry, preserving every source document.
                try { document.Dirty = false; document.Close(); }
                catch (Exception ex) { Log.Error("Could not close partial sublimation document.", ex); }
                throw;
            }
            // View refresh must not cause another import of an already complete set.
            try { app.ActiveWindow.Refresh(); } catch { }
        }

        private static void AddContour(dynamic document, dynamic layer, IList<SublimationPoint> points,
            double x, double top, string name, bool stitch)
        {
            dynamic curve = document.CreateCurve();
            dynamic path = curve.CreateSubPath(x + points[0].X, top - points[0].Y);
            foreach (var point in points.Skip(1)) path.AppendLineSegment(x + point.X, top - point.Y);
            path.Closed = true;
            dynamic shape = layer.CreateCurve(curve); shape.Name = name; shape.Fill.ApplyNoFill();
            shape.Outline.Width = 0.15;
            shape.Outline.Color.RGBAssign(stitch ? 40 : 230, stitch ? 110 : 50, stitch ? 200 : 50);
        }

        private static void AddNotch(dynamic document, dynamic layer, SublimationNotchMark mark, double x, double top, string piece)
        {
            var points = mark.DrawingPoints();
            dynamic curve = document.CreateCurve();
            dynamic path = curve.CreateSubPath(x + points[0].X, top - points[0].Y);
            foreach (var point in points.Skip(1)) path.AppendLineSegment(x + point.X, top - point.Y);
            path.Closed = false;
            dynamic shape = layer.CreateCurve(curve); shape.Name = "Надсечка " + mark.Label + " · " +
                (mark.Boundary == "cut" ? "рез" : "стачивание") + " · " + piece;
            shape.Fill.ApplyNoFill(); shape.Outline.Width = 0.15; shape.Outline.Color.RGBAssign(155, 40, 175);
        }
    }
}
