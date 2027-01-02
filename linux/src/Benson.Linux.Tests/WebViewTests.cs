using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.Platform.Web;
using Benson.Linux.UI;
using Benson.Tests;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>What can be known about the web view without one, and the cards of the background tasks on a screen that nobody sees.</summary>
[TestFixture]
public sealed class WebViewTests
{
    private HeadlessUnitTestSession _session = null!;
    private string _folder = string.Empty;

    [OneTimeSetUp]
    public void Start()
    {
        _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        _folder = Path.Combine(Path.GetTempPath(), $"benson-web-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_folder);
    }

    [OneTimeTearDown]
    public void Stop()
    {
        _session.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private Task Ui(Func<Task> action) => _session.Dispatch(async () =>
    {
        await action();
        return true;
    }, CancellationToken.None);

    // ---------------- what WebKitGTK does not say ----------------

    private sealed class Owner(Func<string, bool, bool> mayGo) : IWebPageOwner
    {
        public List<(string Address, bool IsMainFrame)> Asked { get; } = [];
        public bool MayGo(string address, bool isMainFrame)
        {
            Asked.Add((address, isMainFrame));
            return mayGo(address, isMainFrame);
        }
        public void WentTo(Uri address) { }
        public void DidNotOpen(string why) { }
        public void WantedToDownload() { }
        public Uri? WantsWindow(string address) => null;
        public void Crashed() { }
        public void Said(string text) { }
        void IWebPageOwner.Asked(string question) { }
    }

    /// <summary>It can't be told whether the page would go there or a frame in it, so the stricter of the two rules counts.</summary>
    [Test]
    public void AFrameIsNeverLetInWhereThePageItselfMayNotGo()
    {
        var owner = new Owner(static (address, isMainFrame) => !isMainFrame || !address.Contains("bank"));
        Assert.That(WebPageRules.MayGo(owner, "https://shop.example/"), Is.True);
        Assert.That(WebPageRules.MayGo(owner, "https://bank.example/"), Is.False);
        foreach (string outside in new[] { "file:///etc/hosts", "mailto:someone@example.com", "about:blank", "ftp://shop.example/", "HTTPS://bank.example/" }) WebPageRules.MayGo(owner, outside);
        Assert.That(owner.Asked, Has.All.Matches<(string, bool IsMainFrame)>(static a => a.IsMainFrame));
        owner.Asked.Clear();
        foreach (string made in new[] { "about:srcdoc", "data:text/html,x", "blob:https://shop.example/1", "DATA:text/html,x" })
        {
            Assert.That(WebPageRules.MayGo(owner, made), Is.True, "a page draws such things into its frames");
            Assert.That(WebPageRules.IsMadeByPage(made), Is.True, "and is stopped when it becomes one itself");
        }
        Assert.That(owner.Asked, Has.All.Matches<(string, bool IsMainFrame)>(static a => !a.IsMainFrame));
        Assert.That(WebPageRules.IsMadeByPage("https://shop.example/data:"), Is.False);
    }

    [TestCase("undefined:3:7: Error: the page is not ready", "Error: the page is not ready")]
    [TestCase("https://shop.example/a:12:3: TypeError: x is null", "TypeError: x is null")]
    [TestCase("Error: at 3:7: no", "Error: at 3:7: no")]
    [TestCase("something else", "something else")]
    public void AnErrorSaysWhatAndNotWhere(string said, string words) => Assert.That(WebPageRules.ScriptError(said), Is.EqualTo(words));

    [Test]
    public void NothingIsLoadedWhereThereIsNoWebView()
    {
        if (OperatingSystem.IsLinux()) Assert.Ignore("There may be one here.");
        Assert.That(WebKit.IsInstalled, Is.False);
    }

    // ---------------- the cards ----------------

    private sealed class Table : IAsyncDisposable
    {
        public ScriptedPages Pages { get; } = new();
        public AppState State { get; }
        public ErrandDesk Desk { get; }
        public ErrandCardWindow Window { get; }
        public List<Errand> Opened { get; } = [];
        public List<string> Copied { get; } = [];
        public int TimesPictured { get; private set; }
        /// <summary>What the AI answers next, for each task by its name.</summary>
        public Dictionary<string, TaskCompletionSource<string>> Next { get; } = [];

        private sealed class NoSites : IErrandMemory
        {
            public IReadOnlyList<string> PersonalSites { get; set; } = [];
        }

        public Table(string folder)
        {
            State = UiTests.NewState(folder).State;
            Desk = new ErrandDesk(Pages, new NoSites());
            Window = new ErrandCardWindow(State, Desk, new ErrandCardMeans
            {
                Picture = (_, reuse) =>
                {
                    TimesPictured++;
                    var pixels = reuse ?? new byte[118 * 78 * 4];
                    Array.Fill(pixels, (byte)200);
                    return Task.FromResult<PagePicture?>(new PagePicture(pixels, 118, 78, 118 * 4));
                },
                OpenPage = errand =>
                {
                    Opened.Add(errand);
                    Desk.Open(errand);
                },
                ClosePage = () => Desk.LetGo(),
                Copy = Copied.Add,
                Screens = static () => [new TopBarScreen("one", new RectD(0, 0, 1_440, 900), new RectD(0, 30, 1_440, 870))]
            });
        }

        public Errand Begin(string name)
        {
            Next[name] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Desk.Begin(name, "find a mug", null, new ErrandRules(), new ErrandDesk.Means
            {
                Ask = async (_, ct) =>
                {
                    string answer = await Next[name].Task.WaitAsync(ct);
                    Next[name] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    return answer;
                },
                Refusal = static _ => null
            });
            return Desk.Errands[^1];
        }

        public async Task Until(Func<bool> isSo, string what)
        {
            for (int i = 0; i < 400; i++)
            {
                Dispatcher.UIThread.RunJobs();
                if (isSo()) return;
                await Task.Delay(10);
            }
            Assert.Fail($"It never came to this: {what}");
        }

        public IEnumerable<string?> Texts => Window.GetLogicalDescendants().OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text);
        /// <summary>Where the corner to pull at is marked.</summary>
        public IEnumerable<(Avalonia.Layout.HorizontalAlignment, Avalonia.Layout.VerticalAlignment)> Marks => Window.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>()
            .Where(static p => p.Width == ErrandCorner.Size).Select(static p => (p.HorizontalAlignment, p.VerticalAlignment)).Distinct();
        public Button Button(string label) => Window.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == label || AutomationProperties.GetName(b) == label);
        public Control Named(string name) => Window.GetLogicalDescendants().OfType<Control>().Single(c => AutomationProperties.GetName(c) == name);

        public void Press(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        public Point Middle(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;

        public void Click(Point at)
        {
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        public ValueTask DisposeAsync()
        {
            foreach (var errand in Desk.Errands) Desk.Close(errand);
            Window.DisposeCards();
            return ValueTask.CompletedTask;
        }
    }

    [Test, CancelAfter(60_000)]
    public Task TheCardShowsATaskAndTakesItsAnswers() => Ui(async () =>
    {
        await using var table = new Table(_folder);
        Assert.That(table.Window.IsVisible, Is.False, "there is nothing to show");
        var mugs = table.Begin("Mugs");
        await table.Until(() => table.Window.IsVisible, "the card comes up");
        Assert.That(table.Texts, Does.Contain("Mugs"));
        await table.Until(() => table.TimesPictured > 0, "it shows the page");
        var place = table.Window.ScreenRect()!.Value;
        Assert.That((place.Right, place.Bottom, place.Width), Is.EqualTo((1_424.0, 884.0, ErrandSpot.UsualWidth)), "the corner at the bottom right");
        Assert.That(table.Marks, Is.EqualTo(new[] { (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top) }), "the corner that moves is marked");

        // A question of the AI's. What is being typed stays while the words around it change.
        table.Next["Mugs"].SetResult("""{"steps":[{"op":"ask","text":"Which colour?"}]}""");
        await table.Until(() => table.Window.Inside.Answer is not null, "it asks");
        Assert.That(table.Texts, Does.Contain("Which colour?"));
        var answer = table.Window.Inside.Answer!;
        answer.Text = "blue";
        table.Window.Sync();
        Assert.That((table.Window.Inside.Answer, answer.Text), Is.EqualTo((answer, "blue")));
        table.Press(table.Button("Send"));
        await table.Until(() => !mugs.IsAsking, "it goes on");

        // It is done. Its words can be copied, and its page opened.
        table.Next["Mugs"].SetResult("""{"steps":[{"op":"done","text":"A blue mug costs R120."}]}""");
        await table.Until(() => table.Texts.Contains("A blue mug costs R120."), "it is done");
        table.Press(table.Button(ErrandFace.Copy));
        Assert.That(table.Copied, Is.EqualTo(new[] { "A blue mug costs R120." }));
        table.Press(table.Button(ErrandFace.OpenPage));
        await table.Until(() => table.Texts.Contains(ErrandFace.OpenInItsWindow), "the picture makes room");
        Assert.That(table.Opened, Is.EqualTo(new[] { mugs }));

        table.Press(table.Button("Close"));
        await table.Until(() => !table.Window.IsVisible, "the card goes with the last task");
        Assert.That(table.Pages.Made[0].IsClosed, Is.True);
    });

    [Test, CancelAfter(60_000)]
    public Task AYesCountsOnlyOnceItCouldBeRead() => Ui(async () =>
    {
        await using var table = new Table(_folder);
        var order = table.Begin("Order");
        table.Next["Order"].SetResult("""{"steps":[{"op":"open","url":"https://shop.example/"}]}""");
        await table.Until(() => order.Looks > 1, "it has seen the page");
        table.Next["Order"].SetResult("""{"steps":[{"op":"click","id":"e3"}]}""");
        await table.Until(() => order.IsAsking, "to order something needs a yes");
        await table.Until(() => table.Window.GetLogicalDescendants().OfType<Button>().Any(static b => b.Content as string == ErrandFace.Yes), "the buttons are there");
        table.Press(table.Button(ErrandFace.Yes));
        Assert.That(order.IsAsking, Is.True, "a click that was meant for something else");
        Assert.That(table.Pages.Made[0].Thanks, Is.Null);
        await table.Until(() => table.Button(ErrandFace.Yes).Opacity == 1, "it can be pressed now");
        table.Press(table.Button(ErrandFace.Yes));
        await table.Until(() => table.Pages.Made[0].Thanks is not null, "it is ordered");
    });

    [Test, CancelAfter(60_000)]
    public Task TheCardsAreMovedPulledAndFolded() => Ui(async () =>
    {
        await using var table = new Table(_folder);
        var mugs = table.Begin("Mugs");
        var plates = table.Begin("Plates");
        await table.Until(() => table.Window.IsVisible && table.Texts.Contains("Plates") && table.Texts.Contains("Mugs"), "both are there");
        Assert.That(table.Desk.Front, Is.EqualTo(plates));
        Assert.That(table.Marks, Is.Empty, "the corner is not the corner of all of them");

        // A click on the line of the other one brings its page up.
        table.Click(table.Middle(table.Named("Mugs, working")));
        await table.Until(() => table.Desk.Front == mugs, "the other page");
        await table.Until(() => table.Window.GetLogicalDescendants().OfType<Control>().Any(static c => AutomationProperties.GetName(c) == "Plates, working"), "it is a line now");

        // A press that moves is no click: the cards go along and stay there.
        var before = table.Window.ScreenRect()!.Value;
        var hold = table.Middle(table.Named("Open the page of Mugs"));
        table.Window.MouseDown(hold, MouseButton.Left);
        table.Window.MouseMove(hold + new Point(-40, -30), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        var moved = table.Window.ScreenRect()!.Value;
        table.Window.MouseUp(hold, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.That((moved.X, moved.Y), Is.EqualTo((before.X - 40, before.Y - 30)));
        Assert.That(table.Opened, Is.Empty);
        Assert.That(table.State.BackgroundTaskCard, Is.Not.EqualTo(new ErrandSpot()), "the place is kept");

        // Pulled at its left side, it is wider, and its right side stays.
        double right = table.Window.ScreenRect()!.Value.Right;
        var side = new Point(1, table.Window.ClientSize.Height / 2);
        table.Window.MouseDown(side, MouseButton.Left);
        table.Window.MouseMove(side + new Point(-60, 0), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        table.Window.MouseUp(side, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.That(table.State.BackgroundTaskCard.Width, Is.GreaterThan(ErrandSpot.UsualWidth));
        Assert.That(table.Window.ScreenRect()!.Value.Right, Is.EqualTo(right).Within(1));

        // A line for each, and a click opens them again.
        table.Press(table.Button(ErrandFace.FoldHelp));
        await table.Until(() => table.Window.Inside.Cards.Shape == ErrandCardShape.Folded && Math.Abs(table.Window.ClientSize.Width - ErrandCards.LineWidth) < 1, "a line each");
        Assert.That(table.Window.ClientSize.Height, Is.EqualTo(2 * 34 + 6).Within(1));
        table.Click(table.Middle(table.Named("Plates, working")));
        await table.Until(() => table.Window.Inside.Cards.Shape == ErrandCardShape.Card && table.Desk.Front == plates, "a card again");

        // The whole screen, until something else begins.
        table.Press(table.Button(ErrandFace.FullHelp));
        await table.Until(() => table.Window.Inside.Cards.Shape == ErrandCardShape.Full, "the whole screen");
        Assert.That(table.Texts, Is.SupersetOf(new[] { "Mugs", "Plates" }));
        table.State.Phase = JarvisPhase.Acting;
        await table.Until(() => table.Window.Inside.Cards.Shape == ErrandCardShape.Card, "Benson needs the screen itself");

        // A click of Benson's under the cards goes through them, and one elsewhere is none of their business.
        table.State.Phase = JarvisPhase.Sleeping;
        Assert.That(await table.Window.WithDodgeAsync(table.Window.ScreenRect()!.Value.Center, static () => Task.FromResult(7)), Is.EqualTo(7));
        Assert.That(await table.Window.WithDodgeAsync(new PointD(5, 5), static () => Task.FromResult(8)), Is.EqualTo(8));
    });

    /// <summary>Saves pictures of the cards. Opt-in, like <see cref="BarSnapshotTests"/>.</summary>
    [Test, CancelAfter(60_000)]
    public Task SaveTheCards()
    {
        string? folder = Environment.GetEnvironmentVariable("BENSON_BAR_SNAPSHOT_DIR");
        if (string.IsNullOrEmpty(folder)) Assert.Ignore("Set BENSON_BAR_SNAPSHOT_DIR to save pictures of the cards.");
        Directory.CreateDirectory(folder!);
        return Ui(async () =>
        {
            await using var table = new Table(_folder);
            async Task Save(string name)
            {
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(40);
                    Dispatcher.UIThread.RunJobs();
                }
                table.Window.CaptureRenderedFrame()!.Save(Path.Combine(folder!, $"linux-card-{name}.png"));
            }
            table.Begin("Train times");
            var mugs = table.Begin("Blue mugs");
            await table.Until(() => table.Window.IsVisible, "the card");
            await Save("working");
            table.Next["Blue mugs"].SetResult("""{"steps":[{"op":"ask","text":"There are two shops with a blue mug. Shall I take the cheaper one, or the one that is nearer?"}]}""");
            await table.Until(() => mugs.IsAsking, "a question");
            await Save("asking");
            table.Window.Inside.Answer!.Text = "The nearer one";
            await Save("answering");
            table.Press(table.Button("Send"));
            table.Next["Blue mugs"].SetResult("""{"steps":[{"op":"open","url":"https://shop.example/"}]}""");
            await table.Until(() => mugs.Looks > 2, "the page");
            table.Next["Blue mugs"].SetResult("""{"steps":[{"op":"click","id":"e3"}]}""");
            await table.Until(() => mugs.IsAsking, "a yes or no");
            await Save("yes-or-no");
            table.Press(table.Button(ErrandFace.No));
            await table.Until(() => !mugs.IsAsking, "it goes on");
            table.Next["Blue mugs"].SetResult("""{"steps":[{"op":"done","text":"The nearer shop has the blue mug for R120, and it is in stock."}]}""");
            await table.Until(() => mugs.State.IsOver, "the end");
            await Save("done");
            table.Press(table.Button(ErrandFace.FoldHelp));
            await Save("folded");
            table.Window.Inside.Cards.Unfold();
            table.Window.Sync();
            table.Press(table.Button(ErrandFace.FullHelp));
            // There is no screen here to fill.
            (table.Window.Width, table.Window.Height) = (1_440, 900);
            await Save("full");
        });
    }

    // ---------------- the settings ----------------

    private sealed class NoScreens : IMiniAppScreens
    {
        public List<string> Opened { get; } = [];
        public string Engine => "none";
        public Task<ISealedPage?> MakeSealedPageAsync(string? saved = null) => Task.FromResult<ISealedPage?>(null);
        public IMiniAppScreen Make(MiniAppWindow window, int others)
        {
            Opened.Add(window.Name);
            return new Nothing();
        }

        private sealed class Nothing : IMiniAppScreen
        {
            public void Update() { }
            public Task<bool> ShowAsync(MiniApp app, Func<bool> isStillWanted) => Task.FromResult(true);
            public void BringForward() { }
            public void Close() { }
        }
    }

    [Test, CancelAfter(60_000)]
    public Task TheMiniAppsPageOpensRenamesAndForgets() => Ui(async () =>
    {
        var store = new MiniAppStore(Path.Combine(_folder, "apps"));
        var screens = new NoScreens();
        var windows = new MiniAppWindows(store, screens);
        var page = new MiniAppsPage(windows);
        var window = new Window { Content = page, Width = 600, Height = 500 };
        window.Show();
        IEnumerable<string?> Texts() => page.GetLogicalDescendants().OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text);
        async Task Until(string words)
        {
            for (int i = 0; i < 300 && !Texts().Contains(words); i++)
            {
                await Task.Delay(10);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.That(Texts(), Does.Contain(words));
        }
        Assert.That(Texts(), Is.SupersetOf(new[] { MiniAppsText.EmptyTitle, MiniAppsText.Footer }));
        var app = new MiniApp(Guid.NewGuid(), "Tip Calculator", "<p>tips</p>");
        store.Keep(app);
        await Until("Tip Calculator");
        var open = page.GetLogicalDescendants().OfType<Button>().Single(static b => b.Content as string == MiniAppsText.Open);
        open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.That(screens.Opened, Is.EqualTo(new[] { "Tip Calculator" }));
        page.Rename(store.All[0]);
        page.GetLogicalDescendants().OfType<TextBox>().Single().Text = "Tips";
        page.GetLogicalDescendants().OfType<Button>().Single(static b => b.Content as string == MiniAppsText.RenameButton).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until("Tips");
        windows.Forget(store.All[0]);
        await Until(MiniAppsText.EmptyTitle);
        window.Close();
    });
}
