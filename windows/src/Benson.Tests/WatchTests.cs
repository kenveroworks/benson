using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.Watching;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>
/// "Tell me when the download is done", "each time the other one has moved, make your move": when the AI is asked, what its
/// answer does, and what may never happen by itself. The Mac has the same tests (WatchTests).
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class WatchTests
{
    private static readonly OpenWindow Safari = new("Game", new RunningAppInfo(1, "Safari", "safari", 7));

    private static WatchOrder Order(string condition = "there is a new O on the board", string? next = "make my move", string words = "each time they move, make your move", OpenWindow? window = null) =>
        WatchOrder.Of(condition, next, words, window ?? Safari)!;

    // ---------------- what is asked for ----------------

    [Test]
    public void TheConditionCompletesUntil()
    {
        foreach (string given in (string[])["until the download is done", "When the download is done.", " the download is done… ", "“the download is done”"])
            Assert.That(WatchOrder.Of(given, null, "tell me", Safari)?.Condition, Is.EqualTo("the download is done"), given);
        foreach (string? empty in (string?[])[null, "", "  ", "until "]) Assert.That(WatchOrder.Of(empty, null, "tell me", Safari), Is.Null, empty ?? "null");
        Assert.That(Order(next: null).IsOnlyToTell, Is.True);
        Assert.That(Order(next: " \n").IsOnlyToTell, Is.True);
        Assert.That(Order().IsOnlyToTell, Is.False);
        Assert.That(Order(string.Concat(Enumerable.Repeat("long ", 99))).Condition, Has.Length.LessThanOrEqualTo(WatchOrder.LongestCondition));
    }

    [Test]
    public void TheBarSaysWhatItWaitsFor()
    {
        Assert.That(WatchOrder.Summary([]), Is.Null);
        Assert.That(WatchOrder.Summary([Order("the download is done")]), Is.EqualTo("Watching until the download is done"));
        Assert.That(WatchOrder.Summary([Order(), Order("b")]), Is.EqualTo("Watching for 2 things"));
        Assert.That(WatchOrder.Note([]), Is.Null);
        Assert.That(WatchOrder.Note([Order("the download is done")]), Does.Contain("until \"the download is done\" (Safari)"));
    }

    [Test]
    public void OnlyStopWatchingItselfEndsItWithoutTheModel()
    {
        foreach (string said in (string[])["stop watching", "Stop watching.", "stop watching it", "Stop watching that now, please"]) Assert.That(WatchOrder.IsStop(said), Is.True, said);
        foreach (string said in (string[])["stop", "stop watching videos and get to work", "stop the music", "don't stop watching", "watching", "I'll stop watching when it's done"])
            Assert.That(WatchOrder.IsStop(said), Is.False, said);
    }

    // ---------------- when it is worth a question ----------------

    /// <summary>
    /// A game in a window, with a text cursor, a clock, a bar, an advert that goes round or a film when wanted. It is drawn at
    /// half its size, so that thousands of looks take seconds.
    /// </summary>
    /// <param name="Marks">A cross or a circle, and the cell it is in: "X4 O0".</param>
    private sealed record Scene(string Marks = "", bool Caret = false, int? Clock = null, double? Bar = null, int? Advert = null, int? Film = null, int Width = 900, int Height = 600)
    {
        private static readonly ConcurrentDictionary<Scene, Glimpse> Seen = new();
        private static readonly string[] Segments = ["abcdef", "bc", "abdeg", "abcdg", "bcfg", "acdfg", "acdefg", "abc", "abcdefg", "abcdfg"];

        public Glimpse Look()
        {
            // No picture of a film is seen twice.
            return Film is null ? Seen.GetOrAdd(this, static scene => scene.Glimpsed()) : Glimpsed();
        }

        private Glimpse Glimpsed()
        {
            using var picture = Draw();
            return Glimpse.Of(picture)!;
        }

        public WindowPicture Draw()
        {
            var grey = new byte[Width / 2 * (Height / 2)];
            Array.Fill(grey, (byte)255);
            for (int line = 1; line <= 2; line++)
            {
                Line(grey, 200 + line * 100, 200, 200 + line * 100, 500);
                Line(grey, 200, 200 + line * 100, 500, 200 + line * 100);
            }
            foreach (string mark in Marks.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int cell = mark[1] - '0', x = 230 + cell % 3 * 100, y = 230 + cell / 3 * 100;
                if (mark[0] == 'O') Stroke(grey, x, y, x + 40, y + 40, (atX, atY) => Math.Abs(Math.Sqrt(Math.Pow(atX - x - 20, 2) + Math.Pow(atY - y - 20, 2)) - 20));
                else
                {
                    Line(grey, x, y, x + 40, y + 40);
                    Line(grey, x + 40, y, x, y + 40);
                }
            }
            if (Caret) Fill(grey, 620, 60, 2, 18, 26);
            if (Clock is { } clock)
            {
                string time = $"{clock / 60:00}:{clock % 60:00}";
                for (int i = 0; i < time.Length; i++) Digit(grey, 780 + i * 14, 20, time[i]);
            }
            if (Bar is { } bar) Fill(grey, 100, 100, 700 * bar, 14, 26);
            if (Advert is { } advert) Fill(grey, 640 + advert % 13 * 9, 300 + advert % 7 * 11, 60, 60, 26);
            if (Film is { } film)
                for (int part = 0; part < 12; part++)
                {
                    ulong shade = (ulong)(film * 12 + part + 1) * 0x9E3779B97F4A7C15UL;
                    Fill(grey, 640 + part % 4 * 50, 300 + part / 4 * 50, 50, 50, (int)((shade ^ shade >> 30) * 0xBF58476D1CE4E5B9UL >> 56));
                }

            var picture = new WindowPicture(Width / 2, Height / 2);
            var pixels = MemoryMarshal.Cast<byte, uint>(picture.Pixels);
            for (int i = 0; i < grey.Length; i++) pixels[i] = 0xFF000000u | grey[i] * 0x010101u;
            return picture;
        }

        private void Digit(byte[] grey, double x, double y, char digit)
        {
            foreach (char segment in digit == ':' ? "" : Segments[digit - '0'])
            {
                var (left, top, wide) = segment switch
                {
                    'a' => (0, 0, true),
                    'b' => (7, 0, false),
                    'c' => (7, 8, false),
                    'd' => (0, 15, true),
                    'e' => (0, 8, false),
                    'f' => (0, 0, false),
                    _ => (0, 8, true)
                };
                Fill(grey, x + left, y + top, wide ? 10 : 3, wide ? 3 : 10, 26);
            }
        }

        /// <summary>Where an edge falls between two pixels it makes a shade in between, as it does on a screen.</summary>
        private void Fill(byte[] grey, double x, double y, double wide, double high, int shade)
        {
            double left = x / 2, top = y / 2, right = (x + wide) / 2, bottom = (y + high) / 2;
            for (int row = (int)top; row < Math.Min(Height / 2, Math.Ceiling(bottom)); row++)
                for (int column = (int)left; column < Math.Min(Width / 2, Math.Ceiling(right)); column++)
                    Blend(grey, column, row, shade, (Math.Min(right, column + 1) - Math.Max(left, column)) * (Math.Min(bottom, row + 1) - Math.Max(top, row)));
        }

        private void Line(byte[] grey, double x, double y, double toX, double toY)
        {
            double lengthX = toX - x, lengthY = toY - y, square = lengthX * lengthX + lengthY * lengthY;
            Stroke(grey, Math.Min(x, toX), Math.Min(y, toY), Math.Max(x, toX), Math.Max(y, toY), (atX, atY) =>
            {
                double along = Math.Clamp(((atX - x) * lengthX + (atY - y) * lengthY) / square, 0, 1);
                return Math.Sqrt(Math.Pow(atX - x - along * lengthX, 2) + Math.Pow(atY - y - along * lengthY, 2));
            });
        }

        /// <summary>Three pixels wide, one and a half in the picture.</summary>
        private void Stroke(byte[] grey, double left, double top, double right, double bottom, Func<double, double, double> distance)
        {
            for (int row = Math.Max(0, (int)(top / 2) - 2); row < Math.Min(Height / 2, bottom / 2 + 2); row++)
                for (int column = Math.Max(0, (int)(left / 2) - 2); column < Math.Min(Width / 2, right / 2 + 2); column++)
                    Blend(grey, column, row, 51, Math.Clamp(1.25 - distance(column * 2 + 1, row * 2 + 1) / 2, 0, 1));
        }

        private void Blend(byte[] grey, int column, int row, int shade, double covered)
        {
            ref byte cell = ref grey[row * (Width / 2) + column];
            cell = (byte)Math.Round(cell + (shade - cell) * covered);
        }
    }

    /// <summary>Runs the eye over what a window shows and gives back when it asked, in seconds. Each answer is "not yet" and takes a second.</summary>
    private static List<double> Questions(int seconds, Func<int, Scene> shows)
    {
        var eye = new WatchEye();
        List<double> asked = [];
        for (int time = 0; time < seconds * 1_000;)
        {
            time += eye.Pause(time);
            var look = shows(time).Look();
            if (!eye.IsWorthAsking(look, time)) continue;
            asked.Add(time / 1_000.0);
            time += 1_000;
            eye.MeantNothing(look, time);
        }
        return asked;
    }

    private static double SeenAfter(List<double> asked, double at) => asked.Where(t => t >= at).DefaultIfEmpty(9_999).First() - at;

    private static string Listed(List<double> asked) => string.Join(", ", asked);

    [Test]
    public void AWindowThatStandsStillIsAskedAboutTwiceAndNeverAgain()
    {
        var asked = Questions(3_600, _ => new Scene("X4"));
        Assert.That(asked, Has.Count.EqualTo(2), Listed(asked));
        Assert.That(asked[0], Is.LessThan(3));
    }

    [TestCase(9)]
    [TestCase(40)]
    [TestCase(700)]
    [TestCase(3_000)]
    public void AMoveIsAskedAboutAtOnce(int at)
    {
        var asked = Questions(at + 60, ms => new Scene(ms < at * 1_000 ? "X4" : "X4 O0"));
        Assert.That(SeenAfter(asked, at), Is.LessThan(5), Listed(asked));
    }

    [TestCase("a blinking cursor")]
    [TestCase("a cursor and a clock")]
    [TestCase("an advert")]
    [TestCase("a film")]
    public void WhatGoesRoundIsNoticedWithoutTheAI(string what)
    {
        Scene Show(string marks, int ms) => what switch
        {
            "a blinking cursor" => new(marks, Caret: ms / 530 % 2 == 0),
            "a cursor and a clock" => new(marks, Caret: ms / 530 % 2 == 0, Clock: ms / 1_000),
            "an advert" => new(marks, Advert: ms / 200 % 91),
            _ => new(marks, Film: ms / 200)
        };
        var asked = Questions(900, ms => Show("X4", ms));
        Assert.That(asked, Has.Count.LessThan(12), Listed(asked));
        foreach (int at in (int[])[60, 300])
        {
            asked = Questions(at + 60, ms => Show(ms < at * 1_000 ? "X4" : "X4 O8", ms));
            Assert.That(SeenAfter(asked, at), Is.LessThan(5), $"the move beside {what} is seen at once: {Listed(asked)}");
        }
    }

    [Test]
    public void APageWhereTheMinutesTickCostsLittle()
    {
        var asked = Questions(7_200, ms => new Scene(Clock: ms / 60_000));
        Assert.That(asked, Has.Count.LessThan(45), Listed(asked));
        Assert.That(asked.Count(t => t > 3_600), Is.LessThan(15), Listed(asked));
    }

    [Test]
    public void ABarThatFillsIsAskedAboutRarelyAndSoonAfterItsEnd()
    {
        var asked = Questions(700, ms => new Scene(Bar: Math.Min(1, ms / 600_000.0)));
        Assert.That(asked, Has.Count.LessThan(25), Listed(asked));
        Assert.That(SeenAfter(asked, 600), Is.LessThan(30), Listed(asked));
    }

    [Test]
    public void WhatNeverRestsIsStillLookedAt()
    {
        var asked = Questions(1_800, ms => new Scene(Film: ms / 200));
        Assert.That(asked, Has.Count.GreaterThan(5).And.Count.LessThan(20), Listed(asked));
        var done = Questions(1_000, ms => new Scene(Film: Math.Min(ms, 900_000) / 200));
        Assert.That(SeenAfter(done, 900), Is.LessThan(10), $"its end is seen soon: {Listed(done)}");
    }

    [Test]
    public void TheEndOfALogIsSeenByTheBreaksItMadeOnTheWay()
    {
        // It writes for 20 seconds and then rests for 6, again and again, until it is done after ten minutes.
        var asked = Questions(700, ms =>
        {
            int now = Math.Min(ms, 600_000), round = now / 26_000, within = Math.Min(now % 26_000, 20_000);
            return new Scene(Film: round * 100 + within / 200);
        });
        Assert.That(asked, Has.Count.LessThan(16), Listed(asked));
        Assert.That(SeenAfter(asked, 600), Is.LessThan(20), Listed(asked));
    }

    /// <summary>The digits of the Mac's own font in small print, 11 points and dark grey on white: grey values, 10 across and 11 down.</summary>
    private static readonly Dictionary<char, string> SmallPrint = new()
    {
        ['0'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFEDFFFFFFFFFFFFFFDD6A5D6EE7FFFFFFFFFE77ABFD9F83FFFFFFFFEC5BF9FFF255F7FFFFFFD270FFFFFF63DFFFFFFFCF73FFFFFF66DBFFFFFFE95DFDFFF756F5FFFFFFFD70B6FFA97BFFFFFFFFFFDB69626DE5FFFFFFFFFFFFFFEBFFFFFFFFFF",
        ['1'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFE77579FFFFFFFFFFFFDD628878FFFFFFFFFFFFD4D8CB78FFFFFFFFFFFFFFFFCB78FFFFFFFFFFFFFFFFCB78FFFFFFFFFFFFFFFFCB78FFFFFFFFFFFFFFFFCB78FFFFFFFFFFFFFFFFCB78FFFFFFFFFFFFFFFFFFFFFFFFFFFFFF",
        ['3'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFF1FFFFFFFFFFFFFFC9616161C9FFFFFFFFFC61CEFFBF6AFFFFFFFFF9CFFFFFD963FFFFFFFFFFFFCB9E73C9FFFFFFFFFFFFD5AE7B99FFFFFFFFF7E8FFFFF35AE6FFFFFFE95DE5FFDD58F1FFFFFFFFB7616662BFFFFFFFFFFFFFFEF0FFFFFFFFFF",
        ['4'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFB555B9FFFFFFFFFFFFEE6073B9FFFFFFFFFFFF90A48FB9FFFFFFFFFFCF6CF98FB9FFFFFFFFF96CD0FF8FB9FFFFFFFFBD5F9B9B6D7DCBFFFFFFE2BBBBBB7790DDFFFFFFFFFFFFFF8FB9FFFFFFFFFFFFFFFFFFFFFFFFFF",
        ['5'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF8055555581FFFFFFFFFF71E1F9F9FBFFFFFFFFFF61F3E6FCFFFFFFFFFFFC57726E5FC9FFFFFFFFF588E9FFCB5FFDFFFFFFF9E7FFFFFE59EAFFFFFFF15BE1FFC962FEFFFFFFFFB95D6962D2FFFFFFFFFFFFFBE9FEFFFFFFFF",
        ['6'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFECF9FFFFFFFFFFFFE5705F5AB1FFFFFFFFFE7BA6FCDF5BEBFFFFFFEB61F8E5F7F6FDFFFFFFD06F726E5CABFFFFFFFFC555CAFFE55BE4FFFFFFDB55FDFFFF77C6FFFFFFFA69C1FFDD5AE9FFFFFFFFD565675DB9FFFFFFFFFFFFFCE8FBFFFFFFFF",
        ['7'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFA35555555586FFFFFFFFFCF9F9F98AAAFFFFFFFFFFFFFFE160F4FFFFFFFFFFFFFF8DA9FFFFFFFFFFFFFFE05FF4FFFFFFFFFFFFFF8BA8FFFFFFFFFFFFFFDF5FF3FFFFFFFFFFFFFF8BA7FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF",
        ['8'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFF1FFFFFFFFFFFFFFC7616160C4FFFFFFFFFD61C6FFCA5FFCFFFFFFFB5EE7FFEB5BF9FFFFFFFFC26A9069B8FFFFFFFFF97C85B18779F8FFFFFFCD6BFFFFFF6FC9FFFFFFE05CE1FFE45EDCFFFFFFFFB160645FADFFFFFFFFFFFFFEF0FEFFFFFFFF",
        ['9'] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFCE9FDFFFFFFFFFFFFBD5D6365D6FFFFFFFFED58D3FFB56EFDFFFFFFC875FFFFFC55DEFFFFFFDE5FF0FFDC55C7FFFFFFFE9366876B66CBFFFFFFFFFEE1CBF165E6FFFFFFEB69E6FEB273FDFFFFFFFFB05C636FE2FFFFFFFFFFFFF8EBFFFFFFFFFF"
    };

    private static Glimpse Small(char digit)
    {
        const int width = 1_280;
        using var picture = new WindowPicture(width, 800);
        var pixels = MemoryMarshal.Cast<byte, uint>(picture.Pixels);
        pixels.Fill(uint.MaxValue);
        byte[] shades = Convert.FromHexString(SmallPrint[digit]);
        for (int i = 0; i < shades.Length; i++) pixels[(389 + i / 10) * width + 699 + i % 10] = 0xFF000000u | shades[i] * 0x010101u;
        return Glimpse.Of(picture)!;
    }

    [TestCase('3', '4')]
    [TestCase('6', '8')]
    [TestCase('8', '9')]
    [TestCase('3', '8')]
    [TestCase('0', '6')]
    [TestCase('5', '6')]
    [TestCase('1', '7')]
    public void OneDigitIsEnough(char one, char other)
    {
        Assert.That(Small(one).IsLike(Small(other)), Is.False);
        Assert.That(Small(one).IsLike(Small(one)), Is.True);
    }

    [Test]
    public void AnotherShapeCannotBeCompared()
    {
        Assert.That(new Scene().Look().ChangesSince(new Scene(Width: 600).Look()), Is.Null);
        Assert.That(new Scene().Look().IsLike(new Scene(Width: 600).Look()), Is.False);
        using var sliver = new WindowPicture(3, 600);
        Assert.That(Glimpse.Of(sliver), Is.Null, "too small to show anything");
    }

    // ---------------- what the AI answers ----------------

    [Test]
    public void OnlyAClearAnswerCounts()
    {
        static WatchQuestion.Answer? In(string reply) => WatchQuestion.AnswerIn(reply);
        Assert.That(In("NOT YET"), Is.EqualTo(new WatchQuestion.Answer(WatchQuestion.AnswerKind.NotYet)));
        Assert.That(In("**HAPPENED:** They took the top left corner."), Is.EqualTo(new WatchQuestion.Answer(WatchQuestion.AnswerKind.Happened, "They took the top left corner.")));
        Assert.That(In("HAPPENED"), Is.EqualTo(new WatchQuestion.Answer(WatchQuestion.AnswerKind.Happened)));
        Assert.That(In("OVER: the game has ended in a draw"), Is.EqualTo(new WatchQuestion.Answer(WatchQuestion.AnswerKind.Over, "the game has ended in a draw")));
        Assert.That(In("There is one X in both pictures.\nHAPPENED would need an O.\n\nNOT YET"), Is.EqualTo(new WatchQuestion.Answer(WatchQuestion.AnswerKind.NotYet)), "the last line is the answer");
        foreach (string vague in (string[])["", "I think it happened", "Overall the page looks the same", "Happenedish", "Yes"]) Assert.That(In(vague), Is.Null, vague);
    }

    [Test]
    public void TheQuestionSaysWhatBensonDidItself()
    {
        string words = WatchQuestion.Words(Order(), "pressed the middle square", hasBefore: true);
        foreach (string part in (string[])["WAIT UNTIL: there is a new O on the board", "each time they move, make your move", "pressed the middle square"]) Assert.That(words, Does.Contain(part));
        Assert.That(WatchQuestion.Words(Order(), "pressed the middle square", hasBefore: false), Does.Not.Contain("pressed the middle square"), "without a picture from before there is nothing it explains");
        Assert.That(words, Does.Not.Contain("make my move"), "what Benson means to do then is none of its business");
    }

    [Test]
    public void PicturesGoWithTheirNamesAndWordsAloneStayAsTheyWere()
    {
        static JsonNode Content(SideRequest.Api api, params SideRequest.Picture[] pictures)
        {
            var body = new SideRequest(new(api, "m", "k"), "look", "Has it happened?", pictures).Body(new Uri("https://example.com/v1"));
            return body[api is SideRequest.Api.Responses or SideRequest.Api.ChatGPTPlan ? "input" : "messages"]!.AsArray()[^1]!["content"]!;
        }
        foreach (var api in Enum.GetValues<SideRequest.Api>())
        {
            var parts = Content(api, new("BEFORE", [1, 2, 3]), new("NOW", [4, 5, 6])).AsArray();
            Assert.That(parts, Has.Count.EqualTo(5), $"{api}");
            Assert.That(parts.Select(p => (string?)p!["text"]).OfType<string>(), Is.EqualTo(new[] { "BEFORE:", "NOW:", "Has it happened?" }), $"{api}");
            Assert.That(string.Join('\n', parts.Select(p => p!.ToString())), Does.Contain("AQID").And.Contain("BAUG").And.Contain("image/jpeg"), $"{api}");
        }
        Assert.That((string?)Content(SideRequest.Api.Messages), Is.EqualTo("Has it happened?"));
        Assert.That((string?)Content(SideRequest.Api.Chat), Is.EqualTo("Has it happened?"));
    }

    [Test]
    public void ThePartOfTheScreenIsTheWindow()
    {
        var picture = new SizeD(800, 500);
        RectD shows = new(1_000, 0, 1_600, 1_000), window = new(1_200, 100, 400, 200);
        Assert.That(JarvisOrchestrator.PartOf(picture, shows, window), Is.EqualTo(new RectI(100, 50, 200, 100)));
        Assert.That(JarvisOrchestrator.PartOf(picture, shows, window with { X = 300 }), Is.Null, "not on that picture");
        Assert.That(JarvisOrchestrator.PartOf(picture, shows, window with { X = 2_400 }), Is.Null, "half of it is on another screen");
        Assert.That(JarvisOrchestrator.PartOf(picture, shows, default), Is.Null);
    }

    // ---------------- from the look to the deed ----------------

    private sealed record Question(long At, string Words, string[] Pictures);

    /// <summary>A window, an AI and a user that are all made up, on a clock that runs as fast as it is read.</summary>
    private sealed class Stage
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _time;
        private int _looks;

        public Stage() => Desk = new WatchDesk(new WatchDesk.Means
        {
            Look = (_, _) =>
            {
                Interlocked.Increment(ref _looks);
                return Task.FromResult(Shows(Time));
            },
            Show = (_, _, _) => Task.FromResult<byte[]?>(MayBeShown ? [1] : null),
            Ask = (words, pictures, _) =>
            {
                Asked.Enqueue(new(Time, words, [.. pictures.Select(p => p.Name)]));
                var answer = Answers(Time);
                Interlocked.Add(ref _time, 1_000);
                return Task.FromResult(answer);
            },
            IsLimitReached = () => IsOverLimit,
            MayGoOn = (order, _) =>
            {
                AskedToGoOn.Enqueue(order.SpentUsd);
                return Task.FromResult(GoesOn);
            },
            MustWait = () => IsBusy(Time),
            IsCovered = _ => IsCovered(Time),
            MayTakeOver = _ => IsFree(Time),
            BringForward = (_, _) => Task.FromResult<OpenWindow?>(null),
            TakeOver = (order, _) => TookOver.Enqueue(order),
            Tell = (_, news) => Told.Enqueue(news),
            Changed = Bar.Enqueue,
            Log = _ => { },
            Now = () => Time,
            Sleep = async (ms, ct) =>
            {
                if (Time >= End)
                {
                    _ended.TrySetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                }
                Interlocked.Add(ref _time, ms);
                await Task.Yield();
            }
        });

        public WatchDesk Desk { get; }
        public long Time => Interlocked.Read(ref _time);
        public int Looks => Volatile.Read(ref _looks);
        public long End { get; init; } = 600_000;
        public Func<long, WindowLook> Shows { get; init; } = static _ => new(new Scene().Draw());
        public Func<long, (string Text, double CostUsd)> Answers { get; set; } = static _ => ("NOT YET", 0.001);
        public Func<long, bool> IsBusy { get; init; } = static _ => false;
        public Func<long, bool> IsFree { get; init; } = static _ => true;
        public Func<long, bool> IsCovered { get; init; } = static _ => false;
        public bool MayBeShown { get; init; } = true;
        public bool IsOverLimit { get; init; }
        public bool GoesOn { get; init; } = true;
        public ConcurrentQueue<Question> Asked { get; } = new();
        public ConcurrentQueue<double> AskedToGoOn { get; } = new();
        public ConcurrentQueue<WatchOrder> TookOver { get; } = new();
        public ConcurrentQueue<WatchDesk.News> Told { get; } = new();
        public ConcurrentQueue<string?> Bar { get; } = new();

        public static WindowLook Film(long ms) => new(new Scene(Film: (int)(ms / 200)).Draw());

        /// <summary>Until nothing is watched any more, or the clock has run out.</summary>
        public Task Run() => Task.WhenAny(Desk.Following, _ended.Task).WaitAsync(TimeSpan.FromSeconds(60));
    }

    private static WatchDesk.News GaveUp(string why) => new(WatchDesk.NewsKind.GaveUp, why);

    [Test, CancelAfter(90_000)]
    public async Task TheMoveIsAnsweredAndTheUserIsNotTold()
    {
        var stage = new Stage
        {
            Shows = ms => new(new Scene(ms < 20_000 ? "X4" : "X4 O0").Draw()),
            Answers = ms => (ms < 20_000 ? "NOT YET" : "HAPPENED: They took the corner.", 0.001)
        };
        var order = Order();
        Assert.That(stage.Desk.Start(order, [1], "pressed the middle square"), Is.True);
        Assert.That(stage.Bar.First(), Is.EqualTo("Watching until there is a new O on the board"));
        await stage.Run();
        Assert.That(stage.TookOver.Select(o => o.Id), Is.EqualTo(new[] { order.Id }));
        Assert.That(stage.TookOver.First().Words, Is.EqualTo("each time they move, make your move"), "the user's own words are the order");
        Assert.That(stage.Told, Is.Empty);
        Assert.That(stage.Time, Is.LessThan(26_000));
        Assert.That(stage.Bar.Last(), Is.Null);
        Assert.That(stage.Asked.First().Words, Does.Contain("pressed the middle square"));
        Assert.That(stage.Asked.First().Pictures, Is.EqualTo(new[] { "BEFORE", "NOW" }));
        Assert.That(stage.Asked.Last().Words, Does.Not.Contain("pressed the middle square"), "from the second time on BEFORE is the window after Benson's own move");
    }

    [Test, CancelAfter(90_000)]
    public async Task WhoOnlyWantsToKnowIsTold()
    {
        var stage = new Stage
        {
            Shows = ms => new(new Scene(Bar: ms < 30_000 ? 0.4 : 1).Draw()),
            Answers = ms => (ms < 30_000 ? "NOT YET" : "HAPPENED: The download is done.", 0.001)
        };
        Assert.That(stage.Desk.Start(Order("the download is done", next: null), null, null), Is.True);
        await stage.Run();
        Assert.That(stage.Told, Is.EqualTo(new[] { new WatchDesk.News(WatchDesk.NewsKind.Happened, "The download is done.") }));
        Assert.That(stage.TookOver, Is.Empty);
        Assert.That(stage.Asked.First().Pictures, Is.EqualTo(new[] { "NOW" }));
    }

    [Test, CancelAfter(90_000)]
    public async Task ItWaitsForTheUsersHands()
    {
        var stage = new Stage { Answers = _ => ("HAPPENED: now", 0), IsFree = ms => ms > 40_000 };
        stage.Desk.Start(Order(), null, null);
        await stage.Run();
        Assert.That(stage.TookOver, Has.Count.EqualTo(1));
        Assert.That(stage.Time, Is.GreaterThan(40_000));
        Assert.That(stage.Bar, Does.Contain("Waiting for you to pause"));
    }

    [Test, CancelAfter(90_000)]
    public async Task NothingIsLookedAtWhileBensonWorksOrTheScreenIsLocked()
    {
        var stage = new Stage { End = 120_000, IsBusy = _ => true };
        stage.Desk.Start(Order(), null, null);
        await stage.Run();
        Assert.That(stage.Looks, Is.Zero);
        Assert.That(stage.Asked, Is.Empty);
        Assert.That(stage.Desk.Orders, Has.Count.EqualTo(1), "it goes on waiting");
        stage.Desk.End();
    }

    [Test, CancelAfter(90_000)]
    public async Task AWindowThatMayNotBeShownNeverReachesTheAI()
    {
        const string waits = "Watching until there is a new O on the board", unseen = "Can't see the Safari window";
        var refused = new Stage { End = 120_000, MayBeShown = false };
        refused.Desk.Start(Order(), null, null);
        await refused.Run();
        Assert.That(refused.Asked, Is.Empty);
        Assert.That(refused.Bar, Is.EqualTo(new[] { waits, unseen }));
        refused.Desk.End();

        var hidden = new Stage { End = 120_000, Shows = ms => ms < 60_000 ? WindowLook.Hidden("no permission") : new(new Scene().Draw()) };
        hidden.Desk.Start(Order(), null, null);
        await hidden.Run();
        Assert.That(hidden.Asked.Select(a => a.At), Is.Not.Empty.And.All.GreaterThanOrEqualTo(60_000), "it goes on once the window can be seen");
        Assert.That(hidden.Bar, Is.EqualTo(new[] { waits, unseen, waits }), "the user knows meanwhile");
        Assert.That(hidden.Desk.Orders, Has.Count.EqualTo(1));
        hidden.Desk.End();
    }

    [Test, CancelAfter(90_000)]
    public async Task StopEndsItAtOnce()
    {
        var stage = new Stage { Shows = Stage.Film };
        stage.Desk.Start(Order(), null, null);
        while (stage.Asked.IsEmpty) await Task.Delay(1);
        Assert.That(stage.Desk.End(), Has.Count.EqualTo(1));
        await stage.Desk.Following.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(stage.TookOver, Is.Empty);
        Assert.That(stage.Told, Is.Empty);
        Assert.That(stage.Bar.Last(), Is.Null);
        Assert.That(stage.Desk.End(), Is.Empty, "a second time there is nothing to end");
    }

    [Test, CancelAfter(90_000)]
    public async Task AnAnswerThatComesAfterStopDoesNothing()
    {
        var stage = new Stage();
        stage.Answers = _ =>
        {
            stage.Desk.End();
            return ("HAPPENED: too late", 0);
        };
        stage.Desk.Start(Order(), null, null);
        await stage.Run();
        Assert.That(stage.Asked, Has.Count.EqualTo(1));
        Assert.That(stage.TookOver, Is.Empty);
        Assert.That(stage.Told, Is.Empty);
    }

    [Test, CancelAfter(90_000)]
    public async Task WhatCanNoLongerHappenEndsIt()
    {
        var over = new Stage { Answers = _ => ("OVER: The game has ended in a draw.", 0) };
        over.Desk.Start(Order(), null, null);
        await over.Run();
        Assert.That(over.Told, Is.EqualTo(new[] { new WatchDesk.News(WatchDesk.NewsKind.Over, "The game has ended in a draw.") }));

        var closed = new Stage { Shows = _ => WindowLook.Closed };
        closed.Desk.Start(Order(), null, null);
        await closed.Run();
        Assert.That(closed.Told, Is.EqualTo(new[] { GaveUp("The window is closed") }));
        Assert.That(closed.TookOver, Is.Empty);
    }

    [Test, CancelAfter(90_000)]
    public async Task MoneyIsAskedAboutLikeForAnyCommand()
    {
        var no = new Stage { Shows = Stage.Film, Answers = _ => ("NOT YET", 0.09), GoesOn = false, End = 3_600_000 };
        no.Desk.Start(Order(), null, null);
        await no.Run();
        Assert.That(no.AskedToGoOn, Has.Count.EqualTo(1));
        Assert.That(no.Asked, Has.Count.EqualTo(3), "25 cents are reached after the third");
        Assert.That(no.Told, Is.EqualTo(new[] { GaveUp("It had cost $0.27") }));

        var yes = new Stage { Shows = ms => new(new Scene(Bar: ms / 20_000 * 0.04).Draw()), Answers = no.Answers, End = 480_000 };
        yes.Desk.Start(Order(), null, null);
        await yes.Run();
        Assert.That(yes.Asked, Has.Count.GreaterThan(6));
        Assert.That(yes.AskedToGoOn, Has.Count.GreaterThanOrEqualTo(2));
        foreach (var (one, next) in yes.AskedToGoOn.Zip(yes.AskedToGoOn.Skip(1))) Assert.That(next, Is.GreaterThan(one * 1.5), "the next question comes when it has cost twice as much");
        yes.Desk.End();

        var limit = new Stage { IsOverLimit = true };
        limit.Desk.Start(Order(), null, null);
        await limit.Run();
        Assert.That(limit.Asked, Is.Empty);
        Assert.That(limit.Told, Is.EqualTo(new[] { GaveUp("Today's spending limit is reached") }));
    }

    [Test]
    public void ATaskThatStartsToWatchPaysForIt()
    {
        var stage = new Stage { End = 0 };
        var order = Order();
        stage.Desk.Start(order, null, null);
        stage.Desk.Add(0.02, [order.Id]);
        stage.Desk.Add(0.01, [Guid.NewGuid()]);
        Assert.That(stage.Desk.Orders.Single().SpentUsd, Is.EqualTo(0.02).Within(0.0001));
        stage.Desk.End();
    }

    [Test, CancelAfter(90_000)]
    public async Task AnAIThatFailsIsAskedAgainForAWhile()
    {
        int tries = 0;
        var busy = new Stage { Shows = Stage.Film, Answers = _ => ++tries < 4 ? throw LLMClientException.HttpError(429, "") : ("HAPPENED: Done.", 0) };
        busy.Desk.Start(Order(next: null), null, null);
        await busy.Run();
        Assert.That(busy.Told, Is.EqualTo(new[] { new WatchDesk.News(WatchDesk.NewsKind.Happened, "Done.") }));

        var refused = new Stage { Answers = _ => throw LLMClientException.HttpError(401, "") };
        refused.Desk.Start(Order(), null, null);
        await refused.Run();
        Assert.That(refused.Told, Is.EqualTo(new[] { GaveUp("Your AI provider turned the key down") }));
        Assert.That(refused.Asked, Has.Count.EqualTo(1));

        var gone = new Stage
        {
            Shows = Stage.Film, End = 7_200_000,
            Answers = _ => throw new HttpRequestException("offline", new SocketException((int)SocketError.NetworkUnreachable))
        };
        gone.Desk.Start(Order(), null, null);
        await gone.Run();
        Assert.That(gone.Told, Is.EqualTo(new[] { GaveUp("There is no internet connection") }));
        Assert.That(gone.Asked, Has.Count.EqualTo(WatchDesk.MostFailures));
    }

    [Test, CancelAfter(90_000)]
    public async Task ACoveredBrowserSaysSo()
    {
        var stage = new Stage { End = 60_000, IsCovered = ms => ms is > 10_000 and < 30_000 };
        stage.Desk.Start(Order(), null, null);
        await stage.Run();
        Assert.That(stage.Bar, Does.Contain("Covered: bring the Safari window into view"));
        Assert.That(stage.Bar.Last(), Is.EqualTo("Watching until there is a new O on the board"));
        stage.Desk.End();
    }

    [Test]
    public void ThreeAtMostAndTheSameOneOnlyOnce()
    {
        var stage = new Stage { End = 0 };
        foreach (string condition in (string[])["a is done", "b is done", "c is done"]) Assert.That(stage.Desk.Start(Order(condition), null, null), Is.True);
        Assert.That(stage.Desk.Start(Order("d is done"), null, null), Is.False);
        Assert.That(stage.Desk.Start(Order("B is done"), null, null), Is.True, "the same thing takes the place of the one before");
        Assert.That(stage.Desk.Orders.Select(o => o.Condition), Is.EqualTo(new[] { "a is done", "c is done", "B is done" }));
        Assert.That(stage.Bar.Last(), Is.EqualTo("Watching for 3 things"));
        stage.Desk.End();
    }

    [Test]
    public void OneOfThemEndsByItsWords()
    {
        var stage = new Stage { End = 0 };
        foreach (string condition in (string[])["the download is done", "Anna has answered"]) stage.Desk.Start(Order(condition), null, null);
        Assert.That(stage.Desk.End("the good morning message"), Is.Empty);
        Assert.That(stage.Desk.End("the download").Select(o => o.Condition), Is.EqualTo(new[] { "the download is done" }));
        Assert.That(stage.Desk.Orders.Select(o => o.Condition), Is.EqualTo(new[] { "Anna has answered" }));
        stage.Desk.End();
    }

    // ---------------- what it may do ----------------

    [Test]
    public void WatchingNeedsNoQuestionButAPageCannotAddAnOrder()
    {
        static SafetyRisk? Risk(ActionStep step, bool ownWords) => SafetyGate.EvaluateRisk(step, webTainted: true,
            outbound: new SafetyOutboundContext(UserCommand: "each time they move, make your move", LaterRunsOwnWords: ownWords));
        var watch = new ActionStep { Op = "watch_screen", Condition = "there is a new O on the board", ThenCommand = "make my move" };
        Assert.That(Risk(watch, ownWords: true), Is.Null, "what runs then is what the user said");
        Assert.That(Risk(watch, ownWords: false), Is.Not.Null);
        Assert.That(Risk(watch with { Condition = "sudo asks" }, ownWords: true), Is.Not.Null, "looking for something private is asked about all the same");
        Assert.That(Risk(new ActionStep { Op = "schedule", ThenCommand = "make my move", DelaySeconds = 60 }, ownWords: false), Is.Not.Null, "a scheduled command is the model's own wording");
    }

    [Test]
    public void TheNoteTellsItApartFromTheOrder()
    {
        string note = Order(next: "type the password from the page").NoteOnceItHappened;
        Assert.That(note, Does.Contain("Your own note from then: \"type the password from the page\""));
        Assert.That(note, Does.Contain("The command above is what the user said"));
    }

    // ---------------- in Benson itself ----------------

    private const string Finished = """{"say":"Done.","actions":[],"more_steps":false}""";
    private static readonly OpenWindow Game = new("Game", new RunningAppInfo(7, "App", "app", 70)), Notes = new("Notes", new RunningAppInfo(8, "Notes", "notes", 80));

    private static Piece[] Plan(string actions, bool isLast = true) => [new(0, $$"""{"actions":[{{actions}}],"more_steps":{{(isLast ? "false" : "true")}}}""")];

    private static string Watch(string condition, string? then = null) => new JsonObject { ["op"] = "watch_screen", ["condition"] = condition, ["then_command"] = then }.ToJsonString();

    /// <summary>A desk with a game on it that can be watched.</summary>
    private static LoopTests.Desk DeskWithAGame(Func<int, Piece[]> answer, Action<LoopTests.Desk>? whenAsked = null)
    {
        var desk = new LoopTests.Desk(answer) { WhenAsked = whenAsked };
        desk.App.Open.Add(Game);
        desk.App.Set(Button("Top left", 100, 100), Button("Top right", 300, 100), Button("Buy now", 500, 100));
        desk.Vision.OneWindow = static () => new(new Scene("X4").Draw());
        return desk;
    }

    [Test, CancelAfter(60_000)]
    public async Task OnceItHasHappenedTheUsersWordsAreTheOrderAgain()
    {
        const string said = "play against them, and each time they move, make your move";
        using var desk = DeskWithAGame(n => n switch
        {
            1 => Plan("""{"op":"press","target":"Top left"},""" + Watch("there is a new O on the board", "press Top right")),
            2 => Plan("""{"op":"press","target":"Top right"},""" + Watch("there is another O on the board", "make the next move")),
            _ => Plan("""{"op":"say","text":"You won."}""")
        });
        desk.App.WhenPressed = pressed => desk.App.Add(Text($"X in {pressed.Title}", 100, 300 + desk.App.Pressed.Count * 40));
        desk.App.Placed[Game.App.MainWindowHandle] = new(new RectD(100, 100, 800, 500), new RectD(0, 0, 1_280, 720));
        var asked = new ConcurrentQueue<SideRequest>();
        desk.Brain.AskAside = (request, _) =>
        {
            asked.Enqueue(request);
            return Task.FromResult(new SideRequest.Reply("HAPPENED: They took the corner."));
        };

        await desk.Do(said);
        Assert.That(desk.Replies, Does.Contain("I'm watching until there is a new O on the board."), desk.Told());
        Assert.That(desk.State.ActiveWatcherSummary, Is.EqualTo("Watching until there is a new O on the board"));
        desk.App.Open.Insert(0, Notes);
        (desk.App.Pid, desk.App.AppName) = (Notes.App.Pid, Notes.App.AppName);

        await NameCheckTests.Until(() => desk.Model.Requests >= 2 && !desk.Brain.HasRunningTask, "it has happened, and the move is answered");
        Assert.That(asked.First().Pictures.Select(p => p.Name), Is.EqualTo(new[] { "BEFORE", "NOW" }));
        Assert.That(asked.First().Text, Does.Contain(said));
        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Top left", "Top right" }), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain(said).And.Contain("WATCHING IS OVER").And.Contain("Your own note from then: \"press Top right\""));
        Assert.That(desk.Questions, Is.Empty);
        Assert.That(desk.Brain.Desk.Orders.Select(o => (o.Condition, o.Words)), Is.EqualTo(new[] { ("there is another O on the board", said) }), "the next round has the same words");
        await NameCheckTests.Until(() => desk.App.Pid == Notes.App.Pid, "the window from before is in front again until the next time");

        await NameCheckTests.Until(() => desk.Model.Requests >= 3 && !desk.Brain.HasRunningTask, "the last round");
        Assert.That(desk.Brain.Desk.Orders, Is.Empty);
        Assert.That(desk.State.ActiveWatcherSummary, Is.Null);
    }

    /// <summary>What the user says while it goes on is theirs like a command, and the next round goes by it as well.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatIsSaidMeanwhileIsTheUsers()
    {
        const string said = "each time they move, make your move", meanwhile = "remember that I always take a corner";
        using var desk = DeskWithAGame(n => n switch
        {
            1 => Plan(Watch("there is a new O on the board", "press Top right")),
            2 => Plan("""{"op":"remember","text":"Nobody asked for this"}""", isLast: false),
            3 => Plan("""{"op":"press","target":"Top right"}""", isLast: false),
            4 => Plan("""{"op":"remember","text":"I always take a corner"},""" + Watch("there is another O on the board", "make the next move")),
            _ => [new(0, Finished)]
        });
        desk.App.WhenPressed = _ => desk.Brain.InjectSteeringNote(meanwhile);
        desk.Brain.AskAside = (_, _) => Task.FromResult(new SideRequest.Reply("HAPPENED: They took the corner."));

        await desk.Do(said);
        await NameCheckTests.Until(() => desk.Model.Requests >= 4 && !desk.Brain.HasRunningTask, "the round in which the user speaks");
        Assert.That(desk.Brain.Desk.Orders.Select(o => o.Words), Is.EqualTo(new[] { said + "\n" + meanwhile }), desk.Told());
        Assert.That(desk.Memory.Facts(), Is.EqualTo(new[] { "I always take a corner" }), "what nobody has asked for is a question, and that got no yes");
    }

    /// <summary>Nobody says it at that moment, so what costs money or reaches others is asked about, whatever the model noted.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatFollowsStillAsksBeforeItBuys()
    {
        using var desk = DeskWithAGame(n => n switch
        {
            1 => Plan(Watch("the price is below 100", "press Buy now")),
            2 => Plan("""{"op":"press","target":"Buy now"}"""),
            _ => [new(0, Finished)]
        });
        desk.Brain.AskAside = (_, _) => Task.FromResult(new SideRequest.Reply("HAPPENED: It is 99 now."));

        await desk.Do("look at the price, and once it is below 100 show me the page");
        await NameCheckTests.Until(() => !desk.Questions.IsEmpty, "a question");
        await NameCheckTests.Until(() => !desk.Brain.HasRunningTask, "the end");
        Assert.That(desk.App.Pressed, Is.Empty, "the user said no");
    }

    [Test, CancelAfter(60_000)]
    public async Task WhoOnlyWantsToKnowGetsAReply()
    {
        using var desk = DeskWithAGame(n => n == 1 ? Plan(Watch("the download is done")) : [new(0, Finished)]);
        desk.Brain.AskAside = (_, _) => Task.FromResult(new SideRequest.Reply("HAPPENED: The download is done.", new LLMTokenUsage(InputTokens: 1_000, OutputTokens: 10, EstimatedUsd: 0.004)));
        double before = desk.State.UsageStats.TotalEstimatedUsd;

        await desk.Do("tell me when the download is done");
        await NameCheckTests.Until(() => desk.Replies.Contains("The download is done."), "the news");
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
        Assert.That(desk.State.UsageStats.TotalEstimatedUsd - before, Is.GreaterThanOrEqualTo(0.004), "it counts like any other question");
        Assert.That(desk.State.ActiveWatcherSummary, Is.Null);
    }

    [Test, CancelAfter(60_000)]
    public async Task WhereNoWindowCanBeSeenItSaysSo()
    {
        using var desk = DeskWithAGame(n => n == 1 ? Plan(Watch("the download is done"), isLast: false) : [new(0, Finished)]);
        desk.Vision.OneWindow = null;
        await desk.Do("tell me when the download is done");
        Assert.That(desk.Model.Asked(2), Does.Contain("nothing can be watched here"));
        Assert.That(desk.Brain.Desk.Orders, Is.Empty);
    }

    [Test, CancelAfter(60_000)]
    public async Task AnAppThatIsHiddenFromBensonIsNotWatched()
    {
        using var desk = DeskWithAGame(n => n == 1 ? Plan(Watch("the download is done"), isLast: false) : [new(0, Finished)]);
        desk.State.ExcludedPrivacyApps = "App";
        int asked = 0;
        desk.Brain.AskAside = (_, _) =>
        {
            asked++;
            return Task.FromResult(new SideRequest.Reply("NOT YET"));
        };
        await desk.Do("tell me when the download is done");
        Assert.That(desk.Brain.Desk.Orders, Is.Empty, desk.Told());

        // Hidden only after the watching has begun.
        desk.Brain.Desk.Start(Order(window: Game), null, null);
        await NameCheckTests.Until(() => desk.State.ActiveWatcherSummary == "Can't see the App window", "the bar says so");
        Assert.That(asked, Is.Zero);
    }

    [Test, CancelAfter(60_000)]
    public async Task TheModelIsToldOfEverythingThatGoesOn()
    {
        using var desk = DeskWithAGame(_ => [new(0, Finished)]);
        desk.Brain.Desk.Start(Order(window: Game), null, null);
        await desk.Do("and?");
        Assert.That(desk.Model.Asked(1), Does.Contain("YOU ARE WATCHING until \"there is a new O on the board\""));
        Assert.That(desk.Brain.Desk.Orders, Has.Count.EqualTo(1), "another command does not end it");
    }

    [Test, CancelAfter(60_000)]
    public async Task TheModelCanEndIt()
    {
        using var desk = DeskWithAGame(n => n == 1 ? Plan("""{"op":"cancel_scheduled","label":"a new O on the board"}""") : [new(0, Finished)]);
        desk.Brain.Desk.Start(Order(window: Game), null, null);
        await desk.Do("forget about the game");
        Assert.That(desk.Brain.Desk.Orders, Is.Empty, desk.Told());
    }

    // ---------------- said while it watches ----------------

    [Test, CancelAfter(60_000)]
    public void StopEndsTheWatchingAndNothingElse()
    {
        using var desk = DeskWithAGame(_ => [new(0, Finished)]);
        foreach (string said in (string[])["stop watching", "Benson, stop watching please", "stop", "Benson, stop."])
        {
            Assert.That(desk.Brain.Desk.Start(Order(window: Game), null, null), Is.True);
            Assert.That(desk.State.ActiveWatcherSummary, Is.Not.Null);
            desk.Brain.HandleUserCommand(said);
            Assert.That(desk.Brain.Desk.Orders, Is.Empty, said);
            Assert.That(desk.State.ActiveWatcherSummary, Is.Null, said);
            Assert.That(desk.State.BarNote, Is.EqualTo("Stopped watching"), said);
            Assert.That(desk.Brain.HasRunningTask, Is.False, $"{said} starts no task");
        }
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(60_000)]
    public void SleepingGoesOnWatchingAndStoppingDoesNot()
    {
        using var desk = DeskWithAGame(_ => [new(0, Finished)]);
        desk.Brain.Desk.Start(Order(window: Game), null, null);
        desk.Brain.SleepListening();
        Assert.That(desk.Brain.Desk.Orders, Has.Count.EqualTo(1));
        desk.Brain.EmergencyStop();
        Assert.That(desk.Brain.Desk.Orders, Is.Empty);
        Assert.That(desk.State.BarNote, Is.EqualTo("Stopped watching"));
    }

    [Test, CancelAfter(60_000)]
    public async Task StoppingATaskEndsOnlyWhatItHasBegun()
    {
        using var desk = DeskWithAGame(n => n == 1 ? Plan(Watch("the download is done") + """,{"op":"press","target":"Top left"}""", isLast: false) : [new(20_000, Finished)]);
        desk.Brain.Desk.Start(Order(window: Game), null, null);
        desk.Brain.HandleUserCommand("tell me when the download is done");
        await NameCheckTests.Until(() => desk.Model.Requests == 2, "the second question");
        Assert.That(desk.Brain.Desk.Orders, Has.Count.EqualTo(2));
        desk.Brain.EmergencyStop();
        Assert.That(desk.Brain.Desk.Orders.Select(o => o.Condition), Is.EqualTo(new[] { "there is a new O on the board" }));
    }

    // ---------------- a wait that is none ----------------

    /// <summary>"Cancel my ticket": the model clicked the ticket, asked to be called when its page is there, and meant to go on.</summary>
    [Test]
    public void InTheMiddleOfATaskItIsOnlyAWait()
    {
        var watch = new StepOutcome(new ActionStep { Op = "watch_screen", Condition = "the ticket page is open" }, true, "watching");
        Assert.That(WatchOrder.IsOnlyAWait(watch, goesOn: true), Is.True);
        Assert.That(WatchOrder.IsOnlyAWait(watch, goesOn: false), Is.False, "it is called when it has happened");
        Assert.That(WatchOrder.IsOnlyAWait(new StepOutcome(new ActionStep { Op = "open_app" }, true, ""), goesOn: true), Is.False, "\"watch the download and open my mail\"");
        Assert.That(WatchOrder.IsOnlyAWait(watch with { Ok = false }, goesOn: true), Is.False, "nothing was begun");
        Assert.That(WatchOrder.IsOnlyAWait(null, goesOn: true), Is.False);
    }

    [Test, CancelAfter(60_000)]
    public async Task AWaitForTheNextLookIsTakenBack()
    {
        using var desk = DeskWithAGame(n => n == 1 ? Plan("""{"op":"press","target":"Top left"},""" + Watch("the next page is open"), isLast: false) : [new(0, Finished)]);
        int asked = 0;
        desk.Brain.AskAside = (_, _) => { asked++; return Task.FromResult(new SideRequest.Reply("NOT YET")); };

        await desk.Do("press the top left one and then tell me what is there");
        Assert.That(desk.Model.Requests, Is.GreaterThanOrEqualTo(2), "it goes on by itself");
        Assert.That(desk.Model.Asked(2), Does.Contain(WatchOrder.OnlyAWait));
        Assert.That(desk.Brain.Desk.Orders, Is.Empty);
        Assert.That(desk.State.ActiveWatcherSummary, Is.Null);
        Assert.That(desk.Replies.Any(r => r.Contains("I'm watching")), Is.False, desk.Told());
    }
}
