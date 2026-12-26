using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Linux.Platform.Vision;
using NUnit.Framework;
using SkiaSharp;

namespace Benson.Linux.Tests;

public class ScreenTextTests
{
    private const int W = 1600, H = 900;

    /// <summary>A screen of written lines, and a reader that knows which of them lie in the part it is given.</summary>
    private sealed class Desk
    {
        public readonly List<RectI> Parts = [];
        public bool Fails;
        /// <summary>The reader is busy until this is done.</summary>
        public Task Busy = Task.CompletedTask;
        private readonly List<(byte[] Writing, (RectI Place, string Text)[] Lines)> _written = [];

        public ScreenText Reader(int readers = 1) => new(async (ink, part, ct) =>
        {
            lock (Parts) Parts.Add(part);
            try { await Busy.WaitAsync(ct); }
            catch (OperationCanceledException) { return null; }
            if (Fails) return null;
            bool Shows(RectI p) => p.X >= part.X && p.Y >= part.Y && p.Right <= part.Right && p.Bottom <= part.Bottom;
            var lines = _written.Find(w => w.Writing.AsSpan().SequenceEqual(ink.Pixels)).Lines;
            return [.. lines.Where(l => Shows(l.Place)).Select(l => new OcrLine(l.Text, In(l.Place, part), 0.9f, [new OcrWord(l.Text, In(l.Place, part))]))];
        }, readers);

        private static RectD In(RectI p, RectI part) =>
            new((double)(p.X - part.X) / part.Width, (double)(p.Y - part.Y) / part.Height, (double)p.Width / part.Width, (double)p.Height / part.Height);

        /// <summary>Each letter is 6 pixels wide and 14 high, with stripes that tell which one it is.</summary>
        /// <param name="ground">How bright what lies behind is. The writing is dimmed with it.</param>
        /// <param name="box">A box over all that, always white, with lines of its own.</param>
        public RawFrame Screen((int X, int Y, string Text)[] lines, int ground = 255, RectI box = default, params (int X, int Y, string Text)[] inBox)
        {
            var bgra = new byte[W * H * 4];
            void Fill(RectI place, int grey)
            {
                for (int y = place.Y; y < place.Bottom; y++) bgra.AsSpan((y * W + place.X) * 4, place.Width * 4).Fill((byte)grey);
            }
            void Write((int X, int Y, string Text)[] texts, int ink)
            {
                foreach (var (x, y, text) in texts)
                    for (int i = 0; i < text.Length; i++)
                        for (int bit = 0; bit < 7 && text[i] != ' '; bit++)
                            if ((text[i] >> bit & 1) == 1) Fill(new RectI(x + i * 8, y + bit * 2, 6, 2), ink);
            }
            Fill(new RectI(0, 0, W, H), ground);
            Write(lines, ground / 10);
            if (box.Width > 0) Fill(box, 255);
            Write(inBox, 20);
            var frame = new RawFrame { Bgra = bgra, Width = W, Height = H, Stride = W * 4, Bounds = new RectD(0, 0, W, H) };
            static (RectI Place, string Text) Told((int X, int Y, string Text) l) => (new RectI(l.X, l.Y, l.Text.Length * 8, 14), l.Text);
            bool IsUnder(RectI p) => p.X < box.Right && box.X < p.Right && p.Y < box.Bottom && box.Y < p.Bottom;
            _written.Add((Ink.Of(frame, 1).Pixels, [.. lines.Select(Told).Where(l => !IsUnder(l.Place)), .. inBox.Select(Told)]));
            return frame;
        }

        public RawFrame Screen(params (int X, int Y, string Text)[] lines) => Screen(lines, 255);

        public long AreaRead => Parts.Sum(p => (long)p.Width * p.Height);
    }

    private static async Task<string[]> Read(ScreenText reader, RawFrame frame) => [.. (await reader.ReadAsync(frame, default))!.Select(l => l.Text)];

    [Test]
    public async Task OnlyWhatLooksDifferentIsReadAgain()
    {
        var desk = new Desk();
        var reader = desk.Reader();
        Assert.That(await Read(reader, desk.Screen((40, 40, "File Edit View"), (40, 300, "Total 12"), (900, 600, "Ready"))), Is.EqualTo(new[] { "File Edit View", "Total 12", "Ready" }));
        Assert.That(desk.AreaRead, Is.LessThan(W * H / 50), "nothing is written on the rest");
        desk.Parts.Clear();

        Assert.That(await Read(reader, desk.Screen((40, 40, "File Edit View"), (40, 300, "Total 12"), (900, 600, "Ready"))), Has.Length.EqualTo(3));
        Assert.That(desk.Parts, Is.Empty, "nothing is new");

        // One figure is another one: its line is read again as a whole, and nothing else.
        var after = await reader.ReadAsync(desk.Screen((40, 40, "File Edit View"), (40, 300, "Total 17"), (900, 600, "Ready")), default);
        Assert.That(after!.Select(l => l.Text), Is.EqualTo(new[] { "File Edit View", "Total 17", "Ready" }));
        Assert.That(desk.Parts, Has.Count.EqualTo(1));
        Assert.That(desk.AreaRead, Is.LessThan(W * H / 100));
        var place = after![1].NormalizedBounds;
        Assert.That(new[] { place.X * W, place.Y * H, place.Width * W, place.Height * H }, Is.EqualTo(new double[] { 40, 300, 64, 14 }).Within(0.01), "where it stands on the whole screen");
        desk.Parts.Clear();

        Assert.That(await Read(reader, desk.Screen((40, 40, "File Edit View"), (900, 600, "Ready"), (900, 700, "Saved"))), Is.EqualTo(new[] { "File Edit View", "Ready", "Saved" }), "a line that has gone is forgotten");
        Assert.That(desk.Parts, Has.Count.LessThanOrEqualTo(2));
    }

    [Test]
    public async Task APageThatIsDimmedBehindADialogSaysWhatItSaid()
    {
        var desk = new Desk();
        var reader = desk.Reader(readers: 4);
        var page = Enumerable.Range(0, 30).Select(i => (60, 10 + i * 28, $"line {i} of a page that is longer than most of them")).ToArray();
        await Read(reader, desk.Screen(page));
        desk.Parts.Clear();
        Assert.That(await Read(reader, desk.Screen(page, ground: 120)), Has.Length.EqualTo(30));
        Assert.That(desk.Parts, Is.Empty);

        var dialog = new RectI(900, 300, 400, 200);
        string[] withDialog = await Read(reader, desk.Screen(page, 120, dialog, (950, 340, "Save changes?"), (1200, 460, "Save")));
        Assert.That(withDialog, Has.Length.EqualTo(32).And.Contains("Save changes?").And.Contains("Save").And.Contains("line 12 of a page that is longer than most of them"));
        Assert.That(desk.AreaRead, Is.LessThan(500 * 300));
    }

    [Test]
    public async Task ManyLinesAreReadSideBySide_AndNoneIsCutOrToldTwice()
    {
        var desk = new Desk();
        var page = Enumerable.Range(0, 40).Select(i => (60, 10 + i * 22, $"line {i} of the page")).ToArray();
        string[] all = [.. page.Select(l => l.Item3)];
        Assert.That(await Read(desk.Reader(readers: 4), desk.Screen(page)), Is.EqualTo(all));
        Assert.That(desk.Parts, Has.Count.EqualTo(4));

        // Most of the screen is another one now: then the whole is read again.
        var reader = desk.Reader();
        await Read(reader, desk.Screen((40, 40, "Before")));
        desk.Parts.Clear();
        var wide = Enumerable.Range(0, 40).Select(i => (20, 10 + i * 22, new string('w', 190))).ToArray();
        Assert.That(await Read(reader, desk.Screen(wide)), Has.Length.EqualTo(40));
        Assert.That(desk.Parts, Is.EqualTo(new[] { new RectI(0, 0, W, H) }));
    }

    [Test]
    public async Task AllReadersHaveAboutAsMuchToDo()
    {
        // The page is full at the top and nearly empty below.
        var desk = new Desk();
        var page = Enumerable.Range(0, 20).Select(i => (20, 10 + i * 20, new string('w', 190))).Append((20, 860, "the end")).ToArray();
        Assert.That(await Read(desk.Reader(readers: 4), desk.Screen(page)), Has.Length.EqualTo(21));
        Assert.That(desk.Parts, Has.Count.EqualTo(4));
        int[] lines = [.. desk.Parts.Select(p => page.Count(l => l.Item2 >= p.Y && l.Item2 + 14 <= p.Bottom))];
        Assert.That(lines.Max(), Is.LessThanOrEqualTo(8), string.Join(", ", lines));
    }

    [Test]
    public async Task WhatIsWrittenBesideALineIsReadWithIt()
    {
        var desk = new Desk();
        var reader = desk.Reader();
        RectI PlaceOf(int x, string text) => new(x, 300, text.Length * 8, 14);
        await Read(reader, desk.Screen((40, 300, "Password:"), (900, 300, "Far away")));
        desk.Parts.Clear();
        await Read(reader, desk.Screen((40, 300, "Password:"), (150, 300, "hunter2"), (900, 300, "Far away")));
        Assert.That(desk.Parts, Has.Count.EqualTo(1));
        var part = desk.Parts[0];
        Assert.That(part.X <= PlaceOf(40, "Password:").X && part.Right >= PlaceOf(150, "hunter2").Right, Is.True, "a label and what stands beside it say more together");
        Assert.That(part.Right, Is.LessThan(PlaceOf(900, "Far away").X));
    }

    [Test]
    public async Task WhatCouldNotBeRead_IsReadNextTime()
    {
        var desk = new Desk();
        var reader = desk.Reader();
        await Read(reader, desk.Screen((40, 40, "Before")));
        desk.Fails = true;
        Assert.That(await Read(reader, desk.Screen((40, 40, "Before"), (40, 300, "New"))), Is.EqualTo(new[] { "Before" }), "what is known is still told");
        desk.Fails = false;
        Assert.That(await Read(reader, desk.Screen((40, 40, "Before"), (40, 300, "New"))), Is.EqualTo(new[] { "Before", "New" }));

        // What was known and lies in a part that could not be read is read again too.
        desk.Fails = true;
        Assert.That(await Read(reader, desk.Screen((40, 40, "Before noon"), (40, 300, "New"))), Is.EqualTo(new[] { "New" }));
        desk.Fails = false;
        Assert.That(await Read(reader, desk.Screen((40, 40, "Before"), (40, 300, "New"))), Is.EqualTo(new[] { "Before", "New" }));

        desk.Parts.Clear();
        reader.Forget();
        await Read(reader, desk.Screen((40, 40, "Before"), (40, 300, "New")));
        Assert.That(desk.Parts, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task WhatWasReadAheadNeedNotBeReadAgain()
    {
        var desk = new Desk();
        var reader = desk.Reader();
        Assert.That(reader.ReadAhead(desk.Screen((40, 40, "Hello"))), Is.True);
        Assert.That(await Read(reader, desk.Screen((40, 40, "Hello"))), Is.EqualTo(new[] { "Hello" }));
        Assert.That(desk.Parts, Has.Count.EqualTo(1));
        Assert.That(reader.ReadAhead(desk.Screen((40, 40, "Hello"))), Is.False, "nothing is new");
        Assert.That(await Read(reader, desk.Screen((40, 40, "Hello"))), Is.EqualTo(new[] { "Hello" }));
    }

    [Test]
    public async Task WhatMovesIsReadWhenItIsFirstSeen_ThenOnlyAtRest()
    {
        var desk = new Desk();
        var reader = desk.Reader();
        RectD film = new(900, 600, 60, 60), menu = new(0, 0, 60, 60);
        await Read(reader, desk.Screen((40, 300, "Page")));
        bool Ahead(string filmSays, string menuSays, params RectD[] moved) =>
            reader.ReadAhead(desk.Screen((40, 300, "Page"), (904, 604, filmSays), (4, 4, menuSays)), moved);
        async Task<int> Parts()
        {
            await Task.Delay(30);
            int read = desk.Parts.Count;
            desk.Parts.Clear();
            return read;
        }
        await Parts();

        Assert.That(Ahead("one", "", film), Is.True, "most changes are done at once");
        Assert.That(await Parts(), Is.EqualTo(1));
        Assert.That(Ahead("two", "", film), Is.False, "it goes on moving");
        Assert.That(Ahead("three", "", film), Is.False);
        Assert.That(Ahead("four", "menu", film, menu), Is.True, "something else has opened");
        Assert.That(await Parts(), Is.EqualTo(1), "and only that is read");
        Assert.That(Ahead("four", "menu"), Is.True, "the film rests");
        Assert.That(await Parts(), Is.EqualTo(1));
        Assert.That(Ahead("four", "menu"), Is.False);

        // What was left out is read by the next look.
        Assert.That(Ahead("five", "menu", film), Is.False);
        Assert.That(await Read(reader, desk.Screen((40, 300, "Page"), (904, 604, "five"), (4, 4, "menu"))), Is.EqualTo(new[] { "menu", "Page", "five" }));
        Assert.That(await Parts(), Is.EqualTo(1));
        Assert.That(Ahead("six", "menu", film), Is.True, "for the next look it begins anew");
    }

    [Test]
    public async Task AReadingThatIsOutOfDateIsGivenUp()
    {
        var desk = new Desk { Busy = new TaskCompletionSource().Task };
        var reader = desk.Reader();
        RectD place = new(0, 0, 200, 200);
        Assert.That(reader.ReadAhead(desk.Screen((40, 40, "Loading the page")), [place]), Is.True);
        Assert.That(reader.ReadAhead(desk.Screen((40, 40, "Loading the page")), [place]), Is.False);
        var look = Read(reader, desk.Screen((40, 40, "Loading the page")));
        await Task.Delay(50);
        Assert.That(look.IsCompleted, Is.False, "it is still what the screen says");

        desk.Busy = Task.CompletedTask;
        string[] now = await Read(reader, desk.Screen((40, 60, "Welcome, here is all of it")));
        Assert.That(now, Is.EqualTo(new[] { "Welcome, here is all of it" }));
        Assert.That(await look, Is.EqualTo(new[] { "Loading the page" }), "who asked for the picture before gets its words");
    }

    [Test]
    public async Task ItsOwnWindowsArePaintedOver_AndNobodyReadsThatPlaceForIt()
    {
        var desk = new Desk();
        var reader = desk.Reader();
        await Read(reader, desk.Screen((40, 40, "Tab one"), (40, 300, "Page")));
        desk.Parts.Clear();
        Assert.That(reader.ReadAhead(desk.Screen((40, 300, "Page")), leftOut: [new RectD(0, 0, 300, 80)]), Is.False);
        Assert.That(await Read(reader, desk.Screen((40, 40, "Tab one"), (40, 300, "Page"))), Is.EqualTo(new[] { "Tab one", "Page" }));
        Assert.That(desk.Parts, Is.Empty);
    }

    private static RawFrame Terminal(string line, SKColor ink, SKColor ground)
    {
        using var bmp = new SKBitmap(new SKImageInfo(1000, 300, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bmp))
        using (var font = SKTypeface.FromFamilyName("DejaVu Sans Mono"))
        using (var paint = new SKPaint { Typeface = font, TextSize = 14, IsAntialias = true, Color = ink })
        {
            canvas.Clear(ground);
            canvas.DrawText("cat notes.txt", 20, 100, paint);
            canvas.DrawText(line, 20, 122, paint);
            canvas.DrawText("nothing to commit", 20, 144, paint);
        }
        byte[] bgra = Imaging.ToBgra(bmp, out int w, out int h, out int stride);
        return new RawFrame { Bgra = bgra, Width = w, Height = h, Stride = stride, Bounds = new RectD(0, 0, w, h) };
    }

    [Test]
    public void WritingIsBlackOnWhite_WhateverItsColours()
    {
        foreach (var (ink, ground) in new[] { (SKColors.Black, SKColors.White), (new SKColor(238, 238, 236), new SKColor(48, 10, 36)), (new SKColor(150, 150, 150), new SKColor(235, 235, 235)) })
        {
            byte[] pgm = Ink.Of(Terminal("export TOKEN", ink, ground), 2).ToPgm(new RectI(0, 80, 400, 80), 1);
            var pixels = pgm[^(400 * 80)..];
            Assert.That(pixels.Count(p => p > 200), Is.GreaterThan(pixels.Length * 9 / 10), $"{ink} on {ground}");
            Assert.That(pixels.Count(p => p < 60), Is.GreaterThan(200), $"{ink} on {ground}");
        }
    }

    [Test]
    public async Task ASmallKeyOnADarkScreenIsBlackedOut()
    {
        if (!TesseractOcr.IsAvailable) Assert.Ignore("Tesseract is not installed.");
        foreach (var (ink, ground) in new[] { (SKColors.Black, SKColors.White), (new SKColor(238, 238, 236), new SKColor(48, 10, 36)) })
        {
            string madeUp = "ghp_" + string.Concat(Enumerable.Range(0, 36).Select(i => "7hTqWm3RzKx9LbVn2YcD"[i * 7 % 20]));
            var screen = Terminal($"export KEY={madeUp}", ink, ground);
            var lines = await TesseractOcr.RecognizeAsync(Ink.Of(screen, 2), new RectI(0, 0, screen.Width, screen.Height), TimeSpan.FromSeconds(10), default);
            var boxes = PrivacyRedactor.ComputeSecretRedactionBoxes(lines!, screen.Width, screen.Height);
            Assert.That(boxes.Exists(b => b.Contains(new PointD(140, 117)) && b.Contains(new PointD(420, 117))), Is.True, $"{ink} on {ground}: {string.Join(" / ", lines!.Select(l => l.Text))}");
        }
    }
}
