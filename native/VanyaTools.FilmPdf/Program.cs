using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Diagnostics;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using VanyaTools.Printing;

namespace VanyaTools.FilmPdf
{
    // Runs separately from Corel so PDFsharp and its dependencies never enter
    // the host's AppDomain. Only Corel's newly generated temporary PDF is read.
    internal static class Program
    {
        private sealed class FilmSizeException : Exception
        { internal FilmSizeException(string message) : base(message) { } }

        private static int Main(string[] args)
        {
            string ownedOutput = null;
            bool completed = false;
            try
            {
                Console.OutputEncoding = System.Text.Encoding.UTF8;
                if (args.Length == 2 && args[0] == "--require-curves")
                {
                    using (PdfDocument checkedDocument = PdfReader.Open(Path.GetFullPath(args[1]), PdfDocumentOpenMode.Import))
                        PdfTextCurvesGuard.Check(checkedDocument);
                    return 0;
                }
                bool zipImages = false;
                string[] inks = null, plates = null;
                for (int i = 6; i < args.Length; i++)
                {
                    if (args[i] == "--clip-raster" && i + 1 < args.Length && inks == null) inks = args[++i].Split(',');
                    else if (args[i] == "--plates" && i + 1 < args.Length && plates == null) plates = args[++i].Split(',');
                    else if (args[i] == "--zip-images" && !zipImages) zipImages = true;
                    else throw new ArgumentException("Unrecognized print PDF option.");
                }
                bool printJob = args.Length >= 6;
                if (args.Length != 4 && !printJob) throw new ArgumentException("Expected input PDF, output PDF, width and height in mm, optionally ICC mode and profile.");
                string mode = printJob ? args[4] : "remove";
                bool verifyOnly = mode == "verify";
                if (verifyOnly && (args[1] != "-" || inks != null || zipImages))
                    throw new ArgumentException("Verification cannot change the PDF.");
                bool copyBytes = verifyOnly || (mode == "preserve" && inks == null && !zipImages);
                if (!verifyOnly && mode != "remove" && mode != "assign" && mode != "preserve") throw new ArgumentException("Unsupported ICC mode.");
                IccProfileFile selected = mode == "assign" ? IccProfileFile.Read(args[5]) : null;
                string input = Path.GetFullPath(args[0]), output = verifyOnly ? null : Path.GetFullPath(args[1]);
                byte[] retainedMask = null;
                if (String.Equals(input, output, StringComparison.OrdinalIgnoreCase) || File.Exists(output))
                    throw new IOException("The output must be a new file distinct from the input.");
                double width = Double.Parse(args[2], CultureInfo.InvariantCulture) * 72 / 25.4;
                double height = Double.Parse(args[3], CultureInfo.InvariantCulture) * 72 / 25.4;
                var timing = Stopwatch.StartNew();
                // Keep the validated bytes locked against modification until
                // the preserve copy is complete. No second graph parse is
                // necessary for an unchanged, byte-for-byte copy.
                using (var preserved = copyBytes ? new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
                using (PdfDocument document = PdfReader.Open(input, copyBytes ? PdfDocumentOpenMode.Import : PdfDocumentOpenMode.Modify))
                {
                    if (document.PageCount != 1) throw new InvalidDataException("Expected one film page.");
                    CheckSize(document.Pages[0], width, height);
                    PdfTextCurvesGuard.Check(document, requirePaint: true, expectedPlates: plates);
                    Console.WriteLine("Print PDF helper: phase=input validation, elapsed_ms=" + timing.ElapsedMilliseconds);
                    if (verifyOnly) return 0;
                    timing.Restart();
                    if (inks != null) retainedMask = PdfRasterClip.Apply(document.Pages[0], inks);
                    if (zipImages) CompressImages(document);
                    if (!copyBytes)
                    {
                        if (selected != null) ProfileAttachment.Apply(document, selected);
                        else if(mode=="remove")
                        {
                            var visited = new HashSet<PdfObject>();
                            foreach (PdfObject item in document.Internals.GetAllObjects()) Rewrite(item, visited);
                        }
                        document.Version = 17;
                        document.Options.CompressContentStreams = printJob;
                        if (printJob) PreservePageBoxes(document.Pages[0]);
                    }
                    // Claim a new local output only after input validation. An
                    // ordinary ICC-preserving job is copied byte for byte.
                    using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        ownedOutput = output;
                        if (copyBytes)
                        {
                            preserved.CopyTo(target);
                            if (target.Length != preserved.Length) throw new IOException("PDF copy is incomplete.");
                        }
                        else document.Save(target, false);
                    }
                }
                Console.WriteLine("Print PDF helper: phase=write, mode=" + mode + ", elapsed_ms=" + timing.ElapsedMilliseconds);
                // Read back the finished graph, not the discarded ICC stream bytes.
                // Rewritten outputs need read-back validation; preserve has
                // already validated the exact locked bytes that were copied.
                timing.Restart();
                if (!copyBytes)
                using (PdfDocument document = PdfReader.Open(output, printJob ? PdfDocumentOpenMode.Modify : PdfDocumentOpenMode.Import))
                {
                    if (document.PageCount != 1) throw new InvalidDataException("Film page count changed.");
                    CheckSize(document.Pages[0], width, height);
                    PdfTextCurvesGuard.Check(document, requirePaint: true, expectedPlates: plates);
                    if (inks != null) PdfRasterClip.Verify(document.Pages[0], inks, retainedMask);
                    if (selected != null) ProfileAttachment.Check(document, selected);
                    else if (mode != "preserve")
                    {
                        var visited = new HashSet<PdfObject>();
                        foreach (PdfObject item in document.Internals.GetAllObjects()) Check(item, visited);
                    }
                }
                Console.WriteLine("Print PDF helper: phase=output validation, elapsed_ms=" + timing.ElapsedMilliseconds);
                completed = true;
                return 0;
            }
            catch (FilmSizeException error) { Console.Error.WriteLine(error.Message); return 2; }
            catch (PdfTextNotOutlinedException error) { Console.Error.WriteLine(error.Message); return 3; }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
            finally
            {
                if (!completed && ownedOutput != null)
                    try { File.Delete(ownedOutput); } catch { }
            }
        }

        // Corel writes unfiltered samples only to the private workspace. Keep
        // Decode, colors, ICC, SMask and every drawing operator intact.
        private static void CompressImages(PdfDocument document)
        {
            long before = 0, after = 0;
            int count = 0;
            foreach (PdfObject item in document.Internals.GetAllObjects())
            {
                if (!(item is PdfDictionary image) || image.Stream == null ||
                    image.Elements.GetName("/Subtype") != "/Image" || image.Elements.ContainsKey("/Filter") ||
                    image.Elements.ContainsKey("/DecodeParms")) continue;
                before += image.Stream.Value.Length;
                image.Stream.Zip();
                after += image.Stream.Value.Length;
                count++;
            }
            Console.WriteLine($"Print PDF helper: ZIP images={count}, bytes={before}->{after}.");
        }

        // Reading MediaBox/CropBox through PDFsharp replaces the numeric
        // array with a rectangle serialized to just three decimals. Retain
        // Corel's original precision, including fractional offsets.
        private static void PreservePageBoxes(PdfPage page)
        {
            foreach (var key in new[] { "/MediaBox", "/CropBox" })
            {
                if (!(page.Elements[key] is PdfRectangle box)) continue;
                var coordinates = new PdfArray(page.Owner);
                foreach (double value in new[] { box.X1, box.Y1, box.X2, box.Y2 })
                    coordinates.Elements.Add(new PdfReal(value));
                page.Elements[key] = coordinates;
            }
        }

        private static void CheckSize(PdfPage page, double width, double height)
        {
            double unit = page.Elements.ContainsKey("/UserUnit") ? page.Elements.GetReal("/UserUnit") : 1;
            int rotation = ((page.Rotate % 360) + 360) % 360;
            bool swapped = rotation == 90 || rotation == 270;
            double actualWidth = (swapped ? page.MediaBox.Height : page.MediaBox.Width) * unit;
            double actualHeight = (swapped ? page.MediaBox.Width : page.MediaBox.Height) * unit;
            double cropWidth = page.HasCropBox ? (swapped ? page.CropBox.Height : page.CropBox.Width) * unit : actualWidth;
            double cropHeight = page.HasCropBox ? (swapped ? page.CropBox.Width : page.CropBox.Height) * unit : actualHeight;
            // Compare physical dimensions after PDF rotation and UserUnit. Accept
            // up to 0.2 mm of page-box rounding; never resize content to make it fit.
            double tolerance = .2 * 72 / 25.4;
            if (width <= 0 || height <= 0 || Double.IsNaN(width + height) || Double.IsInfinity(width + height) ||
                unit <= 0 || Double.IsNaN(unit) || Double.IsInfinity(unit) || rotation % 90 != 0 ||
                Double.IsNaN(actualWidth + actualHeight + cropWidth + cropHeight) ||
                Double.IsInfinity(actualWidth + actualHeight + cropWidth + cropHeight) ||
                Math.Min(Math.Min(actualWidth, actualHeight), Math.Min(cropWidth, cropHeight)) <= 0 ||
                Math.Abs(actualWidth - width) > tolerance || Math.Abs(actualHeight - height) > tolerance ||
                Math.Abs(cropWidth - width) > tolerance || Math.Abs(cropHeight - height) > tolerance ||
                (page.HasCropBox && (Math.Abs(page.CropBox.X1 - page.MediaBox.X1) * unit > tolerance ||
                    Math.Abs(page.CropBox.Y1 - page.MediaBox.Y1) * unit > tolerance)))
                throw new FilmSizeException(String.Format(CultureInfo.InvariantCulture,
                    "Expected {0:0.###} x {1:0.###} mm; PDF {2:0.###} x {3:0.###} mm; crop {4:0.###} x {5:0.###} mm; rotation {6}; UserUnit {7:0.######}.",
                    width * 25.4 / 72, height * 25.4 / 72, actualWidth * 25.4 / 72, actualHeight * 25.4 / 72,
                    cropWidth * 25.4 / 72, cropHeight * 25.4 / 72, rotation, unit));
        }

        private static PdfItem Value(PdfItem item) => item is PdfReference reference ? reference.Value : item;

        private static bool Icc(PdfItem item) => Value(item) is PdfArray array && array.Elements.Count > 0 &&
            Value(array.Elements[0]) is PdfName name && name.Value == "/ICCBased";

        private static PdfName Device(PdfItem item)
        {
            var array = (PdfArray)Value(item);
            if (array.Elements.Count != 2 || !(Value(array.Elements[1]) is PdfDictionary profile))
                throw new InvalidDataException("Invalid ICC color space in Corel PDF.");
            // Change only the color-space declaration. The numeric channel values,
            // image samples, vector operators and page geometry remain untouched.
            switch (profile.Elements.GetInteger("/N"))
            {
                case 1: return new PdfName("/DeviceGray");
                case 3: return new PdfName("/DeviceRGB");
                case 4: return new PdfName("/DeviceCMYK");
                default: throw new InvalidDataException("Unsupported ICC channel count in Corel PDF.");
            }
        }

        private static void Rewrite(PdfItem item, HashSet<PdfObject> visited)
        {
            item = Value(item);
            if (!(item is PdfObject obj) || !visited.Add(obj)) return;
            if (item is PdfDictionary dictionary)
            {
                dictionary.Elements.Remove("/OutputIntents");
                dictionary.Elements.Remove("/DestOutputProfile");
                // Default device spaces must not silently reactivate color management.
                dictionary.Elements.Remove("/DefaultGray");
                dictionary.Elements.Remove("/DefaultRGB");
                dictionary.Elements.Remove("/DefaultCMYK");
                var keys = new List<string>(dictionary.Elements.Keys);
                foreach (string key in keys)
                {
                    PdfItem child = dictionary.Elements[key];
                    if (Icc(child)) dictionary.Elements[key] = Device(child);
                    else Rewrite(child, visited);
                }
            }
            else if (item is PdfArray array)
                for (int i = 0; i < array.Elements.Count; i++)
                {
                    PdfItem child = array.Elements[i];
                    if (Icc(child)) array.Elements[i] = Device(child);
                    else Rewrite(child, visited);
                }
        }

        private static void Check(PdfItem item, HashSet<PdfObject> visited)
        {
            if (Icc(item)) throw new InvalidDataException("ICC color space remains in the finished PDF.");
            item = Value(item);
            if (!(item is PdfObject obj) || !visited.Add(obj)) return;
            if (item is PdfDictionary dictionary)
            {
                if (dictionary.Elements.ContainsKey("/OutputIntents") || dictionary.Elements.ContainsKey("/DestOutputProfile"))
                    throw new InvalidDataException("ICC output profile remains in the finished PDF.");
                foreach (PdfItem child in dictionary.Elements.Values) Check(child, visited);
            }
            else if (item is PdfArray array)
                foreach (PdfItem child in array.Elements) Check(child, visited);
        }
    }
}
