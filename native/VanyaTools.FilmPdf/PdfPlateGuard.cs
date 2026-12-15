using System;
using System.Collections.Generic;
using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content.Objects;

namespace VanyaTools.FilmPdf
{
    // Corel publishes the isolated technical layers as page-level spot
    // fills and strokes. A Separation entry is not proof of actual paint.
    internal static class PdfPlateGuard
    {
        private struct Paint
        {
            internal string Ink, Stroke;
            internal bool Overprint;
            internal double Tint, StrokeTint;
        }

        private static PdfItem Value(PdfItem value) => value is PdfReference r ? r.Value : value;

        internal static void Check(PdfPage page, CSequence operations, string[] expected)
        {
            var required = new HashSet<string>(expected, StringComparer.Ordinal);
            var missing = new HashSet<string>(required, StringComparer.Ordinal);
            var inks = new Dictionary<string, string>(StringComparer.Ordinal);
            var spaces = Value(page.Resources.Elements["/ColorSpace"]) as PdfDictionary;
            if (spaces != null)
                foreach (string key in spaces.Elements.Keys)
                    if (Value(spaces.Elements[key]) is PdfArray a && a.Elements.Count == 4 &&
                        (Value(a.Elements[0]) as PdfName)?.Value == "/Separation" &&
                        Value(a.Elements[1]) is PdfName name)
                    {
                        string ink = name.Value.TrimStart('/').Trim();
                        if (ink.Equals("CutContour", StringComparison.OrdinalIgnoreCase) ||
                            ink.Equals("CUT", StringComparison.OrdinalIgnoreCase)) ink = "CUT";
                        if (required.Contains(ink)) inks[key] = ink;
                    }

            var states = Value(page.Resources.Elements["/ExtGState"]) as PdfDictionary;
            var saved = new Stack<Paint>();
            var fill = new Paint();
            bool path = false;
            foreach (CObject entry in operations)
            {
                if (!(entry is COperator op)) continue;
                switch (op.Name)
                {
                    case "q": saved.Push(fill); break;
                    case "Q": fill = saved.Count > 0 ? saved.Pop() : default; break;
                    case "gs":
                        if (states == null || op.Operands.Count != 1 || !(op.Operands[0] is CName state) ||
                            !(Value(states.Elements[state.Name]) is PdfDictionary gs))
                            throw new InvalidDataException("Не удалось проверить режим наложения плашек.");
                        if (gs.Elements.ContainsKey("/op")) fill.Overprint = gs.Elements.GetBoolean("/op");
                        else if (gs.Elements.ContainsKey("/OP")) fill.Overprint = gs.Elements.GetBoolean("/OP");
                        break;
                    case "k": case "g": case "rg": fill.Ink = null; break;
                    case "K": case "G": case "RG": fill.Stroke = null; break;
                    case "CS":
                        fill.Stroke = null;
                        fill.StrokeTint = 1;
                        if (op.Operands.Count == 1 && op.Operands[0] is CName stroke)
                            inks.TryGetValue(stroke.Name, out fill.Stroke);
                        break;
                    case "SC": case "SCN":
                        if (fill.Stroke != null) fill.StrokeTint = Tint(op);
                        break;
                    case "cs":
                        fill.Ink = null;
                        fill.Tint = 1;
                        if (op.Operands.Count == 1 && op.Operands[0] is CName space)
                            inks.TryGetValue(space.Name, out fill.Ink);
                        break;
                    case "sc": case "scn":
                        if (fill.Ink != null) fill.Tint = Tint(op);
                        break;
                    case "l": case "c": case "re": case "y": case "v": path = true; break;
                    case "n": path = false; break;
                    case "S": case "s": case "f": case "f*": case "F": case "B": case "B*": case "b": case "b*":
                        if (path && fill.Stroke == "CUT" && fill.StrokeTint > 0 &&
                            op.Name != "f" && op.Name != "F" && op.Name != "f*") missing.Remove("CUT");
                        if (path && fill.Ink != null && fill.Ink != "CUT" && fill.Tint > 0 &&
                            op.Name != "S" && op.Name != "s")
                        {
                            if (!fill.Overprint)
                                throw new InvalidDataException("В PDF у плашки " + fill.Ink + " отключено наложение заливки.");
                            missing.Remove(fill.Ink);
                        }
                        path = false;
                        break;
                }
            }
            if (missing.Count > 0)
                throw new InvalidDataException("В PDF отсутствует заливка или контур " + String.Join(", ", missing) + ".");
        }

        private static double Tint(COperator op) => op.Operands.Count != 1 ? 0 :
            op.Operands[0] is CReal real ? real.Value : op.Operands[0] is CInteger integer ? integer.Value : 0;
    }
}
