using System.Diagnostics;
using System.Globalization;
using Benson.Core.Models;
using Benson.Linux.Platform.Tools;

namespace Benson.Linux.Platform.Vision;

/// <summary>
/// Optional on-device OCR through the tesseract command (package tesseract-ocr). Used for text search on
/// screen, OCR click targets and the Privacy Shield secret scan. Without it those features fall back to
/// accessibility text and the screenshot.
/// </summary>
internal static class TesseractOcr
{
    private static readonly string[] Candidates = ["/usr/bin/tesseract", "/usr/local/bin/tesseract"];
    private static readonly Lazy<string?> Binary = new(() => Candidates.FirstOrDefault(File.Exists));

    public static bool IsAvailable => Binary.Value is not null;

    // Small text is read far better at twice the size. On larger screens than this, text is large already.
    private const int LargeScreen = 2600;
    // What is read with less certainty is mostly a picture. Long words are kept: no picture looks like one, but keys and passwords
    // are in no dictionary and always read with little certainty.
    private const float Unsure = 20;
    private const int LongWord = 8;

    // Until it has loaded what it knows, Tesseract needs about 50 ms, longer than to read a line. These have, and wait for a picture.
    private static readonly Queue<Process> Waiting = new();
    private static readonly Timer EndUnused = new(_ => EndWaiting());
    private const int UnusedMs = 15_000;
    private static int _starting;

    /// <summary>Sees to it that so many are ready to read. Those that nobody needs end after a while.</summary>
    public static void Prepare(int count)
    {
        if (Binary.Value is null) return;
        EndUnused.Change(UnusedMs, Timeout.Infinite);
        lock (Waiting)
            if (Waiting.Count >= count) return;
        if (Interlocked.Exchange(ref _starting, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    lock (Waiting)
                        if (Waiting.Count >= count) return;
                    if (Start() is not { } reader) return;
                    lock (Waiting) Waiting.Enqueue(reader);
                }
            }
            finally { Volatile.Write(ref _starting, 0); }
        });
    }

    private static void EndWaiting()
    {
        lock (Waiting)
            while (Waiting.TryDequeue(out var reader)) End(reader);
    }

    private static Process? Start()
    {
        if (Binary.Value is not { } exe) return null;
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        // The writing is always darker than its ground here, so Tesseract need not try it the other way round.
        foreach (var a in (string[])["stdin", "stdout", "--psm", "11", "-c", "tessedit_do_invert=0", "tsv"]) psi.ArgumentList.Add(a);
        ProcessRunner.ScrubEnvironment(psi);
        // Several threads of one Tesseract mostly wait for each other. Several of them side by side do not.
        psi.Environment["OMP_THREAD_LIMIT"] = "1";
        try { return Process.Start(psi); }
        catch { return null; }
    }

    private static void End(Process reader)
    {
        try { if (!reader.HasExited) reader.Kill(entireProcessTree: true); } catch { }
        reader.Dispose();
    }

    /// <summary>Reads a part of a picture. The lines lie in that part, from 0 to 1.</summary>
    public static async Task<List<OcrLine>?> RecognizeAsync(Ink picture, RectI part, TimeSpan timeout, CancellationToken ct)
    {
        if (Binary.Value is null || part.Width < 8 || part.Height < 8) return null;
        int scale = picture.Width > LargeScreen ? 1 : 2;
        byte[] pgm = picture.ToPgm(part, scale);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        string? tsv = null;
        // One that has waited may have been ended by the system meanwhile.
        if (TakeWaiting() is { } ready) tsv = await ReadWithAsync(ready, pgm, linked.Token).ConfigureAwait(false);
        if (tsv is null && !linked.IsCancellationRequested && Start() is { } reader) tsv = await ReadWithAsync(reader, pgm, linked.Token).ConfigureAwait(false);
        return tsv is null ? null : ParseTsv(tsv, part.Width * scale, part.Height * scale);
    }

    private static Process? TakeWaiting()
    {
        lock (Waiting)
        {
            while (Waiting.TryDequeue(out var reader))
            {
                if (!reader.HasExited) return reader;
                reader.Dispose();
            }
            return null;
        }
    }

    private static async Task<string?> ReadWithAsync(Process reader, byte[] picture, CancellationToken ct)
    {
        try
        {
            var readOut = reader.StandardOutput.ReadToEndAsync(ct);
            var readErr = reader.StandardError.ReadToEndAsync(ct);
            await reader.StandardInput.BaseStream.WriteAsync(picture, ct).ConfigureAwait(false);
            reader.StandardInput.Close();
            await reader.WaitForExitAsync(ct).ConfigureAwait(false);
            string tsv = await readOut.ConfigureAwait(false);
            _ = await readErr.ConfigureAwait(false);
            return reader.ExitCode == 0 ? tsv : null;
        }
        catch { return null; }
        finally { End(reader); }
    }

    /// <summary>
    /// Groups tesseract TSV words (level 5) into lines with bounds normalized to the image (0..1),
    /// the format the shared Privacy Shield and OCR targeting code expects.
    /// </summary>
    public static List<OcrLine> ParseTsv(string tsv, int imageWidth, int imageHeight)
    {
        var lines = new List<OcrLine>();
        if (string.IsNullOrEmpty(tsv) || imageWidth <= 0 || imageHeight <= 0) return lines;
        double invW = 1.0 / imageWidth, invH = 1.0 / imageHeight;
        var groups = new Dictionary<(int, int, int, int), List<(string Text, double L, double T, double W, double H, float Conf)>>();
        var order = new List<(int, int, int, int)>();

        foreach (var raw in tsv.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith("level", StringComparison.Ordinal)) continue;
            var f = line.Split('\t');
            if (f.Length < 12 || f[0] != "5") continue;
            string text = f[11].Trim();
            if (text.Length == 0) continue;
            if (!int.TryParse(f[1], out int page) || !int.TryParse(f[2], out int block) ||
                !int.TryParse(f[3], out int par) || !int.TryParse(f[4], out int ln)) continue;
            if (!double.TryParse(f[6], NumberStyles.Float, CultureInfo.InvariantCulture, out double left) ||
                !double.TryParse(f[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double top) ||
                !double.TryParse(f[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
                !double.TryParse(f[9], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)) continue;
            float conf = float.TryParse(f[10], NumberStyles.Float, CultureInfo.InvariantCulture, out float c) ? c : -1f;
            if (conf is >= 0 and < Unsure && text.Length < LongWord) continue;
            var key = (page, block, par, ln);
            if (!groups.TryGetValue(key, out var list))
            {
                list = new();
                groups[key] = list;
                order.Add(key);
            }
            list.Add((text, left, top, w, h, conf));
        }

        foreach (var key in order)
        {
            var words = groups[key];
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            var ocrWords = new List<OcrWord>(words.Count);
            float confSum = 0;
            int confCount = 0;
            foreach (var wd in words)
            {
                double nx = Math.Clamp(wd.L * invW, 0, 1), ny = Math.Clamp(wd.T * invH, 0, 1);
                double nw = Math.Clamp(wd.W * invW, 0, 1 - nx), nh = Math.Clamp(wd.H * invH, 0, 1 - ny);
                ocrWords.Add(new OcrWord(wd.Text, new RectD(nx, ny, nw, nh)));
                minX = Math.Min(minX, nx); minY = Math.Min(minY, ny);
                maxX = Math.Max(maxX, nx + nw); maxY = Math.Max(maxY, ny + nh);
                if (wd.Conf >= 0) { confSum += wd.Conf; confCount++; }
            }
            if (maxX <= minX || maxY <= minY) continue;
            string lineText = string.Join(" ", words.Select(wd => wd.Text));
            float confidence = confCount > 0 ? Math.Clamp(confSum / confCount / 100f, 0f, 1f) : 0.8f;
            lines.Add(new OcrLine(lineText, new RectD(minX, minY, maxX - minX, maxY - minY), confidence, ocrWords));
        }
        return lines;
    }
}
