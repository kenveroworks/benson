using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.Vision;
using Benson.Core.Watching;
using SkiaSharp;

namespace Benson.Linux.Platform.Vision;

/// <summary>Benson's own windows, so screenshots can leave them out.</summary>
internal interface IOwnWindowsProvider
{
    /// <summary>Rectangles of Benson's visible opaque windows (top bar, reply card, settings) in global coordinates.</summary>
    IReadOnlyList<RectD> OwnWindowRects();
    /// <summary>Makes Benson's windows invisible for one screenshot. Returns null when that is not possible (no compositor).</summary>
    Task<IAsyncDisposable?> HideForCaptureAsync(CancellationToken ct);
}

/// <summary>
/// Benson's eyes on Linux: a live low-rate frame buffer for change detection, Privacy-Shield-masked JPEG
/// screenshots for the model, ROI hashes, luminance, OCR (tesseract) and the 10-second screen history.
/// Mirrors the Windows engine; the frame source is X11 or the Wayland ScreenCast portal.
/// </summary>
internal sealed class LinuxScreenVisionEngine : IScreenVisionEngine
{
    private const int IdleIntervalMs = 500;
    private const int ActiveIntervalMs = 83;
    private const int WordsUnusedMs = 60_000;
    private static readonly TimeSpan ReadingLimit = TimeSpan.FromSeconds(3);
    // Never the whole computer: the app that is being used needs the rest.
    private static readonly int Readers = Math.Clamp(Environment.ProcessorCount * 3 / 4, 1, 6);

    private readonly IFrameSource _source;
    private readonly Func<IReadOnlySet<string>, IReadOnlyList<RectD>> _partsToPaintOver;
    private readonly Func<IReadOnlySet<string>, string?> _inTheWay;
    private readonly object _lock = new();
    private readonly FrameBufferSlot _latestFrame = new();

    private IOwnWindowsProvider? _ownWindows;
    private Func<PointD?>? _cursorProvider;
    private Func<RectD?>? _frontWindowRect;
    private Func<bool>? _frontmostIsSelfOrBlocked;

    private CancellationTokenSource? _liveCts;
    private bool _isActingHighFps;
    private int _settleHighFpsCount;
    private HashSet<string> _excludedApps = new(StringComparer.OrdinalIgnoreCase);

    private int _latestWidth, _latestHeight, _latestStride;
    private RectD _latestBounds = RectD.Empty;
    private ulong _latestDHash, _lastHash, _rawFrameSeq;
    private long _latestCapturedTickMs, _minValidTickMs;
    private bool _latestPrivacyShieldEnabled;
    private string _latestExcludedKey = string.Empty;
    private long _invalidationGen;
    private readonly ScreenText _words = new((ink, part, ct) => TesseractOcr.RecognizeAsync(ink, part, ReadingLimit, ct), Readers);
    private (List<OcrLine> Lines, ulong DHash, RectD Bounds, long ReadAtMs)? _wordsOfLastFrame;
    private List<ScreenHistoryKeyframe> _historyRing = [];
    private double? _lastHistoryRecordedSec;
    private ulong? _lastHistoryDHash;
    private bool _disposed;

    /// <param name="partsToPaintOver">Where windows show that must not be in a picture, for the apps the user hides.</param>
    /// <param name="inTheWay">An app that must not be in a picture either, but whose window has no known place.</param>
    public LinuxScreenVisionEngine(IFrameSource source, Func<IReadOnlySet<string>, IReadOnlyList<RectD>> partsToPaintOver, Func<IReadOnlySet<string>, string?>? inTheWay = null)
    {
        _source = source;
        _partsToPaintOver = partsToPaintOver;
        _inTheWay = inTheWay ?? (static _ => null);
    }

    public string? InTheWayOfPictures(IReadOnlySet<string> excludedAppNames) => _inTheWay(excludedAppNames);

    public string SourceName => _source.Name;

    public void SetOwnWindowsProvider(IOwnWindowsProvider provider) => _ownWindows = provider;
    public void SetCursorProvider(Func<PointD?> provider) => _cursorProvider = provider;
    public void SetFrontWindowProvider(Func<RectD?> frontWindowRect, Func<bool> frontmostIsSelfOrBlocked)
    {
        _frontWindowRect = frontWindowRect;
        _frontmostIsSelfOrBlocked = frontmostIsSelfOrBlocked;
    }

    public bool HasPermission => _source.IsAvailable;

    public void StartLiveBuffer(bool includeSystemAudio = false, int systemAudioSeconds = 90, IReadOnlySet<string>? excludedAppNames = null)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (excludedAppNames is not null)
            {
                _excludedApps = new HashSet<string>(excludedAppNames, StringComparer.OrdinalIgnoreCase);
                _minValidTickMs = Environment.TickCount64 + 1;
                ClearCachedFramesLocked();
                ClearScreenHistoryLocked();
            }
            if (_liveCts is null || _liveCts.IsCancellationRequested)
            {
                _liveCts = new CancellationTokenSource();
                var ct = _liveCts.Token;
                _ = Task.Run(() => LiveCaptureLoopAsync(ct), ct);
            }
        }
    }

    public void StopLiveBuffer()
    {
        CancellationTokenSource? cts;
        lock (_lock)
        {
            cts = _liveCts;
            _liveCts = null;
            ClearCachedFramesLocked();
            ClearScreenHistoryLocked();
        }
        _words.Forget();
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    public void SetActingHighFps(bool high)
    {
        lock (_lock) _isActingHighFps = high;
    }

    public void InvalidateBuffer()
    {
        lock (_lock)
        {
            _minValidTickMs = Environment.TickCount64 + 1;
            ClearCachedFramesLocked();
        }
    }

    public void UpdateExcludedApps(IReadOnlySet<string> excludedAppNames)
    {
        lock (_lock)
        {
            _excludedApps = excludedAppNames is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(excludedAppNames, StringComparer.OrdinalIgnoreCase);
            _minValidTickMs = Environment.TickCount64 + 1;
            ClearCachedFramesLocked();
            ClearScreenHistoryLocked();
        }
        _words.Forget();
    }

    public void ClearScreenHistory()
    {
        lock (_lock) ClearScreenHistoryLocked();
    }

    public int ScreenHistoryCount
    {
        get { lock (_lock) return _historyRing.Count; }
    }

    private void ClearScreenHistoryLocked()
    {
        _historyRing.Clear();
        _lastHistoryRecordedSec = null;
        _lastHistoryDHash = null;
    }

    private void ClearCachedFramesLocked()
    {
        _latestFrame.Clear();
        _latestWidth = _latestHeight = _latestStride = 0;
        _latestBounds = RectD.Empty;
        _latestDHash = 0;
        _latestCapturedTickMs = 0;
        _latestPrivacyShieldEnabled = false;
        _latestExcludedKey = string.Empty;
        _wordsOfLastFrame = null;
        _invalidationGen++;
    }

    private static double NowMonotonicSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private HashSet<string> GetExcludedSnapshot()
    {
        lock (_lock) return [.. _excludedApps];
    }

    // A frame taken before a browser was hidden for a sensitive site (or shown again) never matches after.
    private static string ComputeExcludedKey(IReadOnlySet<string> excluded) =>
        (excluded is null || excluded.Count == 0
            ? string.Empty
            : string.Join(",", excluded.Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Length > 0).OrderBy(e => e, StringComparer.Ordinal)))
        + $"|s{Benson.Core.Security.SensitiveSiteGuard.Shared.Generation}";

    private RectD[] DisplayRects()
    {
        try { return _source.Displays().ToArray(); }
        catch { return []; }
    }

    private PointD? Cursor()
    {
        try { return _cursorProvider?.Invoke(); }
        catch { return null; }
    }

    private RectD? FrontRect()
    {
        try { return _frontWindowRect?.Invoke(); }
        catch { return null; }
    }

    /// <summary>
    /// Captures a region and masks what must never leave the machine: privacy-blocked app windows, and Benson's own
    /// windows (masked with a constant color so their animation never looks like screen activity). There is no picture
    /// while something can't be masked.
    /// </summary>
    private RawFrame? CaptureMasked(RectD region, IReadOnlySet<string> excluded, bool includePrivacyBlocked, bool maskOwnWindows, out int maskedWindows, byte[]? reuse = null)
    {
        maskedWindows = 0;
        IReadOnlyList<RectD> before = [];
        if (includePrivacyBlocked)
        {
            if (_inTheWay(excluded) is not null || ToPaintOver(excluded) is not { } parts) return null;
            before = parts;
        }
        var frame = _source.Capture(region, reuse);
        if (frame is null) return null;
        var boxes = new List<RectD>();
        if (includePrivacyBlocked)
        {
            // Something may have come to the front meanwhile, or gone.
            if (ToPaintOver(excluded) is not { } after) return null;
            foreach (var r in before.Union(after))
            {
                var inter = r.Intersect(frame.Bounds);
                if (inter.IsEmpty) continue;
                boxes.Add(new RectD(inter.X - frame.Bounds.X, inter.Y - frame.Bounds.Y, inter.Width, inter.Height));
                maskedWindows++;
            }
        }
        if (maskOwnWindows && _ownWindows is { } own)
        {
            foreach (var r in own.OwnWindowRects())
            {
                var inter = r.Intersect(frame.Bounds);
                if (!inter.IsEmpty) boxes.Add(new RectD(inter.X - frame.Bounds.X, inter.Y - frame.Bounds.Y, inter.Width, inter.Height));
            }
        }
        if (boxes.Count > 0) Imaging.FillRectsBgra(frame.Bgra, frame.Width, frame.Height, frame.Stride, boxes);
        return frame;
    }

    private IReadOnlyList<RectD>? ToPaintOver(IReadOnlySet<string> excluded)
    {
        try { return _partsToPaintOver(excluded); }
        catch { return null; }
    }

    public ulong CurrentRingHash()
    {
        lock (_lock) return _latestDHash != 0 ? _latestDHash : _lastHash;
    }

    public ScreenPrint? TakePrint()
    {
        try
        {
            var displays = DisplayRects();
            if (displays.Length == 0) return null;
            byte[]? reuse = Interlocked.Exchange(ref _printBuffer, null);
            var bounds = displays[VisionMath.SelectDisplayIndex(displays, FrontRect(), Cursor())];
            if (CaptureMasked(bounds, GetExcludedSnapshot(), includePrivacyBlocked: true, maskOwnWindows: true, out _, reuse) is not { } frame) return null;
            var own = _ownWindows?.OwnWindowRects();
            var print = ScreenPrint.Of(frame.Bgra, frame.Width, frame.Height, frame.Stride, frame.Bounds, own);
            var moved = print is not null && _lastPrint is { } last ? print.MovedSince(last) : null;
            _lastPrint = print;
            // The next look only waits for the screen to rest, and it needs the words.
            if (_readsAhead) TesseractOcr.Prepare(Math.Max(Readers, ScreenText.MostParts));
            if (!_readsAhead || !_words.ReadAhead(frame, moved, own)) _printBuffer = frame.Bgra;
            return print;
        }
        catch { return null; }
    }

    private byte[]? _printBuffer;
    private ScreenPrint? _lastPrint;
    private volatile bool _readsAhead = TesseractOcr.IsAvailable;

    public double? RegionLuminance(RectD logicalRect)
    {
        if (logicalRect.IsEmpty) return null;
        byte[]? bgra;
        int w, h, stride;
        RectD bounds;
        bool cachedPrivacy;
        string cachedKey, currentKey;
        lock (_lock)
        {
            bgra = _latestFrame.Share();
            w = _latestWidth; h = _latestHeight; stride = _latestStride;
            bounds = _latestBounds;
            cachedPrivacy = _latestPrivacyShieldEnabled;
            cachedKey = _latestExcludedKey;
            currentKey = ComputeExcludedKey(_excludedApps);
        }
        if (bgra is not null && cachedPrivacy && string.Equals(cachedKey, currentKey, StringComparison.Ordinal) &&
            w > 0 && h > 0 && bounds.Intersects(logicalRect))
        {
            var inter = bounds.Intersect(logicalRect);
            var roi = new RectI((int)Math.Floor(inter.X - bounds.X), (int)Math.Floor(inter.Y - bounds.Y),
                Math.Max(1, (int)Math.Ceiling(inter.Width)), Math.Max(1, (int)Math.Ceiling(inter.Height)));
            return VisionMath.ComputeRegionLuminanceBgra(bgra, w, h, stride, roi);
        }
        var region = new RectD(Math.Floor(logicalRect.X), Math.Floor(logicalRect.Y),
            Math.Clamp(Math.Ceiling(logicalRect.Width), 1, 640), Math.Clamp(Math.Ceiling(logicalRect.Height), 1, 640));
        var frame = CaptureMasked(region, GetExcludedSnapshot(), includePrivacyBlocked: true, maskOwnWindows: true, out _);
        if (frame is null) return null;
        return VisionMath.ComputeRegionLuminanceBgra(frame.Bgra, frame.Width, frame.Height, frame.Stride, new RectI(0, 0, frame.Width, frame.Height));
    }

    public async Task<byte[]?> TakePictureAsync(CancellationToken ct = default)
    {
        var displays = DisplayRects();
        if (displays.Length == 0) return null;
        var screen = displays[VisionMath.SelectDisplayIndex(displays, FrontRect(), Cursor())];
        IAsyncDisposable? hidden = null;
        try
        {
            try { if (_ownWindows is { } own) hidden = await own.HideForCaptureAsync(ct).ConfigureAwait(false); }
            catch { hidden = null; }
            if (CaptureMasked(screen, GetExcludedSnapshot(), includePrivacyBlocked: false, maskOwnWindows: hidden is null, out _) is not { } frame) return null;
            using var bmp = Imaging.ToBitmap(frame.Bgra, frame.Width, frame.Height, frame.Stride);
            return Imaging.EncodePng(bmp);
        }
        finally
        {
            try { if (hidden is not null) await hidden.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    // ---------------- one window by itself ----------------

    public string? WhyNoWindowPictures => _source.WhyNoWindowPictures;

    public Task<WindowLook> LookAtAsync(IntPtr window, CancellationToken ct = default) => Task.Run(() => _source.LookAt((nuint)(long)window), ct);

    public async Task<byte[]> ForAIAsync(WindowPicture picture, bool hidesSecrets, CancellationToken ct = default)
    {
        int w = picture.Width, h = picture.Height;
        var frame = new RawFrame { Bgra = picture.Pixels.ToArray(), Width = w, Height = h, Stride = picture.Stride, Bounds = new RectD(0, 0, w, h) };
        using var whole = Imaging.ToBitmap(frame.Bgra, w, h, frame.Stride);
        if (hidesSecrets && TesseractOcr.IsAvailable &&
            await TesseractOcr.RecognizeAsync(Ink.Of(frame, Readers), new RectI(0, 0, w, h), ReadingLimit, ct).ConfigureAwait(false) is { Count: > 0 } lines)
        {
            Imaging.FillRects(whole, PrivacyRedactor.ComputeSecretRedactionBoxes(lines, w, h));
        }
        double scale = (double)WindowPicture.LongestSideForAI / Math.Max(w, h);
        if (scale >= 1) return Imaging.EncodeJpeg(whole, ScreenshotPolicy.StandardJpegQuality);
        using var small = Imaging.Resize(whole, (int)Math.Round(w * scale), (int)Math.Round(h * scale));
        return Imaging.EncodeJpeg(small, ScreenshotPolicy.StandardJpegQuality);
    }

    public byte[]? Cut(byte[] jpeg, RectI part)
    {
        using var screen = Imaging.Decode(jpeg);
        if (screen is null) return null;
        var area = SKRectI.Intersect(new SKRectI(part.X, part.Y, part.Right, part.Bottom), new SKRectI(0, 0, screen.Width, screen.Height));
        if (area.Width < 1 || area.Height < 1) return null;
        using var cut = new SKBitmap();
        return screen.ExtractSubset(cut, area) ? Imaging.EncodeJpeg(cut, ScreenshotPolicy.StandardJpegQuality) : null;
    }

    public byte[]? InGrey(byte[] jpeg, int width, int height)
    {
        using var screen = Imaging.Decode(jpeg);
        if (screen is null) return null;
        using var small = Imaging.Resize(screen, width, height);
        var grey = new byte[width * height];
        for (int i = 0; i < grey.Length; i++)
        {
            var dot = small.GetPixel(i % width, i / width);
            grey[i] = (byte)((dot.Red * 77 + dot.Green * 150 + dot.Blue * 29) >> 8);
        }
        return grey;
    }

    public async Task<CapturedFrame> CaptureActiveContextAsync(
        bool preferActiveWindow = false,
        int? frontmostPid = null,
        PointD? cursorGlobalPoint = null,
        bool privacyShieldEnabled = true,
        IReadOnlySet<string>? excludedAppNames = null,
        IReadOnlyList<RectD>? secureFieldGlobalRects = null,
        int maxWidth = 1280,
        int jpegQuality = 65,
        PointD? retinaCropCenter = null,
        SizeD? retinaCropSize = null,
        PointD? retryMarkerLogical = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        ct.ThrowIfCancellationRequested();

        IReadOnlySet<string> excluded = excludedAppNames ?? GetExcludedSnapshot();
        string excludedKey = ComputeExcludedKey(excluded);
        int quality = Math.Clamp(jpegQuality, 20, 95);
        int maxLongEdge = Math.Max(2560, ScreenshotPolicy.HighResMaxLongEdge);
        int targetMaxW = Math.Clamp(maxWidth, 320, maxLongEdge);

        RectD[] displays = DisplayRects();
        if (displays.Length == 0)
            return new CapturedFrame([], RectD.Empty, SizeD.Zero, 0UL, (int)sw.ElapsedMilliseconds, false, 0);

        bool frontBlocked = _frontmostIsSelfOrBlocked?.Invoke() ?? false;
        RectD? activeRect = FrontRect();
        RectD captureRect;
        bool isWindowCrop = false;
        if (retinaCropCenter is { } cropCenter)
        {
            int dIdx = VisionMath.SelectDisplayIndex(displays, null, cropCenter);
            captureRect = VisionMath.ClampRetinaCrop(displays[dIdx], cropCenter, retinaCropSize ?? new SizeD(640, 640));
            if (captureRect.IsEmpty) captureRect = displays[dIdx];
            isWindowCrop = true;
        }
        else if (preferActiveWindow && !frontBlocked && activeRect is { Width: >= 200, Height: >= 140 } wr)
        {
            captureRect = wr;
            isWindowCrop = true;
        }
        else
        {
            int dIdx = VisionMath.SelectDisplayIndex(displays, activeRect, cursorGlobalPoint);
            captureRect = displays[dIdx];
        }

        long captureStartTick = Environment.TickCount64;
        long invGenAtStart;
        lock (_lock) invGenAtStart = _invalidationGen;

        // Benson's own windows are hidden for this one frame when the compositor allows it; otherwise masked.
        RawFrame? raw;
        int maskedWindows;
        IAsyncDisposable? hidden = null;
        try
        {
            if (_ownWindows is { } own)
            {
                try { hidden = await own.HideForCaptureAsync(ct).ConfigureAwait(false); }
                catch { hidden = null; }
            }
            raw = CaptureMasked(captureRect, excluded, privacyShieldEnabled, maskOwnWindows: hidden is null, out maskedWindows);
        }
        finally
        {
            if (hidden is not null)
            {
                try { await hidden.DisposeAsync().ConfigureAwait(false); } catch { }
            }
        }

        var logicalBounds = raw?.Bounds ?? captureRect;
        if (raw is null)
            return new CapturedFrame([], logicalBounds, SizeD.Zero, 0UL, (int)sw.ElapsedMilliseconds, isWindowCrop, maskedWindows);

        ulong dHash = VisionMath.ComputeDHashBgra(raw.Bgra, raw.Width, raw.Height, raw.Stride);
        lock (_lock)
        {
            if (captureStartTick >= _minValidTickMs)
            {
                _lastHash = dHash;
                if (!isWindowCrop)
                {
                    _latestFrame.Publish(raw.Bgra, shared: true);
                    _latestWidth = raw.Width;
                    _latestHeight = raw.Height;
                    _latestStride = raw.Stride;
                    _latestBounds = logicalBounds;
                    _latestDHash = dHash;
                    _latestCapturedTickMs = Environment.TickCount64;
                    _latestPrivacyShieldEnabled = privacyShieldEnabled;
                    _latestExcludedKey = excludedKey;
                    _rawFrameSeq++;
                }
            }
        }

        int redactedCount = maskedWindows;
        var extraBoxes = new List<RectD>();
        if (privacyShieldEnabled && secureFieldGlobalRects is { Count: > 0 })
        {
            const double padX = 6.0, padY = 4.0;
            foreach (var sr in secureFieldGlobalRects)
            {
                if (!logicalBounds.Intersects(sr)) continue;
                double x = Math.Max(0.0, sr.X - logicalBounds.X - padX);
                double y = Math.Max(0.0, sr.Y - logicalBounds.Y - padY);
                double right = Math.Min(raw.Width, sr.Right - logicalBounds.X + padX);
                double bottom = Math.Min(raw.Height, sr.Bottom - logicalBounds.Y + padY);
                if (right > x && bottom > y) extraBoxes.Add(new RectD(x, y, right - x, bottom - y));
            }
            redactedCount += extraBoxes.Count;
        }

        // The picture is made while its words are read. Only when a secret is among them is it made again, with that covered.
        RectD[] knownBoxes = [.. extraBoxes];
        var encoding = Task.Run(() => Encode(knownBoxes), ct);
        _readsAhead = privacyShieldEnabled && TesseractOcr.IsAvailable;
        if (_readsAhead && !ct.IsCancellationRequested)
        {
            var lines = await _words.ReadAsync(raw, ct).ConfigureAwait(false);
            lock (_lock)
            {
                if (lines is not null && _invalidationGen == invGenAtStart && dHash != 0) _wordsOfLastFrame = (lines, dHash, logicalBounds, Environment.TickCount64);
            }
            if (lines is { Count: > 0 })
            {
                var secretBoxes = PrivacyRedactor.ComputeSecretRedactionBoxes(lines, raw.Width, raw.Height);
                if (secretBoxes.Count > 0)
                {
                    redactedCount += secretBoxes.Count;
                    encoding = Task.FromResult(Encode([.. knownBoxes, .. secretBoxes]));
                }
            }
        }

        return await encoding.ConfigureAwait(false) with { RedactedCount = redactedCount, CaptureMs = (int)sw.ElapsedMilliseconds };

        CapturedFrame Encode(RectD[] boxes)
        {
            using var bmp = Imaging.ToBitmap(raw.Bgra, raw.Width, raw.Height, raw.Stride);
            if (boxes.Length > 0) Imaging.FillRects(bmp, boxes);

            int encW = raw.Width, encH = raw.Height;
            SKBitmap target = bmp;
            SKBitmap? scaled = null;
            try
            {
                double scale = retinaCropCenter is not null ? VisionMath.CloseUpScale(raw.Width, raw.Height) : Math.Min(1, Math.Min((double)targetMaxW / raw.Width, (double)maxLongEdge / raw.Height));
                if (scale != 1)
                {
                    encW = Math.Max(1, (int)Math.Round(raw.Width * scale));
                    encH = Math.Max(1, (int)Math.Round(raw.Height * scale));
                    scaled = Imaging.Resize(bmp, encW, encH);
                    target = scaled;
                }

                PointD? retryInImg = null;
                if (retryMarkerLogical is { } retryPt && logicalBounds.Contains(retryPt))
                {
                    retryInImg = new PointD((retryPt.X - logicalBounds.X) / logicalBounds.Width * encW, (retryPt.Y - logicalBounds.Y) / logicalBounds.Height * encH);
                    using var canvas = new SKCanvas(target);
                    Imaging.DrawRetryCrosshair(canvas, retryInImg.Value);
                }

                PointD? cursorInImg = null;
                if (cursorGlobalPoint is { } cur && logicalBounds.Contains(cur))
                    cursorInImg = new PointD((cur.X - logicalBounds.X) / logicalBounds.Width * encW, (cur.Y - logicalBounds.Y) / logicalBounds.Height * encH);

                return new CapturedFrame(Imaging.EncodeJpeg(target, quality), logicalBounds, new SizeD(encW, encH), dHash, 0, isWindowCrop, 0, cursorInImg, retryInImg);
            }
            finally
            {
                scaled?.Dispose();
            }
        }
    }

    public Task<CapturedFrame> ApplyMasksAndReencodeAsync(
        CapturedFrame baseFrame,
        IReadOnlyList<RectD> extraBlockedLogicalRects,
        IReadOnlyList<SoMBadge>? badges = null,
        PointD? retryMarkerLogical = null,
        int jpegQuality = 65,
        CancellationToken ct = default)
    {
        bool hasMasks = extraBlockedLogicalRects is { Count: > 0 };
        bool hasBadges = badges is { Count: > 0 };
        bool hasRetry = retryMarkerLogical.HasValue && baseFrame.LogicalBounds.Contains(retryMarkerLogical.Value);
        if ((!hasMasks && !hasBadges && !hasRetry) || baseFrame.JpegData.Length == 0 || baseFrame.LogicalBounds.IsEmpty)
            return Task.FromResult(baseFrame);

        ct.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();
        using var decoded = Imaging.Decode(baseFrame.JpegData);
        if (decoded is null) return Task.FromResult(baseFrame);
        using var canvasBmp = decoded.Copy(SKColorType.Bgra8888) ?? decoded;
        int addedMasks = 0;
        PointD? retryInImg = baseFrame.RetryMarkerInImage;
        using (var canvas = new SKCanvas(canvasBmp))
        {
            double sx = canvasBmp.Width / baseFrame.LogicalBounds.Width;
            double sy = canvasBmp.Height / baseFrame.LogicalBounds.Height;
            if (hasMasks)
            {
                using var paint = new SKPaint { Color = Imaging.MaskColor, Style = SKPaintStyle.Fill };
                foreach (var r in extraBlockedLogicalRects)
                {
                    if (!baseFrame.LogicalBounds.Intersects(r)) continue;
                    canvas.DrawRect((float)((r.X - baseFrame.LogicalBounds.X) * sx), (float)((r.Y - baseFrame.LogicalBounds.Y) * sy),
                        (float)Math.Max(1, r.Width * sx), (float)Math.Max(1, r.Height * sy), paint);
                    addedMasks++;
                }
            }
            if (hasBadges && badges is not null)
                Imaging.DrawBadges(canvas, badges, baseFrame.LogicalBounds, canvasBmp.Width, canvasBmp.Height);
            if (hasRetry && retryMarkerLogical is { } rPt)
            {
                retryInImg = new PointD((rPt.X - baseFrame.LogicalBounds.X) * sx, (rPt.Y - baseFrame.LogicalBounds.Y) * sy);
                Imaging.DrawRetryCrosshair(canvas, retryInImg.Value);
            }
        }
        byte[] jpeg = Imaging.EncodeJpeg(canvasBmp, Math.Clamp(jpegQuality, 20, 95));
        byte[] bgra = Imaging.ToBgra(canvasBmp, out int bw, out int bh, out int bs);
        ulong dHash = VisionMath.ComputeDHashBgra(bgra, bw, bh, bs);
        return Task.FromResult(baseFrame with
        {
            JpegData = jpeg,
            EncodedSize = new SizeD(canvasBmp.Width, canvasBmp.Height),
            DHash = dHash,
            CaptureMs = baseFrame.CaptureMs + (int)sw.ElapsedMilliseconds,
            RedactedCount = baseFrame.RedactedCount + addedMasks,
            RetryMarkerInImage = retryInImg
        });
    }

    public async Task WaitForScrollSettleAsync(int maxWaitMs = 380, CancellationToken ct = default)
    {
        int capMs = Math.Clamp(maxWaitMs, 0, 2000);
        if (capMs == 0) return;
        bool hasRing;
        ulong lastSeq, prevHash;
        lock (_lock)
        {
            hasRing = _liveCts is not null && !_liveCts.IsCancellationRequested;
            lastSeq = _rawFrameSeq;
            prevHash = _latestDHash;
            if (hasRing) _settleHighFpsCount++;
        }
        try
        {
            int initialDelay = Math.Min(100, capMs);
            await Task.Delay(initialDelay, ct).ConfigureAwait(false);
            if (!hasRing || initialDelay >= capMs) return;
            int elapsed = initialDelay, idleMs = 0;
            const int pollMs = 50;
            while (elapsed < capMs && !ct.IsCancellationRequested)
            {
                await Task.Delay(pollMs, ct).ConfigureAwait(false);
                elapsed += pollMs;
                ulong seq, hash;
                lock (_lock) { seq = _rawFrameSeq; hash = _latestDHash; }
                if (seq == lastSeq)
                {
                    idleMs += pollMs;
                    if (idleMs >= 140) return;
                    continue;
                }
                lastSeq = seq;
                idleMs = 0;
                if (hash != 0 && prevHash != 0 && VisionMath.HammingDistance(hash, prevHash) <= 2) return;
                if (hash != 0) prevHash = hash;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (hasRing)
            {
                lock (_lock) _settleHighFpsCount = Math.Max(0, _settleHighFpsCount - 1);
            }
        }
    }

    public IReadOnlyList<OcrLine>? CachedOcrLinesForFrame(ulong dHash, RectD logicalBounds)
    {
        if (dHash == 0 || logicalBounds.IsEmpty) return null;
        long now = Environment.TickCount64;
        lock (_lock)
        {
            return _wordsOfLastFrame is { } last && last.DHash == dHash && last.Bounds == logicalBounds && now - last.ReadAtMs < 30_000 ? last.Lines : null;
        }
    }

    private RawFrame? FreshOrRingFrame(bool privacyShieldEnabled, PointD? nearPoint, bool forceFresh)
    {
        byte[]? bgra;
        int w, h, stride;
        RectD bounds;
        long capturedAt;
        bool cachedPrivacy;
        string cachedKey;
        HashSet<string> excluded;
        string excludedKey;
        lock (_lock)
        {
            excluded = [.. _excludedApps];
            excludedKey = ComputeExcludedKey(excluded);
            bgra = _latestFrame.Share();
            w = _latestWidth; h = _latestHeight; stride = _latestStride;
            bounds = _latestBounds;
            capturedAt = _latestCapturedTickMs;
            cachedPrivacy = _latestPrivacyShieldEnabled;
            cachedKey = _latestExcludedKey;
        }
        bool fresh = !forceFresh && bgra is not null && cachedPrivacy == privacyShieldEnabled &&
                     string.Equals(cachedKey, excludedKey, StringComparison.Ordinal) && w > 0 && h > 0 &&
                     !bounds.IsEmpty && (Environment.TickCount64 - capturedAt) < 1200 &&
                     (nearPoint is not { } np || bounds.Contains(np));
        if (fresh)
            return new RawFrame { Bgra = bgra!, Width = w, Height = h, Stride = stride, Bounds = bounds };

        var displays = DisplayRects();
        if (displays.Length == 0) return null;
        int idx = VisionMath.SelectDisplayIndex(displays, FrontRect(), nearPoint ?? Cursor());
        return CaptureMasked(displays[idx], excluded, privacyShieldEnabled, maskOwnWindows: true, out _);
    }

    public async Task<OcrHit?> FindTextOnScreenAsync(string query, bool privacyShieldEnabled = true, PointD? nearPoint = null, bool accurate = false, CancellationToken ct = default)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0 || !TesseractOcr.IsAvailable) return null;
        if (FreshOrRingFrame(privacyShieldEnabled, nearPoint, forceFresh: false) is not { } frame) return null;
        if (await _words.ReadAsync(frame, ct).ConfigureAwait(false) is not { Count: > 0 } lines) return null;
        return PrivacyRedactor.SearchLines(lines, q, frame.Bounds, privacyShieldEnabled, nearPoint);
    }

    public async Task<IReadOnlyList<OcrTextTarget>> ExtractOcrTargetsAsync(bool privacyShieldEnabled = true, bool accurate = false, CancellationToken ct = default)
    {
        if (!TesseractOcr.IsAvailable) return Array.Empty<OcrTextTarget>();
        if (FreshOrRingFrame(privacyShieldEnabled, null, forceFresh: accurate) is not { } frame) return [];
        if (await _words.ReadAsync(frame, ct).ConfigureAwait(false) is not { Count: > 0 } lines) return [];
        var bounds = frame.Bounds;
        var targets = new List<OcrTextTarget>(lines.Count);
        foreach (var line in lines)
        {
            string text = (line.Text ?? string.Empty).Trim();
            if (text.Length == 0) continue;
            if (privacyShieldEnabled && PrivacyRedactor.ContainsSecret(text)) continue;
            double lx = bounds.X + line.NormalizedBounds.X * bounds.Width;
            double ly = bounds.Y + line.NormalizedBounds.Y * bounds.Height;
            double lw = line.NormalizedBounds.Width * bounds.Width;
            double lh = line.NormalizedBounds.Height * bounds.Height;
            if (lw < 1.0 || lh < 1.0) continue;
            var rect = new RectD(lx, ly, lw, lh);
            targets.Add(new OcrTextTarget(text, rect, rect.Center, line.Confidence));
        }
        return targets;
    }

    // System audio capture (the "audio ear") is not available on Linux yet.
    public short[] SnapshotSystemAudio16k(int? lastSeconds = null) => [];
    public void PurgeSystemAudio() { }

    private async Task LiveCaptureLoopAsync(CancellationToken ct)
    {
        byte[]? spare = null;
        bool isFirst = true;
        while (!ct.IsCancellationRequested)
        {
            var tick = Stopwatch.StartNew();
            try
            {
                var displays = DisplayRects();
                if (displays.Length > 0)
                {
                    int idx = VisionMath.SelectDisplayIndex(displays, FrontRect(), Cursor());
                    RectD bounds = displays[idx];
                    var excluded = GetExcludedSnapshot();
                    string excludedKey = ComputeExcludedKey(excluded);
                    long startTick = Environment.TickCount64;
                    byte[]? reuse = spare;
                    spare = null;
                    var frame = CaptureMasked(bounds, excluded, includePrivacyBlocked: true, maskOwnWindows: true, out _, reuse);
                    if (frame is not null)
                    {
                        // The user has begun to speak. By the time they are done, the words on screen are known.
                        bool isKept = isFirst && _readsAhead && _words.ReadAhead(frame, leftOut: _ownWindows?.OwnWindowRects());
                        isFirst = false;
                        ulong hash = VisionMath.ComputeDHashBgra(frame.Bgra, frame.Width, frame.Height, frame.Stride);
                        double nowSec = NowMonotonicSeconds();
                        bool record = false;
                        lock (_lock)
                        {
                            if (startTick >= _minValidTickMs && string.Equals(excludedKey, ComputeExcludedKey(_excludedApps), StringComparison.Ordinal))
                            {
                                _latestDHash = hash;
                                _lastHash = hash;
                                _rawFrameSeq++;
                                spare = _latestFrame.Publish(frame.Bgra, shared: isKept);
                                _latestWidth = frame.Width;
                                _latestHeight = frame.Height;
                                _latestStride = frame.Stride;
                                _latestBounds = frame.Bounds;
                                _latestCapturedTickMs = Environment.TickCount64;
                                _latestPrivacyShieldEnabled = true;
                                _latestExcludedKey = excludedKey;
                                if (ScreenHistoryPolicy.ShouldRecordKeyframe(_lastHistoryRecordedSec, _lastHistoryDHash, nowSec, hash))
                                {
                                    _lastHistoryRecordedSec = nowSec;
                                    _lastHistoryDHash = hash;
                                    record = true;
                                }
                            }
                        }
                        if (record)
                        {
                            var kf = EncodeHistoryKeyframe(frame, nowSec, hash, excludedKey);
                            if (kf is not null)
                            {
                                lock (_lock)
                                {
                                    if (!_disposed && string.Equals(excludedKey, ComputeExcludedKey(_excludedApps), StringComparison.Ordinal))
                                    {
                                        _historyRing.Add(kf);
                                        _historyRing = ScreenHistoryPolicy.PruneKeyframes(_historyRing, nowSec);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            _words.Forget(WordsUnusedMs);
            bool highFps;
            lock (_lock) highFps = _isActingHighFps || _settleHighFpsCount > 0;
            int targetMs = highFps ? ActiveIntervalMs : IdleIntervalMs;
            int sleepMs = Math.Max(15, targetMs - (int)tick.ElapsedMilliseconds);
            try { await Task.Delay(sleepMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private ulong QuickCaptureDisplayHash()
    {
        var displays = DisplayRects();
        if (displays.Length == 0) return 0UL;
        int idx = VisionMath.SelectDisplayIndex(displays, null, Cursor());
        var frame = CaptureMasked(displays[idx], GetExcludedSnapshot(), includePrivacyBlocked: true, maskOwnWindows: true, out _);
        if (frame is null) return 0UL;
        ulong hash = VisionMath.ComputeDHashBgra(frame.Bgra, frame.Width, frame.Height, frame.Stride);
        lock (_lock) _lastHash = hash;
        return hash;
    }

    private static ScreenHistoryKeyframe? EncodeHistoryKeyframe(RawFrame frame, double capturedAtSec, ulong dHash, string excludedKey)
    {
        try
        {
            using var bmp = Imaging.ToBitmap(frame.Bgra, frame.Width, frame.Height, frame.Stride);
            SKBitmap target = bmp;
            SKBitmap? resized = null;
            try
            {
                if (frame.Width > ScreenHistoryPolicy.KeyframeMaxWidth)
                {
                    double scale = (double)ScreenHistoryPolicy.KeyframeMaxWidth / frame.Width;
                    resized = Imaging.Resize(bmp, Math.Max(160, (int)Math.Round(frame.Width * scale)), Math.Max(90, (int)Math.Round(frame.Height * scale)));
                    target = resized;
                }
                return new ScreenHistoryKeyframe(capturedAtSec, dHash, Imaging.EncodeJpeg(target, ScreenHistoryPolicy.KeyframeJpegQuality), target.Width, target.Height, excludedKey);
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    public async Task<ScreenFilmstrip?> BuildRecentScreenFilmstripAsync(
        double windowSeconds = ScreenHistoryPolicy.MaxAgeSeconds,
        bool privacyShieldEnabled = true,
        IReadOnlySet<string>? excludedAppNames = null,
        CancellationToken ct = default)
    {
        double nowSec = NowMonotonicSeconds();
        var effectiveExcluded = excludedAppNames ?? GetExcludedSnapshot();
        string expectedKey = ComputeExcludedKey(effectiveExcluded);
        List<ScreenHistoryKeyframe> candidates;
        RawFrame? live = null;
        ulong liveHash = 0;
        long liveTick = 0;
        lock (_lock)
        {
            _historyRing = ScreenHistoryPolicy.PruneKeyframes(_historyRing, nowSec);
            candidates = _historyRing.Where(k => string.Equals(k.ExcludedAppsKey, expectedKey, StringComparison.Ordinal)).ToList();
            if (_latestWidth > 0 && _latestHeight > 0 && string.Equals(_latestExcludedKey, expectedKey, StringComparison.Ordinal))
            {
                var buf = _latestFrame.Share();
                if (buf is not null)
                    live = new RawFrame { Bgra = buf, Width = _latestWidth, Height = _latestHeight, Stride = _latestStride, Bounds = _latestBounds };
                liveHash = _latestDHash;
                liveTick = _latestCapturedTickMs;
            }
        }
        if (live is not null)
        {
            double liveAge = Math.Max(0.0, (Environment.TickCount64 - liveTick) / 1000.0);
            double newestTs = candidates.Count > 0 ? candidates[^1].CapturedAtSeconds : 0.0;
            ulong newestHash = candidates.Count > 0 ? candidates[^1].DHash : 0UL;
            if (liveAge <= 1.5 && ((nowSec - newestTs) >= 0.25 || (candidates.Count == 1 && liveHash != newestHash)))
            {
                var kf = EncodeHistoryKeyframe(live, nowSec, liveHash, expectedKey);
                if (kf is not null)
                {
                    candidates.Add(kf);
                    candidates = ScreenHistoryPolicy.PruneKeyframes(candidates, nowSec);
                }
            }
        }

        var sw = Stopwatch.StartNew();
        var timestamps = candidates.Select(k => k.CapturedAtSeconds).ToArray();
        var hashes = candidates.Select(k => k.DHash).ToArray();
        var picks = ScreenHistoryPolicy.SelectFilmstripEntries(timestamps, hashes, nowSec, windowSeconds);
        if (picks.Count < 2) return null;

        var decoded = new List<(SKBitmap Bmp, string Label, double Ts)>();
        try
        {
            foreach (var (index, label) in picks)
            {
                ct.ThrowIfCancellationRequested();
                var b = Imaging.Decode(candidates[index].JpegData);
                if (b is not null) decoded.Add((b, label, candidates[index].CapturedAtSeconds));
            }
            if (decoded.Count < 2) return null;
            var layout = ScreenHistoryPolicy.ComputeGridLayout(decoded.Count, decoded[0].Bmp.Width, decoded[0].Bmp.Height);
            if (layout is null) return null;
            int cw = (int)layout.CanvasSize.Width, ch = (int)layout.CanvasSize.Height;
            using var canvasBmp = new SKBitmap(new SKImageInfo(cw, ch, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(canvasBmp))
            {
                canvas.Clear(Imaging.MaskColor);
                using var tilePen = new SKPaint { Color = new SKColor(255, 255, 255, 36), Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
                foreach (var tile in layout.Tiles)
                {
                    var entry = decoded[tile.Index];
                    var r = new SKRect((float)tile.Rect.X, (float)tile.Rect.Y, (float)(tile.Rect.X + tile.Rect.Width), (float)(tile.Rect.Y + tile.Rect.Height));
                    canvas.DrawBitmap(entry.Bmp, r, paint);
                    canvas.DrawRect(r.Left + 0.5f, r.Top + 0.5f, r.Width - 1f, r.Height - 1f, tilePen);
                    Imaging.DrawTileLabel(canvas, r, entry.Label);
                }
            }

            int redacted = 0;
            if (privacyShieldEnabled && TesseractOcr.IsAvailable && !ct.IsCancellationRequested)
            {
                byte[] bgra = Imaging.ToBgra(canvasBmp, out int bw, out int bh, out int bs);
                var strip = new RawFrame { Bgra = bgra, Width = bw, Height = bh, Stride = bs, Bounds = new RectD(0, 0, bw, bh) };
                var lines = await TesseractOcr.RecognizeAsync(Ink.Of(strip, Readers), new RectI(0, 0, bw, bh), TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
                if (lines is { Count: > 0 })
                {
                    var boxes = PrivacyRedactor.ComputeSecretRedactionBoxes(lines, bw, bh);
                    if (boxes.Count > 0)
                    {
                        Imaging.FillRects(canvasBmp, boxes);
                        redacted = boxes.Count;
                    }
                }
            }
            byte[] jpeg = Imaging.EncodeJpeg(canvasBmp, ScreenHistoryPolicy.FilmstripJpegQuality);
            double span = Math.Max(1.0, decoded[^1].Ts - decoded[0].Ts);
            return new ScreenFilmstrip(jpeg, new SizeD(cw, ch), decoded.Count, span, decoded.Select(d => d.Label).ToList(), redacted, (int)sw.ElapsedMilliseconds);
        }
        finally
        {
            foreach (var d in decoded) d.Bmp.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        StopLiveBuffer();
        lock (_lock) _disposed = true;
        try { _source.Dispose(); } catch { }
    }
}
