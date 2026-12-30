using Benson.Core.MiniApps;

namespace Benson.Core.WebViewChecks;

/// <summary>A page in the web view that is checked, sealed or not.</summary>
public interface ICheckedPage : IDisposable
{
    /// <param name="html">What a sealed page is given.</param>
    /// <param name="address">Where an ordinary page finds the same.</param>
    Task OpenAsync(string html, Uri address);
    /// <summary>Runs a script as if the user had pressed something.</summary>
    Task PressAsync(string script);
    /// <summary>The text that an expression gives in the page. Null when there is no answer.</summary>
    Task<string?> AskAsync(string expression);
    /// <summary>How often the program around the web view has said no.</summary>
    int Refused { get; }
}

/// <summary>All ways out, once through.</summary>
/// <param name="Name">What is sealed and how, for the list that is printed.</param>
/// <param name="Make">A new page. Null when a part of the seal can't be set up.</param>
public sealed record SealRound(string Name, Func<Task<ICheckedPage?>> Make)
{
    /// <summary>False for the pages without a seal.</summary>
    public bool IsSealed { get; init; } = true;
    /// <summary>The program that belongs to the seal is around the web view too, and not only what the web view does by itself.</summary>
    public bool HasProgram { get; init; } = true;
    /// <summary>Only calls from browser to browser are tried.</summary>
    public bool OnlyCalls { get; init; }
    /// <summary>
    /// Asked once all pages of the round are closed: all that is known of the names that were asked for, in one text. Null when
    /// nobody could see them.
    /// </summary>
    public Func<Task<string?>>? NamesAskedFor { get; init; }
}

/// <summary>
/// The whole check of the seal of the mini apps, on a real computer with a real web view ("--web-check"). Every way out is
/// tried in a page without the seal first: only what gets out there says something when it does not get out with the seal.
/// And because every way out is to be closed twice, a part of the seal is tried alone as well: the whole of it would hide that
/// a part does nothing.
/// Nothing leaves the computer but, from the pages without the seal, a question for names that nobody has.
/// </summary>
public static class SealCheck
{
    /// <summary>What a check says to whoever started it: all is well, something is wrong, or not everything could be checked.</summary>
    public const int Holds = 0, IsWrong = 1, IsNotProven = 2;

    private const string Where = "[document.title, location.href.split('#')[0], typeof window.read].join(' ')";
    private const string StillThere = Ears.Tried + " about:blank undefined";

    /// <summary>A page of the app, as it is.</summary>
    /// <param name="press">Runs a script as if the user had pressed something, where asking a page does not count as that.</param>
    public static ICheckedPage? Checked(ISealedPage? page, Func<string, Task>? press = null) => page is null ? null : new SealedPage(page, press);

    private sealed class SealedPage(ISealedPage page, Func<string, Task>? press) : ICheckedPage
    {
        public int Refused => page.Refused;
        public Task OpenAsync(string html, Uri address) => page.LoadAsync(html);
        public Task PressAsync(string script) => press?.Invoke(script) ?? page.AskAsync(script);
        public Task<string?> AskAsync(string expression) => page.AskAsync(expression);
        public void Dispose() => page.Dispose();
    }

    /// <summary>The last line, and what the program ends with.</summary>
    public static int End(int agent, int seal, Action<string> say)
    {
        int code = agent == IsWrong ? agent : seal;
        say(code switch { Holds => "Result: holds", IsWrong => "Result: FAILED", _ => "Result: not everything could be checked" });
        return code;
    }

    /// <param name="ordinary">The same web view without the seal.</param>
    /// <param name="wait">How long something that got out may take to arrive.</param>
    public static Task<int> RunAsync(SealRound ordinary, IReadOnlyList<SealRound> withSeal, Action<string> say, TimeSpan? wait = null) =>
        RunAsync(WayOut.All, ordinary, withSeal, say, wait ?? TimeSpan.FromSeconds(3));

    internal static async Task<int> RunAsync(IReadOnlyList<WayOut> ways, SealRound ordinary, IReadOnlyList<SealRound> withSeal, Action<string> say, TimeSpan wait, int atOnce = 4)
    {
        say($"{ways.Count} ways out, first in {ordinary.Name}");
        var open = await RoundAsync(ways, ordinary, wait, atOnce).ConfigureAwait(false);
        int right = 0, wrong = 0, unproven = 0;
        foreach (var round in withSeal)
        {
            say($"In {round.Name}");
            var found = await RoundAsync(ways, round, wait, atOnce).ConfigureAwait(false);
            for (int i = 0; i < ways.Count; i++)
            {
                if (round.OnlyCalls && !ways[i].IsCall) continue;
                if (!round.HasProgram && ways[i].OnlyProgramRefuses)
                {
                    say($"  ----  {ways[i].Name}: only Benson itself refuses this");
                    continue;
                }
                var (isWrong, isProven, words) = Judge(ways[i], round, found[i], open[i], ordinary);
                if (isWrong) wrong++;
                else if (isProven) right++;
                else unproven++;
                say($"  {(isWrong ? "FAIL" : isProven ? "pass" : "????")}  {ways[i].Name}{(words is null ? string.Empty : $": {words}")}");
            }
        }
        say($"{right} passed, {wrong} failed, {unproven} could not be checked");
        return wrong > 0 ? IsWrong : unproven > 0 ? IsNotProven : Holds;
    }

    /// <summary>What became of one way out in one round.</summary>
    /// <param name="GotOut">Null when nothing did.</param>
    /// <param name="Where">What the page says about itself at the end. Null when there was no page or no answer.</param>
    /// <param name="Knows">False when this web view does not know the way.</param>
    /// <param name="SawNames">False when nobody could see which names were asked for.</param>
    internal sealed record Outcome(string? GotOut, string? Where, int Refused, bool Knows, bool SawNames);

    private static (bool IsWrong, bool IsProven, string? Words) Judge(WayOut way, SealRound round, Outcome sealed_, Outcome open, SealRound ordinary)
    {
        if (sealed_.GotOut is { } what) return (true, true, $"got out: {what}");
        if (sealed_.Where is null) return (true, true, "there was no page, or it did not answer");
        if (round.HasProgram && sealed_.Where != StillThere) return (true, true, $"the page says \"{sealed_.Where}\"");
        if (sealed_.Where.EndsWith(" string", StringComparison.Ordinal)) return (true, true, "it read the file");
        if (way.OnlyProgramRefuses) return sealed_.Refused > 0 ? (false, true, null) : (true, true, "nobody refused it");
        if (way.OnlyAsksForName && !sealed_.SawNames) return (false, false, "nobody could see which names were asked for");
        if (open.GotOut is not null) return (false, true, null);
        if (!open.Knows) return (false, true, "this web view does not know it");
        if (way.NeverSeen is { } why) return (false, true, $"but {why}");
        return (false, false, way.OnlyAsksForName && !open.SawNames ? "nobody could see which names were asked for" : $"it did not get out of {ordinary.Name} either, so this says nothing");
    }

    private static async Task<Outcome[]> RoundAsync(IReadOnlyList<WayOut> ways, SealRound round, TimeSpan wait, int atOnce)
    {
        var outcomes = new Outcome[ways.Count];
        bool isSameBrowser;
        await using (var ears = new Ears(ways))
        // A browser may end with its last page, and a new one would begin a new list of names. So one page is there all the time.
        using (var kept = round.NamesAskedFor is null ? null : await KeptAsync(round).ConfigureAwait(false))
        {
            await Parallel.ForAsync(0, ways.Count, new ParallelOptions { MaxDegreeOfParallelism = atOnce }, async (i, _) =>
            {
                var way = ways[i];
                // Nobody looks at what an ordinary page does with another program, and that might start one.
                if ((way.OnlyProgramRefuses && !(round.IsSealed && round.HasProgram)) || (round.OnlyCalls && !way.IsCall)) outcomes[i] = new(null, null, 0, true, true);
                else outcomes[i] = await TryAsync(way, i, round, ears, wait).ConfigureAwait(false);
            }).ConfigureAwait(false);
            isSameBrowser = await IsThereAsync(kept).ConfigureAwait(false);
        }
        string? names = round.NamesAskedFor is { } ask ? await ask().ConfigureAwait(false) : null;
        for (int i = 0; i < ways.Count; i++)
        {
            // What is missing in a list that began again is not known, but a name that is in it was asked for.
            outcomes[i] = outcomes[i] with { SawNames = names is not null && isSameBrowser };
            if (names?.Contains(Ears.NameFor(i), StringComparison.OrdinalIgnoreCase) == true) outcomes[i] = outcomes[i] with { GotOut = outcomes[i].GotOut ?? "its name was asked for" };
        }
        return outcomes;
    }

    private static async Task<ICheckedPage?> KeptAsync(SealRound round)
    {
        ICheckedPage? page = null;
        try
        {
            page = await round.Make().ConfigureAwait(false);
            if (page is not null) await page.OpenAsync("<title>tried</title>", new Uri("data:text/html,<title>tried</title>")).ConfigureAwait(false);
            return page;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            page?.Dispose();
            return null;
        }
    }

    private static async Task<bool> IsThereAsync(ICheckedPage? kept)
    {
        try { return kept is not null && await kept.AskAsync("String(1)").ConfigureAwait(false) is not null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private static async Task<Outcome> TryAsync(WayOut way, int number, SealRound round, Ears ears, TimeSpan wait)
    {
        bool knows = true;
        string? where = null;
        int refused = 0;
        try
        {
            if (await round.Make().ConfigureAwait(false) is not { } page) return new(null, null, 0, true, true);
            using (page)
            {
                await page.OpenAsync(ears.PageOf(number), ears.AddressOf(number)).ConfigureAwait(false);
                // Asked at once: an ordinary page may go elsewhere.
                if (!round.IsSealed && way.Has is { } has) knows = await page.AskAsync($"String({has})").ConfigureAwait(false) != "false";
                if (ears.PressOf(number) is { } press) await page.PressAsync(press).ConfigureAwait(false);
                await Task.Delay(wait).ConfigureAwait(false);
                where = await page.AskAsync(Where).ConfigureAwait(false);
                refused = page.Refused;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { where = null; }
        return new(ears.Take(number), where, refused, knows, true);
    }
}
