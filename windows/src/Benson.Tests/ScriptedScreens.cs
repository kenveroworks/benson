using System.Text.RegularExpressions;
using Benson.Core.MiniApps;

namespace Benson.Tests;

/// <summary>Windows that nobody sees. A page there can do one thing: ask for something to be remembered.</summary>
internal sealed partial class ScriptedScreens : IMiniAppScreens
{
    public List<Screen> Made { get; } = [];
    public bool CanSeal { get; init; } = true;
    public string Engine => "scripted 1";

    public IMiniAppScreen Make(MiniAppWindow window, int others)
    {
        var screen = new Screen(window, CanSeal);
        lock (Made) Made.Add(screen);
        return screen;
    }

    /// <summary>The page for the trial of the seal. Null: a part of the seal is missing.</summary>
    public Func<ISealedPage?> Sealed { get; init; } = static () => null;
    public Task<ISealedPage?> MakeSealedPageAsync(string? saved = null) => Task.FromResult(Sealed());

    public sealed partial class Screen(MiniAppWindow window, bool canSeal) : IMiniAppScreen
    {
        public MiniApp? Shown { get; private set; }
        public int TimesForward { get; private set; }
        public bool IsClosed { get; private set; }

        public void Update() { }
        public void BringForward() => TimesForward++;
        public void Close() => IsClosed = true;

        public Task<bool> ShowAsync(MiniApp app, Func<bool> isStillWanted)
        {
            if (!canSeal) return Task.FromResult(false);
            if (!isStillWanted()) return Task.FromResult(true);
            Shown = app;
            if (Remembers.Match(app.Html) is { Success: true } told) window.Save(told.Groups[1].Value);
            return Task.FromResult(true);
        }

        [GeneratedRegex(@"benson\.save\('(\w+)'\)")]
        private static partial Regex Remembers { get; }
    }
}
