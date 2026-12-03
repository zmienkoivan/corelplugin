using System;

namespace VanyaTools.Native
{
    // Both queue PDFs and film PDFs must be independent of the shared Windows
    // clipboard. The SDK creates a native temporary document from the explicit
    // shape range; the caller owns closing the returned document.
    internal sealed class PrintNativeCopy
    {
        internal object Document { get; private set; }
        internal object Page { get; private set; }
        internal object Shapes { get; private set; }

        internal static PrintNativeCopy Create(object source, object range)
        {
            int count = Convert.ToInt32(((dynamic)range).Count);
            if (count <= 0) throw new InvalidOperationException("В выделении для печати нет объектов. PDF не отправлен.");
            // Both callers prepare the source in mm. Native copies may use a
            // different origin, but may never change the physical ink size.
            double left, bottom, width, height;
            ((dynamic)range).GetBoundingBox(out left, out bottom, out width, out height, true);
            PrintExportBounds.RequirePage(width, height, "Выделение для нативной копии печати");
            var result = new PrintNativeCopy();
            try
            {
                dynamic output = ((dynamic)range).CreateDocumentFrom(true);
                if (output == null || Object.Equals((object)output, source))
                    throw new InvalidOperationException("Corel не создал отдельную копию выделения для печати. PDF не отправлен.");
                result.Document = (object)output;
                WorkTimeRuntime.IgnoreTemporaryDocument(result.Document);
                output.Unit = CorelConstants.CdrMillimeter;
                output.AssignColorContext(((dynamic)source).ColorContext);
                result.Page = (object)output.ActivePage;
                result.Shapes = (object)((dynamic)result.Page).Shapes.All();
                if (result.Shapes == null || Convert.ToInt32(((dynamic)result.Shapes).Count) == 0)
                    throw new InvalidOperationException("Corel не перенёс выбранные объекты в копию для печати. PDF не отправлен.");
                if (Convert.ToInt32(((dynamic)result.Shapes).Count) != count)
                    throw new InvalidOperationException("В копии для печати изменилось количество выбранных объектов. PDF не отправлен.");
                double copyLeft, copyBottom, copyWidth, copyHeight;
                ((dynamic)result.Shapes).GetBoundingBox(out copyLeft, out copyBottom, out copyWidth, out copyHeight, true);
                PrintExportBounds.RequireSameSize(width, height, copyWidth, copyHeight, "После нативного переноса выделения");
                return result;
            }
            catch
            {
                // The caller has not received ownership if initialization fails.
                if (result.Document != null)
                    try { dynamic output = result.Document; output.Dirty = false; output.Close(); }
                    catch (Exception error) { Log.Error("Could not close failed native print copy.", error); }
                throw;
            }
        }
    }
}
