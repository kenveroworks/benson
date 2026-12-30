using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// The card about an update: once for every version, at a moment when somebody is there and Benson is not in use. The Mac has
/// the same tests (UpdateNewsTests).
/// </summary>
[TestFixture]
public sealed class UpdateNewsTests
{
    /// <summary>An app that is made up, on a clock that only the test moves.</summary>
    private sealed class Stage
    {
        public Stage(UpdateCardMemory? memory = null)
        {
            Memory = memory ?? new();
            News = new UpdateNews(new UpdateNews.Means
            {
                IsRightMoment = () => IsRight,
                IsPointerOnCard = () => IsPointerOnCard,
                Show = card => Shown.Add(card?.Title ?? "-"),
                Notes = () =>
                {
                    TimesAsked++;
                    return Task.FromResult(Newest);
                },
                CanUpdate = () => CanUpdate,
                InstallsWhenIdle = () => InstallsWhenIdle,
                Update = () =>
                {
                    Did.Add("update");
                    return Starts;
                },
                OpenPage = () => Did.Add("page"),
                OtherModel = () => Model,
                UseOtherModel = () =>
                {
                    Did.Add("model");
                    Model = null;
                },
                OpenEmailList = () => Did.Add("news"),
                Log = _ => { },
                Recall = () => Memory,
                Remember = kept => Memory = kept,
                Now = () => Time
            });
        }

        public UpdateNews News { get; }
        public UpdateCardMemory Memory { get; private set; }
        public DateTimeOffset Time { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        public bool IsRight { get; set; } = true;
        public bool IsPointerOnCard { get; set; }
        public bool CanUpdate { get; set; } = true;
        public bool Starts { get; set; } = true;
        public bool InstallsWhenIdle { get; set; } = true;
        public OtherModel? Model { get; set; }
        public UpdateNotes? Newest { get; set; }
        public List<string> Shown { get; } = [];
        public List<string> Did { get; } = [];
        public int TimesAsked { get; private set; }

        /// <summary>Lets this many seconds go by.</summary>
        public void Run(int seconds)
        {
            for (int second = 0; second < seconds; second++)
            {
                Time += TimeSpan.FromSeconds(1);
                News.Tick();
            }
        }
    }

    // ---------------- another model or DeepSeek ----------------

    private const string AboutModel = "Switch to DeepSeek?";

    [Test]
    public void WhoeverWorksWithAnotherModelIsAskedOnce()
    {
        var one = new Stage { Model = new(OtherModelKind.Haiku) };
        one.News.AskAboutModel();
        one.Run(70);
        Assert.That(one.Shown, Is.EqualTo(new[] { AboutModel }));
        one.News.Answer(yes: false);
        Assert.That(one.Did, Is.Empty, "nothing changes without a yes");
        var again = new Stage(one.Memory) { Model = new(OtherModelKind.Haiku) };
        again.News.AskAboutModel();
        again.Run(300);
        Assert.That(again.Shown, Is.Empty);
        Assert.That(again.News.HasStarted("1.2.4", isUpdate: true), Is.True, "the answer has nothing to do with the cards about versions");
    }

    [Test]
    public void AYesChangesTheModelAndSilenceDoesNot()
    {
        Stage yes = new() { Model = new(OtherModelKind.Haiku) }, silent = new() { Model = new(OtherModelKind.Haiku) };
        foreach (var one in new[] { yes, silent })
        {
            one.News.AskAboutModel();
            one.Run(70);
        }
        yes.News.Answer(yes: true);
        Assert.That(yes.Did, Is.EqualTo(new[] { "model" }));
        silent.Run(60);
        Assert.That(silent.Shown, Is.EqualTo(new[] { AboutModel, "-" }), "it goes by itself");
        Assert.That(silent.Did, Is.Empty);
        silent.News.AskAboutModel();
        silent.Run(300);
        Assert.That(silent.Shown, Has.Count.EqualTo(2));
    }

    [Test]
    public void NobodyIsAskedWhoWorksWithDeepSeekOrHasDecided()
    {
        foreach (var one in new[] { new Stage(), new Stage(new() { ModelIsDecided = true }) { Model = new(OtherModelKind.Haiku) } })
        {
            one.News.AskAboutModel();
            one.Run(300);
            Assert.That(one.Shown, Is.Empty);
        }
    }

    [Test]
    public void TheCardIsAboutWhatTheyWorkWith([Values] OtherModelKind kind)
    {
        var one = new Stage { Model = new(kind, NeedsSignIn: true) };
        one.News.AskAboutModel();
        one.Run(70);
        Assert.That(one.News.Card?.Model, Is.EqualTo(one.Model));
        Assert.That(one.News.Card?.Title, Is.EqualTo(kind == OtherModelKind.DeepSeekItself ? "Switch to OpenRouter?" : AboutModel));
    }

    [Test]
    public void TheModelWaitsForTheCardAboutTheVersionAndForAQuietMoment()
    {
        var one = new Stage { Model = new(OtherModelKind.Haiku), IsPointerOnCard = true };
        Assert.That(one.News.HasStarted("1.2.4", isUpdate: true), Is.True);
        one.News.AskAboutModel();
        one.Run(200);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Benson 1.2.4 is here" }));
        one.IsPointerOnCard = false;
        one.News.Answer(yes: true);
        one.IsRight = false;
        one.Run(200);
        Assert.That(one.Shown, Has.Count.EqualTo(2), "nobody is there");
        one.IsRight = true;
        for (int second = 0; second < 61 && one.Shown.Count == 2; second++) one.Run(1);
        Assert.That(one.Shown[^1], Is.EqualTo(AboutModel));
        one.News.MakeRoom();
        one.Run(61);
        Assert.That(one.Shown.Count(s => s == AboutModel), Is.EqualTo(2), "it was hardly there");
    }

    // ---------------- after an update ----------------

    [Test]
    public void SaysOnceWhatThisVersionBrought()
    {
        var one = new Stage();
        Assert.That(one.News.HasStarted("1.2.0", isUpdate: true), Is.True);
        one.Run(10);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Benson 1.2 is here" }));
        one.Run(40);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Benson 1.2 is here", "-" }), "it goes by itself");
        var again = new Stage(one.Memory);
        Assert.That(again.News.HasStarted("1.2.0", isUpdate: false), Is.False);
        again.Run(60);
        Assert.That(again.Shown, Is.Empty);
        Assert.That(again.News.HasStarted("1.2.1", isUpdate: true), Is.True, "the next one has its own");
    }

    [Test]
    public void ANewUserGetsNone()
    {
        var one = new Stage();
        Assert.That(one.News.HasStarted("1.2.0", isUpdate: false), Is.False);
        one.Run(60);
        Assert.That(one.Shown, Is.Empty);

        Assert.That(UpdateCardRules.IsFirstRunAfterUpdate("1.2.0", null, setupDone: false), Is.False);
        Assert.That(UpdateCardRules.IsFirstRunAfterUpdate("1.2.0", null, setupDone: true), Is.True, "versions before this one did not write down what they were");
        Assert.That(UpdateCardRules.IsFirstRunAfterUpdate("1.2.0", "1.1.2", setupDone: true), Is.True);
        Assert.That(UpdateCardRules.IsFirstRunAfterUpdate("1.2.0", "1.2.0", setupDone: true), Is.False);
        Assert.That(UpdateCardRules.IsFirstRunAfterUpdate("1.1.2", "1.2.0", setupDone: true), Is.False, "the old version came back");
    }

    [Test]
    public void WaitsForTheRightMomentAlsoOverARestart()
    {
        var one = new Stage { IsRight = false };
        Assert.That(one.News.HasStarted("1.2.0", isUpdate: true), Is.True);
        one.Run(600);
        Assert.That(one.Shown, Is.Empty, "nobody is there");
        var next = new Stage(one.Memory);
        Assert.That(next.News.HasStarted("1.2.0", isUpdate: false), Is.True, "started again before anybody saw it");
        next.Run(10);
        Assert.That(next.Shown, Is.EqualTo(new[] { "Benson 1.2 is here" }));
    }

    [Test]
    public void ThePointerHoldsItAndUsingBensonTakesItAway()
    {
        var one = new Stage();
        one.News.HasStarted("1.2.0", isUpdate: true);
        one.IsPointerOnCard = true;
        one.Run(300);
        Assert.That(one.Shown, Has.Count.EqualTo(1), "somebody reads it");
        one.IsRight = false;
        one.News.MakeRoom();
        one.Run(60);
        Assert.That(one.Shown[^1], Is.EqualTo("-"));
        one.IsRight = true;
        one.Run(60);
        Assert.That(one.Shown, Has.Count.EqualTo(2), "it was read");

        var shortly = new Stage();
        shortly.News.HasStarted("1.2.0", isUpdate: true);
        shortly.Run(2);
        shortly.IsRight = false;
        shortly.News.MakeRoom();
        shortly.Run(60);
        Assert.That(shortly.Shown, Is.EqualTo(new[] { "Benson 1.2 is here", "-" }));
        shortly.IsRight = true;
        shortly.Run(10);
        Assert.That(shortly.Shown, Has.Count.EqualTo(3), "two seconds are not enough to read it");
    }

    [Test]
    public void ItsButtons()
    {
        var one = new Stage();
        one.News.HasStarted("1.2.0", isUpdate: true);
        one.Run(10);
        one.News.Answer(yes: false);
        Assert.That(one.Did, Is.EqualTo(new[] { "news" }));
        Assert.That(one.News.Card, Is.Null);
        one.News.ShowAgain("1.2.0");
        Assert.That(one.News.Card?.Kind, Is.EqualTo(UpdateCardKind.IsHere), "from Settings, as often as they like");
        one.News.Answer(yes: true);
        Assert.That(one.Did, Is.EqualTo(new[] { "news" }));
        Assert.That(one.News.Card, Is.Null);
    }

    // ---------------- before an update ----------------

    [Test]
    public async Task SaysOnceThatAVersionIsOut()
    {
        var one = new Stage { Newest = new("1.2.0", lines: ["A", "B"]) };
        await one.News.IsOutAsync("v1.2.0");
        one.Run(10);
        Assert.That(one.News.Card, Is.EqualTo(new UpdateCard(UpdateCardKind.IsOut, one.Newest!)));
        Assert.That(one.News.Card!.Lines, Is.EqualTo(new[] { "A", "B" }));
        one.Run(40);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Benson 1.2 is out", "-" }));
        for (int hour = 0; hour < 5; hour++) await one.News.IsOutAsync("v1.2.0");
        one.Run(60);
        Assert.That(one.Shown, Has.Count.EqualTo(2), "not every hour");
        Assert.That(one.TimesAsked, Is.EqualTo(1), "and it is asked for once");
        // Installed by hand afterwards: they have seen what is new.
        var after = new Stage(one.Memory);
        Assert.That(after.News.HasStarted("1.2.0", isUpdate: true), Is.False);
        one.Newest = null;
        await one.News.IsOutAsync("v1.3.0");
        one.Run(10);
        Assert.That(one.Shown[^1], Is.EqualTo("Benson 1.3 is out"), "also when its lines can't be read");
    }

    [Test]
    public async Task AnImportantOneAsksAgainTheNextDayUntilItIsIn()
    {
        var one = new Stage { Newest = new("1.2.1", "It fixes a bug that could delete files.", ["A"]) };
        await one.News.IsReadyAsync("1.2.1");
        one.Run(300);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Important update" }), "it stays until it is answered");
        Assert.That(one.News.Card!.Message, Is.EqualTo("It fixes a bug that could delete files."));
        Assert.That(one.News.Card.Lines, Is.Empty);
        one.IsRight = false;
        one.News.MakeRoom();
        one.Run(60);
        one.IsRight = true;
        one.Run(10);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Important update", "-", "Important update" }), "Benson was used meanwhile");
        one.News.Answer(yes: false);
        await one.News.IsReadyAsync("1.2.1");
        one.Run(60);
        Assert.That(one.News.Card, Is.Null, "later means later");
        one.Time += TimeSpan.FromDays(1);
        await one.News.IsReadyAsync("1.2.1");
        one.Run(10);
        Assert.That(one.News.Card?.Title, Is.EqualTo("Important update"));
        one.News.Answer(yes: true);
        Assert.That(one.Did, Is.EqualTo(new[] { "update" }));
        Assert.That(one.News.Card?.Kind, Is.EqualTo(UpdateCardKind.Updating));
    }

    [Test]
    public async Task AnOrdinaryUpdateThatInstallsByItselfIsNoQuestion()
    {
        var one = new Stage { Newest = new("1.2.0", lines: ["A"]) };
        await one.News.IsReadyAsync("1.2.0");
        one.Run(60);
        Assert.That(one.Shown, Is.Empty);
        one.IsRight = false;
        await one.News.IsOutAsync("v1.2.0");
        one.News.IsAutomaticNow();
        one.IsRight = true;
        one.Run(60);
        Assert.That(one.Shown, Is.Empty, "they turned automatic updates on before it showed");
    }

    /// <summary>On Wayland Benson never restarts by itself, so whoever never quits it has to hear that an update waits.</summary>
    [Test]
    public async Task OneThatWaitsForARestartIsSaidOnceADay()
    {
        var one = new Stage { InstallsWhenIdle = false, Newest = new("1.2.2", lines: ["A"]) };
        async Task Hours(int hours)
        {
            for (int hour = 0; hour < hours; hour++)
            {
                await one.News.IsReadyAsync("1.2.2");
                one.Run(60);
                one.Time += TimeSpan.FromMinutes(59);
            }
        }
        await one.News.IsReadyAsync("1.2.2");
        one.Run(10);
        Assert.That(one.News.Card, Is.EqualTo(new UpdateCard(UpdateCardKind.IsReady, one.Newest!)));
        Assert.That((one.News.Card!.Title, one.News.Card.Yes, one.News.Card.No, one.News.Card.Lines.Single()), Is.EqualTo(("Benson 1.2.2 is ready", "Restart to update", "Later", "A")));
        one.Run(40);
        Assert.That(one.News.Card, Is.Null, "it goes by itself");
        await Hours(20);
        Assert.That(one.Shown, Has.Count.EqualTo(2), "not every hour");
        await Hours(6);
        Assert.That(one.Shown, Is.EqualTo(new[] { "Benson 1.2.2 is ready", "-", "Benson 1.2.2 is ready", "-" }), "the next day, because it still waits");

        one.Time += TimeSpan.FromDays(1);
        await one.News.IsReadyAsync("1.2.2");
        one.Run(10);
        one.News.Answer(yes: false);
        Assert.That(one.Did, Is.Empty);
        await Hours(20);
        Assert.That(one.News.Card, Is.Null, "later means later");
        one.Newest = null;
        await one.News.IsReadyAsync("1.2.3");
        one.Run(10);
        Assert.That(one.News.Card?.Title, Is.EqualTo("Benson 1.2.3 is ready"), "a newer one is said at once, also when its lines can't be read");
        one.News.Answer(yes: true);
        Assert.That(one.Did, Is.EqualTo(new[] { "update" }));

        var after = new Stage(one.Memory);
        Assert.That(after.News.HasStarted("1.2.3", isUpdate: true), Is.False, "they have seen what is new");
    }

    [Test]
    public async Task WhatNoLongerWaitsForARestartIsNotSaid()
    {
        var one = new Stage { InstallsWhenIdle = false, IsRight = false, Newest = new("1.2.2", lines: ["A"]) };
        await one.News.IsReadyAsync("1.2.2");
        one.News.IsNotAutomaticNow();
        one.IsRight = true;
        one.Run(60);
        Assert.That(one.Shown, Is.Empty, "they turned automatic updates off before it showed, which throws it away");
        await one.News.IsReadyAsync("1.2.2");
        one.Run(10);
        one.News.IsNotAutomaticNow();
        Assert.That(one.News.Card, Is.Null);

        var important = new Stage { InstallsWhenIdle = false, Newest = new("1.2.2", "It fixes a bug that could delete files.", ["A"]) };
        await important.News.IsReadyAsync("1.2.2");
        important.Run(300);
        Assert.That(important.Shown, Is.EqualTo(new[] { "Important update" }), "that one stays until it is answered, as everywhere");

        var updated = new Stage { InstallsWhenIdle = false, IsRight = false, Newest = new("1.2.2") };
        updated.News.HasStarted("1.2.1", isUpdate: true);
        await updated.News.IsReadyAsync("1.2.2");
        updated.IsRight = true;
        updated.Run(10);
        Assert.That(updated.Shown, Is.EqualTo(new[] { "Benson 1.2.1 is here" }), "one after the other");
    }

    [Test]
    public async Task UpdateNow()
    {
        var one = new Stage { Newest = new("1.2.0", lines: ["A"]) };
        await one.News.IsOutAsync("v1.2.0");
        one.Run(10);
        one.News.Answer(yes: true);
        Assert.That(one.News.Card?.Kind, Is.EqualTo(UpdateCardKind.Updating));
        one.News.MakeRoom();
        one.News.Answer(yes: false);
        one.Run(120);
        Assert.That(one.News.Card?.Kind, Is.EqualTo(UpdateCardKind.Updating), "it stays until Benson restarts");
        one.News.UpdateFailed(wasRefused: false);
        Assert.That(one.News.Card?.Kind, Is.EqualTo(UpdateCardKind.ByHand));
        one.News.Answer(yes: true);
        Assert.That(one.Did, Is.EqualTo(new[] { "update", "page" }));

        await one.News.UpdateAsync("v1.2.0");
        one.News.UpdateFailed(wasRefused: true);
        Assert.That(one.News.Card?.Title, Is.EqualTo("Update refused"));
        Assert.That((one.News.Card!.No, one.News.Card.Link), Is.EqualTo(((string?)null, (string?)null)));
        one.News.Answer(yes: true);
        Assert.That(one.Did, Is.EqualTo(new[] { "update", "page", "update" }), "nothing points to an update that failed its check");

        one.Starts = false;
        await one.News.UpdateAsync("v1.2.0");
        Assert.That(one.News.Card?.Kind, Is.EqualTo(UpdateCardKind.ByHand));
        one.News.Answer(yes: false);
        one.CanUpdate = false;
        await one.News.ShowWhatIsOutAsync("v1.2.0");
        Assert.That(one.News.Card?.Yes, Is.EqualTo("Open the page"), "a copy that can't replace itself does not promise it");
        one.News.Answer(yes: true);
        Assert.That(one.Did.TakeLast(2), Is.EqualTo(new[] { "update", "page" }));
        one.News.UpdateFailed(wasRefused: false);
        Assert.That(one.News.Card, Is.Null, "nothing was started");
    }

    [Test]
    public void TheRightMoment()
    {
        static bool IsRight(KeyboardAbortActivity? work = null, bool awake = false, bool locked = false, bool reply = false, bool asking = false, double idle = 3, bool film = false) =>
            UpdateCardRules.IsRightMoment(new UpdateActivity(work ?? new(JarvisPhase.Sleeping), IsSessionAwake: awake, IsLocked: locked), reply, asking, idle, film);
        Assert.That(IsRight(), Is.True);
        foreach (var phase in (JarvisPhase[])[JarvisPhase.Listening, JarvisPhase.Thinking, JarvisPhase.Acting, JarvisPhase.Confirming, JarvisPhase.Error]) Assert.That(IsRight(new(phase)), Is.False, $"{phase}");
        Assert.That(IsRight(new(JarvisPhase.Sleeping, IsCommandBarVisible: true)), Is.False);
        Assert.That(IsRight(new(JarvisPhase.Sleeping, IsRecording: true)), Is.False);
        Assert.That(IsRight(awake: true), Is.False);
        Assert.That(IsRight(locked: true), Is.False);
        Assert.That(IsRight(reply: true), Is.False);
        Assert.That(IsRight(asking: true), Is.False);
        Assert.That(IsRight(idle: 600), Is.False, "nobody is there");
        Assert.That(IsRight(film: true), Is.False);
    }

    // ---------------- its words ----------------

    [Test]
    public void TheLinesOfTheNextRelease()
    {
        foreach (string platform in (string[])["win-x64", "linux-arm64"])
            Assert.That(UpdateNotes.Own("1.2.0", platform).Lines, Has.Count.InRange(1, UpdateNotes.MostLines), platform);
        Assert.That(UpdateNotes.Own("1.2.0", "win-x64").Lines, Is.Not.EqualTo(UpdateNotes.Own("1.2.0", "osx-arm64").Lines), "each system has its own");
        using var file = typeof(UpdateNotes).Assembly.GetManifestResourceStream(UpdateNotes.Resource)!;
        var all = JsonNode.Parse(file)!;
        foreach (string line in ((string[])["mac", "windows", "linux"]).SelectMany(system => all[system]!.AsArray()).Select(l => (string)l!))
        {
            Assert.That(line, Has.Length.LessThanOrEqualTo(UpdateNotes.LongestLine));
            Assert.That(line, Does.Not.Contain("\u2014"));
        }
        Assert.That(UpdateChecker.ParseVersion((string?)all["version"]), Is.Not.Null);
    }

    [Test]
    public void WhatIsReadIsKeptShort()
    {
        var notes = new UpdateNotes("1.2.0", "  ", [" One\n two ", "", new string('x', 400), "3", "4", "5", "6", "7", "And more", "9"]);
        Assert.That(notes.Important, Is.Null);
        Assert.That(notes.Lines, Has.Count.EqualTo(8));
        Assert.That(notes.Lines.TakeLast(3), Is.EqualTo(new[] { "6", "7", "And more" }));
        Assert.That(notes.Lines[0], Is.EqualTo("One two"));
        Assert.That(notes.Lines[1], Has.Length.EqualTo(UpdateNotes.LongestLine));
        Assert.That(((string[])["1.2.0", "1.2.1", "1.1.2.1", "1.2"]).Select(v => new UpdateNotes(v).ShortVersion), Is.EqualTo(new[] { "1.2", "1.2.1", "1.1.2.1", "1.2" }));
    }

    /// <summary>The file that <c>scripts/update_feeds.mjs</c> makes for every release.</summary>
    [Test]
    public void ReadsOnlyWhatBensonsKeySigned()
    {
        using var lab = new UpdateLab();
        using var other = new UpdateLab();
        UpdateNotes Read(byte[] file, string platform = "win-x64") => UpdateManifest.Verify(file, lab.PublicKey).NotesFor(platform);
        const string good = """{"files":[],"format":1,"notes":{"important":"It fixes a bug.","mac":["A","B"],"windows":["C"]},"product":"Benson","version":"1.2.0"}""";
        var notes = Read(lab.Sign(good));
        Assert.That((notes.Version, notes.Important, notes.Lines.Single()), Is.EqualTo(("1.2.0", "It fixes a bug.", "C")));
        Assert.That(Read(lab.Sign(good), "linux-x64").Lines, Is.Empty, "only its own");
        Assert.That(Read(lab.Sign(good), "osx-arm64").Lines, Is.EqualTo(new[] { "A", "B" }));

        Assert.That(() => Read(other.Sign(good)), Throws.TypeOf<UpdateRefusedException>(), "somebody else's key");
        byte[] bent = lab.Sign(good);
        bent[bent.Length / 2] ^= 1;
        Assert.That(() => Read(bent), Throws.TypeOf<UpdateRefusedException>());
        Assert.That(() => Read(System.Text.Encoding.UTF8.GetBytes(good)), Throws.TypeOf<UpdateRefusedException>(), "not signed at all");
        Assert.That(() => Read(lab.Sign(good.Replace("\"Benson\"", "\"Other\""))), Throws.TypeOf<UpdateRefusedException>());

        var older = Read(lab.Sign("""{"files":[],"format":1,"product":"Benson","version":"1.1.2"}"""));
        Assert.That((older.Version, older.Important, older.Lines.Count), Is.EqualTo(("1.1.2", (string?)null, 0)), "the releases before had no lines");
        var odd = Read(lab.Sign(good.Replace("{\"important\":\"It fixes a bug.\",\"mac\":[\"A\",\"B\"],\"windows\":[\"C\"]}", "{\"important\":3,\"windows\":[1,\"C\",null]}")));
        Assert.That((odd.Important, odd.Lines.Single()), Is.EqualTo(((string?)null, "C")), "notes that make no sense never keep an update from being installed");
        Assert.That(Read(lab.Sign(good.Replace("{\"important\":\"It fixes a bug.\",\"mac\":[\"A\",\"B\"],\"windows\":[\"C\"]}", "7"))).Lines, Is.Empty);
    }

    /// <summary>One start of Benson after another, with what each finds on the disk.</summary>
    [Test]
    public void WhatIsKeptOutlastsARestart()
    {
        string folder = Directory.CreateTempSubdirectory("benson-update-card-").FullName;
        try
        {
            AppState Open() => new(new Benson.Core.Security.InMemorySecretStore(), settingsPath: Path.Combine(folder, "settings.json"), eventsLogPath: Path.Combine(folder, "events.log"));
            (AppState State, bool HasCard) Start(string version)
            {
                var state = Open();
                var stage = new Stage(state.UpdateCards);
                stage.News.AfterStart(state, version);
                state.UpdateCards = stage.Memory;
                stage.Run(1);
                return (state, stage.News.Card is not null);
            }

            Assert.That(Start("1.1.2").HasCard, Is.False, "a new user");
            Open().HasCompletedOnboarding = true;
            Assert.That(Start("1.1.2").HasCard, Is.False);
            var updated = Start("1.2.0");
            Assert.That((updated.HasCard, updated.State.ReplyText), Is.EqualTo((true, (string?)null)), "the card says it");
            Assert.That(Start("1.2.0").HasCard, Is.True, "nobody has seen it");

            Open().UpdateCards = new("1.3.0", DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), null);
            Assert.That(Open().UpdateCards, Is.EqualTo(new UpdateCardMemory("1.3.0", DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), null)));
            updated = Start("1.3.0");
            Assert.That((updated.HasCard, updated.State.ReplyText), Is.EqualTo((false, "Benson is now on 1.3.0.")), "they saw the card before the update");
            updated = Start("1.3.0");
            Assert.That((updated.HasCard, updated.State.ReplyText), Is.EqualTo((false, (string?)null)));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
