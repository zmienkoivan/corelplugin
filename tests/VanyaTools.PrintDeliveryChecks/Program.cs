using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using VanyaTools.Native;
using VanyaTools.Printing;

internal static class Program
{
    private static int _checks;
    private static string _root;
    private static int Main(string[] args)
    {
        _root = Path.Combine(Path.GetTempPath(), "Vd-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_root);
        try
        {
            SaveAsWithoutQueue(); SuccessfulLocalCopy(); MissingFolderRetry(); InterruptedCopyRetry(); PublishedLostReply();
            PublishedThenConsumed(); PublishingBeforeRename(); Conflict(); CorruptPayload(); ShortPayload(); SinglePassCopy(); ExclusiveWorker(); Validation();
            if (args.Length == 1) WorkerProtocol(Path.GetFullPath(args[0]));
            Console.WriteLine("Print delivery checks passed: " + _checks);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            // Only our independently created temp tree is removed.
            if (Path.GetFullPath(_root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(_root, true);
        }
    }

    private static void Check(bool value, string message)
    { _checks++; if (!value) throw new Exception(message); }

    private static void SaveAsWithoutQueue()
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "save-as")).FullName;
        string hotFolder = Directory.CreateDirectory(Path.Combine(directory, "SUB")).FullName;
        string source = Path.Combine(directory, "validated.pdf");
        string path = Path.Combine(directory, "Макет для клиента.PDF");
        byte[] bytes = Encoding.ASCII.GetBytes("%PDF-1.6\nvalidated bytes\n%%EOF");
        File.WriteAllBytes(source, bytes);
        var queue = PrintPdfDestination.Queue(hotFolder);
        var save = PrintPdfDestination.SaveAs(path);
        Check(save.IsFile && save.QueueFolder == null && save.FilePath == path, "Save As used the print queue.");
        Check(save.SaveValidatedPdf(source) == bytes.Length && File.ReadAllBytes(path).SequenceEqual(bytes),
            "The validated PDF was not saved under the chosen name.");
        Check(!queue.IsFile && queue.QueueFolder == hotFolder && !Directory.EnumerateFileSystemEntries(hotFolder).Any(),
            "Manual save changed the hot folder or sent a print job.");
        Fails(() => queue.SaveValidatedPdf(source), "Queue route accepted a manual file copy.");
        Fails(() => PrintPdfDestination.Queue(""), "Empty queue accepted.");
        Fails(() => PrintPdfDestination.SaveAs(Path.Combine(directory,"layout.cdr")), "Non-PDF overwrite accepted.");

        File.WriteAllText(path, "old");
        PrintPdfDestination.SaveAs(path).SaveValidatedPdf(source);
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "Confirmed replacement failed.");
        var replacement = PrintPdfDestination.SaveAs(path);
        File.WriteAllText(path, "someone else changed this file");
        Fails(() => replacement.SaveValidatedPdf(source), "Changed destination overwritten.");
        Check(File.ReadAllText(path) == "someone else changed this file", "Changed target was damaged.");
        var collision = PrintPdfDestination.SaveAs(Path.Combine(directory, "new.pdf"));
        File.WriteAllText(collision.FilePath, "another job");
        Fails(() => collision.SaveValidatedPdf(source), "Unconfirmed replacement allowed.");
        Check(File.ReadAllText(collision.FilePath) == "another job", "Collision lost unrelated data.");
        Check(!Directory.EnumerateFiles(directory, "*.partial").Any(), "Staging file left behind.");
    }

    private static Exception Fails(Action action, string message)
    {
        try { action(); } catch (Exception error) { _checks++; return error; }
        throw new Exception(message);
    }
    private static string Job(string test, bool destination = true)
    {
        string directory = Path.Combine(_root, test); Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "source.pdf"), folder = Path.Combine(directory, "print");
        File.WriteAllBytes(source, Encoding.ASCII.GetBytes("%PDF-1.6\nvalidated local test bytes " + test + "\n%%EOF"));
        if (destination) Directory.CreateDirectory(folder);
        string manifest = PrintDeliveryOutbox.Create(Path.Combine(directory, "outbox"), Guid.NewGuid().ToString("N"),
            source, "example.pdf", folder, 73.57, 64, 3, "test warning");
        File.Delete(source); // Delivery must be independent of the original export.
        return manifest;
    }
    private static PrintDeliveryJob Read(string manifest) => PrintDeliveryOutbox.Load(manifest);
    private static void NoDuplicates(PrintDeliveryJob job)
    { Check(Directory.GetFiles(job.Folder, "*.pdf").Length == 1, "A retry created a duplicate PDF."); }

    private static void SuccessfulLocalCopy()
    {
        string manifest = Job("success"); var saved = Read(manifest);
        Check(saved.State == PrintDeliveryOutbox.Ready && saved.Bytes > 0 && saved.Sha256.Length == 64, "Ready snapshot missing.");
        Check(saved.WidthMm == 73.57 && saved.HeightMm == 64 && saved.SortedCutContours == 3 && saved.Warning == "test warning", "Result metadata not preserved.");
        byte[] expected = File.ReadAllBytes(PrintDeliveryOutbox.Payload(manifest));
        var sent = PrintDeliveryOutbox.Deliver(manifest);
        Check(Read(manifest).State == PrintDeliveryOutbox.Delivered && sent.Attempts == 1, "Delivery receipt not committed.");
        Check(expected.SequenceEqual(File.ReadAllBytes(PrintDeliveryOutbox.Target(sent))), "Destination PDF differs.");
        Check(!File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Successful PDFs accumulate instead of retaining only a receipt.");
        Check(Directory.GetFiles(sent.Folder, "*.partial").Length == 0, "Successful staging was not renamed.");
        NoDuplicates(sent);
        Check(PrintDeliveryOutbox.LatestPending(Path.GetDirectoryName(Path.GetDirectoryName(manifest))) == null, "Delivered job shown as pending.");
    }

    private static void MissingFolderRetry()
    {
        string manifest = Job("missing", false);
        Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Missing folder should fail.");
        var job = Read(manifest);
        Check(job.State == PrintDeliveryOutbox.Ready && !String.IsNullOrEmpty(job.LastError), "Failure destroyed Ready state/error.");
        Check(File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Ready PDF lost after delivery failure.");
        Check(PrintDeliveryOutbox.LatestPending(Path.GetDirectoryName(Path.GetDirectoryName(manifest))) == manifest, "Restart cannot find pending job.");
        Directory.CreateDirectory(job.Folder);
        PrintDeliveryOutbox.Deliver(manifest);
        Check(Read(manifest).State == PrintDeliveryOutbox.Delivered, "Retry did not use preserved PDF."); NoDuplicates(job);
    }

    private static void InterruptedCopyRetry()
    {
        string manifest = Job("copy-interruption");
        Fails(() => PrintDeliveryOutbox.Deliver(manifest, checkpoint: phase => { if (phase == "copying") throw new IOException("connection lost"); }), "Copy interruption should fail.");
        var job = Read(manifest);
        Check(job.State == PrintDeliveryOutbox.Copying && job.Attempts == 1, "Copy phase not persisted before network operation.");
        string partial = Path.Combine(job.Folder, ".Vanya-print-" + job.Id + ".partial"); File.WriteAllText(partial, "incomplete");
        var sent = PrintDeliveryOutbox.Deliver(manifest);
        Check(sent.Attempts == 2 && sent.State == PrintDeliveryOutbox.Delivered, "Interrupted partial not safely replaced.");
        Check(!File.Exists(partial), "Stable partial not consumed."); NoDuplicates(sent);
    }

    private static void PublishedLostReply()
    {
        string manifest = Job("lost-reply");
        Fails(() => PrintDeliveryOutbox.Deliver(manifest, checkpoint: phase => { if (phase == "published") throw new IOException("worker killed before receipt/reply"); }), "Lost reply fixture failed.");
        var job = Read(manifest);
        Check(job.State == PrintDeliveryOutbox.Publishing && File.Exists(PrintDeliveryOutbox.Target(job)), "Publishing barrier missing.");
        var recovered = PrintDeliveryOutbox.Deliver(manifest);
        Check(recovered.State == PrintDeliveryOutbox.Delivered && recovered.Attempts == 1, "Existing matching target copied twice."); NoDuplicates(recovered);
        File.Delete(PrintDeliveryOutbox.Target(recovered)); // RIP consumes after receipt.
        PrintDeliveryOutbox.Deliver(manifest);
        Check(!File.Exists(PrintDeliveryOutbox.Target(recovered)), "Committed job was printed again after RIP consumption.");
    }

    private static void PublishedThenConsumed()
    {
        string manifest = Job("consumed-before-receipt");
        Exception interrupted = Fails(() => PrintDeliveryOutbox.Deliver(manifest, checkpoint: phase => {
            if (phase != "published") return;
            File.Delete(PrintDeliveryOutbox.Target(Read(manifest)));
            throw new IOException("RIP consumed; worker killed before receipt");
        }), "Consumed lost reply fixture failed.");
        var job = Read(manifest); Check(job.State == PrintDeliveryOutbox.Publishing, "Uncertain state lost: " + job.State + "; " + interrupted.Message);
        Exception error = Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Unknown publication must not resend.");
        Check(error.Message.Contains("мог быть принят"), "Unknown publication does not explain duplicate risk.");
        Check(Directory.GetFiles(job.Folder, "*.pdf").Length == 0 && Read(manifest).Attempts == 1, "Uncertain publication was blindly resent.");
        Check(File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Uncertain publication lost local PDF.");
    }

    private static void PublishingBeforeRename()
    {
        string manifest = Job("publishing-before-rename");
        Fails(() => PrintDeliveryOutbox.Deliver(manifest, checkpoint: phase => { if (phase == "publishing") throw new IOException("kill before rename"); }), "Publishing fixture failed.");
        var job = Read(manifest); Check(job.State == PrintDeliveryOutbox.Publishing, "Barrier was not durable before rename.");
        Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Unknown publish must require queue check, not retry.");
        Check(Directory.GetFiles(job.Folder, "*.pdf").Length == 0, "Unknown publishing was automatically completed.");
    }

    private static void Conflict()
    {
        string manifest = Job("name-conflict"); var job = Read(manifest);
        string target = PrintDeliveryOutbox.Target(job); File.WriteAllText(target, "another customer's PDF");
        Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Different target must be rejected.");
        Check(File.ReadAllText(target) == "another customer's PDF", "Conflicting target overwritten.");
        Check(Read(manifest).Attempts == 0 && File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Conflict mutated/lost payload."); NoDuplicates(job);
    }

    private static void CorruptPayload()
    {
        string manifest = Job("corruption"); var job = Read(manifest);
        byte[] bytes = File.ReadAllBytes(PrintDeliveryOutbox.Payload(manifest)); bytes[10] ^= 0x20;
        File.WriteAllBytes(PrintDeliveryOutbox.Payload(manifest), bytes); // Same size, changed hash.
        Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Hash mismatch accepted.");
        Check(Directory.GetFiles(job.Folder, "*.pdf").Length == 0 && Read(manifest).State == PrintDeliveryOutbox.Copying, "Corruption reached the printer.");
        Check(File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Hash rejection lost the source PDF.");
    }

    private static void ShortPayload()
    {
        string manifest = Job("short-source"); var job = Read(manifest);
        using (var stream = new FileStream(PrintDeliveryOutbox.Payload(manifest), FileMode.Open, FileAccess.Write)) stream.SetLength(job.Bytes - 1);
        Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Short source byte count accepted.");
        Check(Directory.GetFiles(job.Folder, "*.pdf").Length == 0 && Read(manifest).State == PrintDeliveryOutbox.Copying, "Short source was published.");
    }

    private static void SinglePassCopy()
    {
        string manifest = Job("single-pass"); var job = Read(manifest);
        // Cross several stream buffers and independently calculate the expected
        // digest. The destination is exclusively locked after copying: any
        // validation that rereads its contents before publish will fail.
        var expected = new byte[2 * 1024 * 1024 + 379];
        new Random(103).NextBytes(expected);
        File.WriteAllBytes(PrintDeliveryOutbox.Payload(manifest), expected);
        using (var hash = SHA256.Create()) job.Sha256 = BitConverter.ToString(hash.ComputeHash(expected)).Replace("-", "").ToLowerInvariant();
        job.Bytes = expected.Length; PrintDeliveryOutbox.Save(manifest, job);
        FileStream denyDestinationReads = null; bool copied = false, publishing = false;
        try
        {
            PrintDeliveryOutbox.Deliver(manifest, checkpoint: phase => {
                if (phase == "copied")
                {
                    copied = true;
                    string partial = Path.Combine(job.Folder, ".Vanya-print-" + job.Id + ".partial");
                    denyDestinationReads = new FileStream(partial, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    // The receipt validates the bytes actually copied, not a
                    // subsequent second read of either source or destination.
                    File.WriteAllText(PrintDeliveryOutbox.Payload(manifest), "changed after the complete copy");
                }
                if (phase == "publishing")
                {
                    publishing = true;
                    Check(denyDestinationReads != null, "Missing no-remote-reread test marker.");
                    denyDestinationReads.Dispose(); denyDestinationReads = null;
                }
            });
        }
        finally { denyDestinationReads?.Dispose(); }
        Check(copied && publishing && Read(manifest).State == PrintDeliveryOutbox.Delivered, "Single-pass copy did not publish.");
        Check(expected.SequenceEqual(File.ReadAllBytes(PrintDeliveryOutbox.Target(job))), "Multi-buffer source hash/count copy changed bytes.");
        NoDuplicates(job);
    }

    private static void ExclusiveWorker()
    {
        string manifest = Job("exclusive");
        using (var locked = new FileStream(manifest + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Fails(() => PrintDeliveryOutbox.Deliver(manifest), "Concurrent worker obtained same job.");
        Check(Read(manifest).Attempts == 0, "Concurrent worker changed the journal.");
        PrintDeliveryOutbox.Deliver(manifest); NoDuplicates(Read(manifest));
    }

    private static void Validation()
    {
        string manifest = Job("validation");
        var job = Read(manifest); string root = Path.GetDirectoryName(Path.GetDirectoryName(manifest));
        Fails(() => PrintDeliveryOutbox.Create(root, Guid.NewGuid().ToString("N"), PrintDeliveryOutbox.Payload(manifest), "../escape.pdf", job.Folder, 1, 1, 0, null), "Filename traversal accepted.");
        Fails(() => PrintDeliveryOutbox.Create(root, job.Id, PrintDeliveryOutbox.Payload(manifest), job.Name, job.Folder, 1, 1, 0, null), "Existing job overwritten.");
        File.WriteAllText(manifest + ".tmp", "interrupted atomic journal write");
        Check(Read(manifest).State == PrintDeliveryOutbox.Ready, "Atomic temp replaced valid journal.");
        job.Schema = 99; PrintDeliveryOutbox.Save(manifest, job);
        Fails(() => Read(manifest), "Unsupported journal schema accepted.");
    }

    private static void WorkerProtocol(string exe)
    {
        string manifest = Job("worker-protocol");
        var sent = RunWorker(exe, manifest);
        Check(sent.ContainsKey("Available") && Convert.ToBoolean(sent["Available"]), "New worker action failed: " + (sent.ContainsKey("Message") ? sent["Message"] : "no message"));
        var job = Read(manifest); Check(job.State == PrintDeliveryOutbox.Delivered, "Worker did not commit receipt before reply.");
        Check(!File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Worker kept a large delivered PDF instead of its receipt.");
        Check(Convert.ToString(sent["Path"]) == PrintDeliveryOutbox.Target(job) && Convert.ToInt64(sent["Bytes"]) == job.Bytes, "Worker reply metadata differs.");
        File.Delete(PrintDeliveryOutbox.Target(job));
        sent = RunWorker(exe, manifest);
        Check(Convert.ToBoolean(sent["Available"]) && !File.Exists(PrintDeliveryOutbox.Target(job)), "Worker duplicated an already consumed job.");
        manifest = Job("worker-error", false);
        var failed = RunWorker(exe, manifest);
        Check(!Convert.ToBoolean(failed["Available"]) && !String.IsNullOrEmpty(Convert.ToString(failed["Message"])), "Worker failed to return delivery error.");
        Check(Read(manifest).State == PrintDeliveryOutbox.Ready && File.Exists(PrintDeliveryOutbox.Payload(manifest)), "Worker deleted PDF on error.");
    }

    private static Dictionary<string, object> RunWorker(string exe, string manifest)
    {
        var serializer = new JavaScriptSerializer();
        var start = new ProcessStartInfo(exe, "--connectivity-worker") { UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (var worker = Process.Start(start))
        {
            var output = worker.StandardOutput.ReadToEndAsync(); var errors = worker.StandardError.ReadToEndAsync();
            worker.StandardInput.Write(Convert.ToBase64String(Encoding.UTF8.GetBytes(serializer.Serialize(new { action = "deliver-print-job", manifest }))));
            worker.StandardInput.Close();
            if (!worker.WaitForExit(10000)) { worker.Kill(); throw new Exception("Local worker test timed out."); }
            Check(worker.ExitCode == 0, "Worker exited abnormally.");
            string progress = errors.GetAwaiter().GetResult();
            if (progress.Length != 0) Check(progress.Contains("PROGRESS:PDF готов. Передаю в папку печати…"), "Worker progress text lost its Unicode encoding.");
            return serializer.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(output.GetAwaiter().GetResult().Trim())));
        }
    }
}
