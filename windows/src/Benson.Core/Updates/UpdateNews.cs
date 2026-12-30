using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Updates;

/// <summary>What is kept about the cards over a restart.</summary>
/// <param name="Shown">The last version there was a card about.</param>
/// <param name="PutOffAt">When the user said "Later", or when the card about a restart went away.</param>
/// <param name="Waiting">The version that has started and whose card nobody has seen yet.</param>
/// <param name="ModelIsDecided">They have been asked whether the model Benson does best with may take the place of theirs, or have left it by themselves.</param>
public sealed record UpdateCardMemory(string? Shown = null, DateTimeOffset? PutOffAt = null, string? Waiting = null, bool ModelIsDecided = false);

/// <summary>
/// Brings up the card about an update (<see cref="UpdateCard"/>) once nobody is talking to Benson and somebody is there to
/// read it. Everything here is to be called on the app's own thread.
/// </summary>
public sealed class UpdateNews(UpdateNews.Means means)
{
    /// <summary>What it needs from the app around it. Tests have their own.</summary>
    public sealed record Means
    {
        public required Func<bool> IsRightMoment { get; init; }
        public required Func<bool> IsPointerOnCard { get; init; }
        public required Action<UpdateCard?> Show { get; init; }
        /// <summary>What the newest release says about itself. Null when it can't be read.</summary>
        public required Func<Task<UpdateNotes?>> Notes { get; init; }
        /// <summary>Whether this copy can replace itself.</summary>
        public required Func<bool> CanUpdate { get; init; }
        /// <summary>Whether Benson restarts by itself for an update that is downloaded.</summary>
        public Func<bool> InstallsWhenIdle { get; init; } = static () => true;
        /// <summary>Starts the update. False when that is not possible after all.</summary>
        public required Func<bool> Update { get; init; }
        public required Action OpenPage { get; init; }
        /// <summary>What they work with, when it is not the model Benson does best with.</summary>
        public required Func<OtherModel?> OtherModel { get; init; }
        public required Action UseOtherModel { get; init; }
        public required Action OpenEmailList { get; init; }
        public required Action<string> Log { get; init; }
        public required Func<UpdateCardMemory> Recall { get; init; }
        public required Action<UpdateCardMemory> Remember { get; init; }
        public Func<DateTimeOffset> Now { get; init; } = static () => DateTimeOffset.UtcNow;
    }

    /// <summary>What only the app itself can tell or do.</summary>
    public sealed record Shell
    {
        public required Func<UpdateActivity> Activity { get; init; }
        /// <summary>The question about automatic updates is on the screen.</summary>
        public required Func<bool> IsAskingAboutUpdates { get; init; }
        public required Func<double> SecondsSinceInput { get; init; }
        /// <summary>An app has the whole screen: a film, a call or a presentation.</summary>
        public required Func<bool> IsFilmOrTalk { get; init; }
        public required Func<bool> IsPointerOnCard { get; init; }
        /// <summary>Opens a page in the browser. False when that did not work.</summary>
        public required Func<Uri, Task<bool>> Open { get; init; }
        public required ISecretStore Secrets { get; init; }
        /// <summary>Opens the settings.</summary>
        public required Action OpenSettings { get; init; }
        public required Action<Action> OnAppThread { get; init; }
    }

    /// <summary>The one an app uses. It makes room for whatever the user does with Benson.</summary>
    public static UpdateNews For(AppState state, AutoUpdater updater, Shell shell)
    {
        bool IsUsed() => state.Phase != JarvisPhase.Sleeping || state.IsSessionAwake || !string.IsNullOrEmpty(state.ReplyText);
        var toDeepSeek = new ModelSwitch(state, shell.Secrets, shell.Open, said =>
        {
            state.AppendLog($"Switch to DeepSeek: {said}");
            bool isDone = said == ModelSwitchSaid.Done, needsCredit = said == ModelSwitchSaid.NoCredit;
            Action open = needsCredit ? () => _ = shell.Open(ModelSwitch.CreditPage) : shell.OpenSettings;
            state.ShowReply(ModelSwitch.Text(said), autoHideAfter: 9, speak: false, actionLabel: isDone ? null : needsCredit ? "Add credit" : "Open Settings", action: isDone ? null : open);
        });
        var news = new UpdateNews(new Means
        {
            IsRightMoment = () => UpdateCardRules.IsRightMoment(
                shell.Activity(), isReplyShowing: !string.IsNullOrEmpty(state.ReplyText),
                isAskingAboutUpdates: state.ShouldAskAboutUpdates || shell.IsAskingAboutUpdates(), shell.SecondsSinceInput(), shell.IsFilmOrTalk()),
            IsPointerOnCard = shell.IsPointerOnCard,
            Show = card =>
            {
                state.UpdateCard = card;
                if (card is not null) state.Announce?.Invoke(card.Title, false);
            },
            Notes = updater.NotesAsync,
            CanUpdate = () => state.CanUpdateNow,
            InstallsWhenIdle = () => updater.InstallsWhenIdle,
            Update = updater.UpdateNow,
            OpenPage = () => _ = shell.Open(new Uri(UpdateChecker.ReleasesPageUrl)),
            OtherModel = () => state.HasCompletedOnboarding ? OtherModel.InUse(state) : null,
            UseOtherModel = () => _ = toDeepSeek.RunAsync(),
            OpenEmailList = () => _ = shell.Open(new Uri(AboutBenson.News.Url)),
            Log = state.AppendLog,
            Recall = () => state.UpdateCards,
            Remember = kept => state.UpdateCards = kept
        });
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Phase) or nameof(AppState.IsSessionAwake) or nameof(AppState.ReplyText) && IsUsed())
                shell.OnAppThread(() => { if (IsUsed()) news.MakeRoom(); });
        };
        updater.News = news;
        return news;
    }

    private UpdateCard? _card, _waiting;
    private DateTimeOffset _shownAt;
    private int _secondsLeft;
    /// <summary>So long until they may be asked about the model. Null when there is nothing to ask.</summary>
    private int? _secondsToQuestion;
    /// <summary>What the newest release says about itself, asked once per version.</summary>
    private UpdateNotes? _known;

    public UpdateCard? Card
    {
        get => _card;
        private set
        {
            if (ReferenceEquals(_card, value)) return;
            _card = value;
            means.Show(value);
        }
    }

    // ---------------- what there is to say ----------------

    /// <summary>
    /// Benson has just started. One that nobody was there to see is not forgotten when Benson is started again.
    /// </summary>
    /// <param name="isUpdate">It was an older version the last time.</param>
    /// <returns>True when there is a card to come.</returns>
    public bool HasStarted(string version, bool isUpdate)
    {
        var memory = means.Recall();
        if (!UpdateCardRules.ShowsWhatIsHere(version, memory.Shown, isUpdate || memory.Waiting == version)) return false;
        means.Remember(memory with { Waiting = version });
        _waiting = new UpdateCard(UpdateCardKind.IsHere, UpdateNotes.Own(version));
        return true;
    }

    /// <summary>
    /// What this version brought, once and right after it has started: on a card, or in a few words for someone who saw the
    /// card before the update.
    /// </summary>
    public void AfterStart(AppState state, string version)
    {
        bool isUpdate = UpdateCardRules.IsFirstRunAfterUpdate(version, state.LastRunVersion, state.HasCompletedOnboarding);
        state.LastRunVersion = version;
        AskAboutModel();
        if (HasStarted(version, isUpdate) || !isUpdate) return;
        // Never over something else.
        if (state.Phase == JarvisPhase.Sleeping && string.IsNullOrEmpty(state.ReplyText) && state.PendingConfirmation is null)
            state.ShowReply(UpdateText.Updated(version), autoHideAfter: 8, speak: false);
    }

    /// <summary>The plain check found a newer version, which this copy does not install by itself.</summary>
    public async Task IsOutAsync(string tag)
    {
        if (Card is null && _waiting is null) Offer(await NotesOfTagAsync(tag));
    }

    /// <summary>The same, asked for in the menu.</summary>
    public async Task ShowWhatIsOutAsync(string tag) => Put(IsOut(await NotesOfTagAsync(tag)));

    private UpdateCard IsOut(UpdateNotes notes) => new(UpdateCardKind.IsOut, notes, means.CanUpdate());

    private async Task<UpdateNotes> NotesOfTagAsync(string tag)
    {
        string version = tag.StartsWith('v') ? tag[1..] : tag;
        return await NotesOfAsync(version) ?? new UpdateNotes(version);
    }

    /// <summary>Updates install by themselves from now on, so there is nothing left to ask about an ordinary one.</summary>
    public void IsAutomaticNow()
    {
        if (_waiting is { Kind: UpdateCardKind.IsOut, IsImportant: false }) _waiting = null;
        if (Card is { Kind: UpdateCardKind.IsOut, IsImportant: false }) Close();
    }

    /// <summary>They don't install by themselves any more, and what was waiting for a restart is thrown away.</summary>
    public void IsNotAutomaticNow()
    {
        if (_waiting is { Kind: UpdateCardKind.IsReady }) _waiting = null;
        if (Card is { Kind: UpdateCardKind.IsReady }) Card = null;
    }

    /// <summary>
    /// An update is downloaded. Where it installs by itself in a quiet moment, only an important one is worth a question. Where
    /// Benson has to be quit for it, the user has to hear of every one.
    /// </summary>
    public async Task IsReadyAsync(string version)
    {
        if (Card is not null) return;
        var notes = await NotesOfAsync(version);
        if (notes is { Important: not null }) Offer(notes);
        else if (!means.InstallsWhenIdle()) OfferRestart(notes ?? new UpdateNotes(version));
    }

    private void OfferRestart(UpdateNotes notes)
    {
        var memory = means.Recall();
        // What this version brought comes first. Of two that are ready, the newer one is what a restart installs.
        if (Card is null && _waiting is null or { Kind: UpdateCardKind.IsReady } && UpdateCardRules.ShowsWhatIsReady(notes.Version, memory.Shown, memory.PutOffAt, means.Now()))
            _waiting = new UpdateCard(UpdateCardKind.IsReady, notes);
    }

    private async Task<UpdateNotes?> NotesOfAsync(string version)
    {
        if (_known?.Version != version) _known = await means.Notes();
        return _known?.Version == version ? _known : null;
    }

    private void Offer(UpdateNotes notes)
    {
        var memory = means.Recall();
        if (Card is null && UpdateCardRules.ShowsWhatIsOut(notes, memory.Shown, memory.PutOffAt, means.Now())) _waiting = IsOut(notes);
    }

    /// <summary>From Settings: what this version brought, again.</summary>
    public void ShowAgain(string version) => Put(new UpdateCard(UpdateCardKind.IsHere, UpdateNotes.Own(version)));

    /// <summary>
    /// To be called at the start. Whoever works with another model is asked once about the one that everybody new gets, when
    /// nothing else has been on the screen for a while.
    /// </summary>
    public void AskAboutModel() => _secondsToQuestion = MayAskAboutModel ? UpdateCardRules.BetweenCardsSeconds : null;

    private bool MayAskAboutModel => means.OtherModel() is not null && !means.Recall().ModelIsDecided;

    private void AskWhenQuiet()
    {
        if (_secondsToQuestion is not { } left) return;
        if (left > 1) _secondsToQuestion = left - 1;
        else if (!MayAskAboutModel || means.OtherModel() is not { } model) _secondsToQuestion = null;
        else if (Card is not null || _waiting is not null || !means.IsRightMoment()) _secondsToQuestion = UpdateCardRules.BetweenCardsSeconds;
        else
        {
            _secondsToQuestion = null;
            Put(new UpdateCard(UpdateCardKind.OtherModel, new UpdateNotes(string.Empty)) { Model = model });
        }
    }

    // ---------------- the card ----------------

    /// <summary>To be called once a second. It shows what waits, and takes away what needs no answer and has been there for long.</summary>
    public void Tick()
    {
        if (_waiting is { } next)
        {
            if (means.IsRightMoment()) Put(next);
        }
        else if (Card is { IsImportant: false, Kind: UpdateCardKind.IsHere or UpdateCardKind.IsOut or UpdateCardKind.IsReady or UpdateCardKind.OtherModel } && !means.IsPointerOnCard() && --_secondsLeft <= 0) Close();
        AskWhenQuiet();
    }

    private void Put(UpdateCard next)
    {
        _waiting = null;
        _shownAt = means.Now();
        _secondsLeft = UpdateCardRules.ReadingSeconds;
        Card = next;
        means.Log($"Update card: {next.Title}");
    }

    /// <summary>Takes the card away for good: this version is not brought up again, unless it still waits for a restart the next day.</summary>
    private void Close()
    {
        if (Card is not { } was) return;
        var memory = means.Recall();
        memory = was.Kind == UpdateCardKind.OtherModel ? memory with { ModelIsDecided = true } : memory with { Shown = was.Notes.Version, Waiting = null };
        means.Remember(was.Kind == UpdateCardKind.IsReady ? memory with { PutOffAt = means.Now() } : memory);
        Card = null;
    }

    /// <summary>Benson is being used: the card makes room. It comes back when it was hardly there or still wants an answer.</summary>
    public void MakeRoom()
    {
        if (Card is not { Kind: not UpdateCardKind.Updating } was) return;
        if (!was.IsImportant && (means.Now() - _shownAt).TotalSeconds >= UpdateCardRules.GlanceSeconds)
        {
            Close();
            return;
        }
        Card = null;
        if (was.Kind == UpdateCardKind.OtherModel) AskAboutModel();
        else _waiting = was;
    }

    /// <summary>The release on GitHub, with everything that is new.</summary>
    public void OpenPage() => means.OpenPage();

    public void Answer(bool yes)
    {
        if (Card is not { Kind: not UpdateCardKind.Updating } was) return;
        if (was.Kind == UpdateCardKind.IsOut && !yes) means.Remember(means.Recall() with { PutOffAt = means.Now() });
        Close();
        switch (was.Kind)
        {
            case UpdateCardKind.IsHere when !yes:
                means.OpenEmailList();
                break;
            case UpdateCardKind.IsReady when yes:
            case UpdateCardKind.IsOut when yes && was.CanUpdate:
                StartUpdate(was.Notes);
                break;
            case UpdateCardKind.IsOut or UpdateCardKind.ByHand when yes:
                means.OpenPage();
                break;
            case UpdateCardKind.OtherModel when yes:
                means.UseOtherModel();
                break;
        }
    }

    /// <summary>"Update now" in Settings.</summary>
    public async Task UpdateAsync(string tag)
    {
        if (!means.CanUpdate()) means.OpenPage();
        else StartUpdate(await NotesOfTagAsync(tag));
    }

    private void StartUpdate(UpdateNotes notes)
    {
        Put(new UpdateCard(UpdateCardKind.Updating, notes));
        if (!means.Update()) Put(new UpdateCard(UpdateCardKind.ByHand, notes));
    }

    /// <summary>What "Update now" started came to nothing.</summary>
    public void UpdateFailed(bool wasRefused)
    {
        if (Card is { Kind: UpdateCardKind.Updating } was) Put(new UpdateCard(wasRefused ? UpdateCardKind.Refused : UpdateCardKind.ByHand, was.Notes));
    }

    /// <summary>What "Update now" started is there, and something else keeps it from being installed. Benson has said what.</summary>
    public void UpdateWaits()
    {
        if (Card is { Kind: UpdateCardKind.Updating }) Close();
    }
}
