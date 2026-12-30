using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Audio;

internal readonly record struct WindowPlace(string App, WindowTileLayout Layout);

/// <summary>
/// Which window goes where, as far as the user has said it. Benson keeps no list of ways to say that: the user's own
/// model reads the words and answers in a few lines, without a picture.
/// </summary>
/// <param name="IsAll">Nothing else was asked for, and every window in it is known.</param>
internal sealed record WindowPlan(IReadOnlyList<WindowPlace> Places, bool IsAll = false)
{
    /// <summary>What an answer may take.</summary>
    public const int AnswerTokens = 120;
    private const int LongestSentence = 500;
    private const int LongestBefore = 200;
    private static readonly char[] Edges = [.. " -*•.`\t\r"];

    /// <summary>How many of the places were said before anything else in the command.</summary>
    public int SaidFirst { get; init; } = Places.Count;

    /// <summary>The words of the Mac app.</summary>
    public static readonly string Instructions = """
        Someone is talking to the assistant on their computer. The assistant can put whole windows in their place at once and needs to know which, as far as they have said it.
        Write one line for every single thing they ask for, in their order. There are two kinds:
        window: PLACE: APP
        other: a few words
        "window" is only for a whole app window that they want moved to, opened in or made to fill a place on the screen now, and only when they said the place. PLACE is left, right, top, bottom, top left, top right, bottom left, bottom right or full. APP is its name from the list of open apps, or the name they said when it is not open yet. "This window" is the app in front. "It", "that" and "that one" are what they talked about last, also in what they said before: an app or a window, or else the app in front. But when they talked about a file, a photo, a title, a drawing or anything else inside an app or on the desktop, moving it is "other", because it is no window. For a website write the website.
        "other" is everything else: reading, explaining, clicking, scrolling, typing, playing, opening something without a place. When they say where something is in a page, an app or a list, such as a post at the top or a button on the right, that is no place for a window.
        Leave out what they only talk about, want later or don't want. When the sentence breaks off, end with the line: unfinished
        When they ask for nothing, answer: none
        Example, for "put my notes on the right, then read me the message on the left":
        window: right: Notes
        other: read the message on the left
        Example, for "put it on the left" after "make that heading bold":
        other: put the heading on the left
        Example, for "put it on the left" after "open my mail":
        window: left: Mail
        Example, for "can you shift the calendar", where no place was said:
        other: shift the calendar
        """.ReplaceLineEndings("\n");

    /// <param name="before">What they said right before this sentence. "It" may be the file they asked about then, and no window.</param>
    public static string Question(string said, bool isFinished, IReadOnlyList<string> open, string? front, IReadOnlyList<string>? before = null)
    {
        string apps = string.Join(", ", open.Select(a => a == front ? $"{a} (in front)" : a));
        string earlier = string.Join(", then ", (before ?? []).Select(static b => $"\"{(b.Length > LongestBefore ? b[..LongestBefore] : b)}\""));
        return $"Open apps: {(apps.Length == 0 ? "none" : apps)}{(earlier.Length == 0 ? "" : $"\nBefore that they said: {earlier}")}\nThey said{(isFinished ? "" : " so far")}: \"{(said.Length > LongestSentence ? said[..LongestSentence] : said)}{(isFinished ? "" : "\u2026")}\"";
    }

    /// <param name="app">The app that a name stands for, or null. A window Benson is not sure of is left to the model that sees the screen.</param>
    public static WindowPlan From(string answer, Func<string, string?> app)
    {
        bool isKnown = true;
        int before = 0;
        var places = new List<WindowPlace>();
        foreach (string line in answer.Split('\n').Select(static l => l.Trim(Edges)).Where(static l => l.Length > 0))
        {
            var parts = line.Split(':', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 3 && parts[0].Equals("window", StringComparison.OrdinalIgnoreCase) && WindowArranger.IsOnlyAPlace(parts[1]) &&
                WindowArranger.LayoutOf(parts[1]) is { } layout && app(parts[2].Replace(" (in front)", "", StringComparison.Ordinal)) is { } name)
            {
                places.Add(new(name, layout));
                if (isKnown) before++;
            }
            // Something else to do, the rest of the sentence, or a window that is not known.
            else if (!line.Equals("none", StringComparison.OrdinalIgnoreCase)) isKnown = false;
        }
        // Two windows of one app cannot be told apart by its name.
        int all = places.Count;
        bool IsOne(WindowPlace place) => places.Count(o => o.App == place.App) == 1;
        int first = places.Take(before).TakeWhile(IsOne).Count();
        List<WindowPlace> known = [.. places.Where(IsOne)];
        return new(known, isKnown && known.Count == all && all > 0) { SaidFirst = first };
    }

    /// <summary>
    /// The question has one word, "full", for a window that fills the screen and for one in full screen. The user's words tell
    /// which one they want.
    /// </summary>
    public WindowPlan Meant(string said) => !WindowArranger.IsFullScreen(said) ? this
        : this with { Places = [.. Places.Select(static p => p.Layout == WindowTileLayout.Maximize ? p with { Layout = WindowTileLayout.FullScreen } : p)] };

    /// <summary>
    /// The places that count while the sentence goes on. After "open the terminal and move it to ..." the model may guess
    /// one. Its own word for the place has to be among the user's, once for every window, or two answers in a row agree.
    /// </summary>
    public List<WindowPlace> SurePlaces(string said, IReadOnlyList<WindowPlace> before)
    {
        var words = WindowArranger.WordCounts(said);
        var sure = new List<WindowPlace>();
        foreach (var place in Places)
        {
            string[] own = WindowArranger.IsWholeScreen(place.Layout)
                ? [.. words.Where(static w => w.Value > 0 && WindowArranger.IsFull(w.Key)).Select(static w => w.Key).Take(1)]
                : WindowArranger.OwnWords(place.Layout);
            if (own.Length > 0 && own.All(w => words.GetValueOrDefault(w) > 0)) foreach (string word in own) words[word]--;
            else if (!before.Contains(place)) continue;
            sure.Add(place);
        }
        return sure;
    }
}

/// <summary>What came of moving one window.</summary>
/// <param name="Reply">What the user is told when it did not work.</param>
/// <param name="Layout">Where it is now.</param>
internal sealed record WindowMove(bool Worked, string Detail, string Reply, string? App = null, WindowTileLayout? Layout = null)
{
    public static WindowMove Failed(string why) => new(false, why, why);
}

/// <summary>A window on its way. <paramref name="Result"/> always comes, also after <paramref name="Stop"/>.</summary>
internal sealed record MovingWindow(Task<WindowMove> Result, Action Stop);

/// <summary>
/// Moves windows while the user is still talking. It asks when an app was named and a few more words have come, and again
/// at the end of the sentence. Its members may be called from any thread.
/// </summary>
internal sealed class EarlyArranger
{
    /// <summary>A long story asks no more than this.</summary>
    public const int MostQuestions = 8;
    /// <summary>"Move the terminal | to the right side": what is said about a name has mostly been said by then.</summary>
    private const int WordsAfterName = 4;
    /// <summary>"Open the terminal and move it to | the right": when the place was not in it yet, it asks again this soon, twice.</summary>
    private const int WordsUntilAgain = 2;
    private static readonly TimeSpan StaysFresh = TimeSpan.FromSeconds(60);

    /// <summary>Called under the lock, so it must return at once: the words, and whether the sentence is over.</summary>
    public required Func<string, bool, Task<WindowPlan?>> Ask { get; set; }
    /// <summary>Called under the lock, so it must return at once.</summary>
    public required Func<WindowPlace, MovingWindow> Move { get; set; }
    /// <summary>The model is looking at the screen already: a window that moves now would make its picture wrong.</summary>
    public required Func<bool> IsModelLooking { get; set; }

    private sealed record Asked(int Id, string Words, bool IsFinished, Task<WindowPlan?> Answer);

    /// <summary>One sentence, from its first word until what it asked for is done.</summary>
    private sealed class Sentence
    {
        public int Questions;
        public Asked? Last;
        /// <summary>Of the newest question that was answered.</summary>
        public (int Id, WindowPlan Plan)? Answer;
        /// <summary>The places in it that were surely said.</summary>
        public List<WindowPlace> Sure = [];
        public readonly List<(WindowPlace Place, MovingWindow Move)> Moves = [];
        public int Names, WordsAtLastQuestion, AskedAgain;
        public bool IsTaken;
        public readonly DateTimeOffset Began = DateTimeOffset.UtcNow;
        /// <summary>False once the user has said something else, or the command is over.</summary>
        public Func<bool> IsStillWanted = static () => true;
    }

    private readonly object _lock = new();
    private Sentence _sentence = new();
    private Sentence? _before;
    /// <summary>The one whose command is being carried out.</summary>
    private Sentence? _handedOver;

    public void NewSentence()
    {
        lock (_lock)
        {
            if (_sentence.Questions > 0) _before = _sentence;
            _sentence = new();
        }
    }

    /// <summary>Nothing more is moved for what was said.</summary>
    public void Drop() => LeaveOut(() =>
    {
        List<Sentence> said = _before is null ? [_sentence] : [_sentence, _before];
        (_before, _handedOver, _sentence) = (null, null, new());
        return said;
    });

    /// <summary>The command was carried out in another way, such as with a key. What is being said by now goes on.</summary>
    public void WasDoneOtherwise() => LeaveOut(() =>
    {
        List<Sentence> done = _handedOver is null ? [] : [_handedOver];
        _handedOver = null;
        return done;
    });

    /// <summary>What is being said now is somebody else's.</summary>
    public void LeaveOutThis() => LeaveOut(() =>
    {
        List<Sentence> said = [_sentence];
        _sentence = new();
        return said;
    });

    /// <summary>What was said last was not for Benson. A command that is being carried out keeps its windows.</summary>
    public void LeaveOutUntaken() => LeaveOut(() =>
    {
        List<Sentence> said = [];
        if (_before is { IsTaken: false } last) (said, _before) = ([last], null);
        if (!_sentence.IsTaken)
        {
            said.Add(_sentence);
            _sentence = new();
        }
        return said;
    });

    private void LeaveOut(Func<List<Sentence>> which)
    {
        List<MovingWindow> moving = [];
        lock (_lock)
        {
            foreach (var sentence in which())
            {
                sentence.IsStillWanted = static () => false;
                moving.AddRange(sentence.Moves.Select(static m => m.Move));
            }
        }
        foreach (var move in moving) move.Stop();
    }

    /// <summary>The words so far, and how many apps they name.</summary>
    public void Heard(string words, int apps)
    {
        if (apps <= 0) return;
        int count = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        lock (_lock)
        {
            var sentence = _sentence;
            int before = sentence.Names;
            sentence.Names = Math.Max(apps, before);
            if (before == 0) sentence.WordsAtLastQuestion = count - 1;
            // With the next name, what was said about the one before is complete.
            bool isNextName = before > 0 && apps > before;
            bool lacksPlace = sentence.Questions > 0 && sentence.AskedAgain < 2 && sentence.Sure.Count < apps;
            if (!isNextName && count < sentence.WordsAtLastQuestion + (lacksPlace ? WordsUntilAgain : WordsAfterName)) return;
            sentence.AskedAgain = isNextName ? 0 : sentence.AskedAgain + (lacksPlace ? 1 : 0);
            sentence.WordsAtLastQuestion = count;
            QuestionLocked(words, isFinished: false, sentence);
        }
    }

    /// <summary>The app is on its way to its place, or there, so it was in front already.</summary>
    public bool HasMoved(string app) { lock (_lock) return _sentence.Moves.Any(m => m.Place.App == app); }

    /// <summary>
    /// The user has stopped talking, perhaps only for a moment. So only a place that was said counts: after "can you move
    /// it" the model may guess one.
    /// </summary>
    public void Paused(string words) { lock (_lock) QuestionLocked(words, isFinished: true, _sentence); }

    /// <summary>The user goes on with the sentence that was just handed over. What it has said about windows is done now, not at its end.</summary>
    public void GoesOn() { lock (_lock) if (_handedOver is { } sentence && sentence.IsStillWanted()) MoveWhatIsKnownLocked(sentence); }

    /// <summary>
    /// The model writes its steps in an order of its own, and "the terminal on the right and X on the left" came out with X
    /// first. What was said before everything else begins with <paramref name="move"/>, up to the app that the first step is
    /// about anyway. <paramref name="move"/> is called under the lock, so it must return at once.
    /// </summary>
    public List<WindowPlace> BeginWhatWasSaidFirst(string? before, Func<WindowPlace, MovingWindow> move)
    {
        var begun = new List<WindowPlace>();
        lock (_lock)
        {
            if (_handedOver is not { Answer.Plan: { } plan } said || !said.IsStillWanted()) return begun;
            foreach (var place in plan.Places.Take(plan.SaidFirst))
            {
                if (!said.Sure.Contains(place) || (before is not null && NameMatcher.Joined(before) == NameMatcher.Joined(place.App))) break;
                int last = said.Moves.FindLastIndex(m => m.Place.App == place.App);
                if (last >= 0 && said.Moves[last].Place == place) continue;
                said.Moves.Add((place, move(place)));
                begun.Add(place);
            }
        }
        return begun;
    }

    private void MoveWhatIsKnownLocked(Sentence sentence)
    {
        foreach (var place in sentence.Sure)
        {
            int last = sentence.Moves.FindLastIndex(m => m.Place.App == place.App);
            if (last < 0 || sentence.Moves[last].Place != place) sentence.Moves.Add((place, Move(place)));
        }
    }

    /// <summary>
    /// The command is about to be carried out: finishes what has begun. IsAll: nothing is left to do. Otherwise Later comes
    /// back with the same once an answer that is still on its way says so, or with null.
    /// </summary>
    public async Task<(IReadOnlyList<WindowMove> Moves, bool IsAll, Task<IReadOnlyList<WindowMove>?>? Later)> HandOverAsync(string command, Func<bool> isStillWanted)
    {
        Sentence said;
        Task<WindowPlan?>? asked;
        string words = Normalized(command);
        lock (_lock)
        {
            said = new[] { _sentence, _before }.FirstOrDefault(static s => s is { Questions: > 0, IsTaken: false } && DateTimeOffset.UtcNow - s.Began < StaysFresh) ?? new();
            said.IsTaken = true;
            said.IsStillWanted = isStillWanted;
            _handedOver = said;
            asked = QuestionLocked(command, isFinished: true, said);
            // Asked at the pause, and that was the end: now every place in the answer counts, also one said in other words.
            if (said.Last is { IsFinished: true } last && last.Words == words && said.Answer is { Plan.IsAll: true } answer && answer.Id == last.Id && isStillWanted())
            {
                said.Sure = [.. answer.Plan.Places];
                MoveWhatIsKnownLocked(said);
            }
        }
        if (await WholeAsync(said, words).ConfigureAwait(false) is { } done) return (done, true, null);
        List<Task<WindowMove>> begun;
        lock (_lock) begun = [.. said.Moves.Select(static m => m.Move.Result)];
        var moves = await Task.WhenAll(begun).ConfigureAwait(false);
        // The answer may have come in the meantime.
        if (await WholeAsync(said, words).ConfigureAwait(false) is { } doneNow) return (doneNow, true, null);
        lock (_lock) if (asked is null || said.Answer?.Id == said.Last?.Id) return (moves, false, null);
        return (moves, false, LaterAsync());

        async Task<IReadOnlyList<WindowMove>?> LaterAsync()
        {
            await asked.ConfigureAwait(false);
            return isStillWanted() ? await WholeAsync(said, words).ConfigureAwait(false) : null;
        }
    }

    /// <summary>Everything that was asked for, done. Null while that is not so.</summary>
    private async Task<IReadOnlyList<WindowMove>?> WholeAsync(Sentence said, string words)
    {
        var moves = new List<Task<WindowMove>>();
        lock (_lock)
        {
            if (said.Last is not { } last || last.Words != words || said.Answer is not { } answer || answer.Id != last.Id || !answer.Plan.IsAll) return null;
            foreach (var place in answer.Plan.Places)
            {
                int at = said.Moves.FindLastIndex(m => m.Place == place);
                if (at < 0) return null;
                moves.Add(said.Moves[at].Move.Result);
            }
        }
        var done = await Task.WhenAll(moves).ConfigureAwait(false);
        return done.All(static m => m.Worked) ? done : null;
    }

    private static string Normalized(string words) => WakeWordMatcher.NormalizeForTimerComparison(words);

    private Task<WindowPlan?>? QuestionLocked(string words, bool isFinished, Sentence sentence)
    {
        string normalized = Normalized(words);
        if (sentence.Last is { } last && last.Words == normalized && last.IsFinished == isFinished) return last.Answer;
        if (sentence.Questions >= MostQuestions) return null;
        int id = ++sentence.Questions;
        var answer = AskAsync(words, isFinished, sentence, id);
        sentence.Last = new(id, normalized, isFinished, answer);
        return answer;
    }

    private async Task<WindowPlan?> AskAsync(string words, bool isFinished, Sentence sentence, int id)
    {
        var plan = await Ask(words, isFinished).ConfigureAwait(false);
        lock (_lock)
        {
            if (plan is null || !sentence.IsStillWanted() || id <= (sentence.Answer?.Id ?? 0)) return null;
            bool isTheEnd = isFinished && sentence.IsTaken && id == sentence.Questions;
            sentence.Sure = isTheEnd && plan.IsAll ? [.. plan.Places] : plan.SurePlaces(words, sentence.Answer?.Plan.Places ?? []);
            sentence.Answer = (id, plan);
            if (plan.IsAll || !IsModelLooking()) MoveWhatIsKnownLocked(sentence);
            return plan;
        }
    }
}
