using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.Web;

/// <summary>A page that is out of sight or in one of Benson's windows. All but <see cref="PictureAsync"/> on the thread of the windows.</summary>
internal interface IPlacedPage
{
    /// <summary>What it looks like now, as a JPEG. Null when there is nothing to see.</summary>
    Task<byte[]?> PictureAsync();
    /// <param name="pixels">Where in the window, in pixels. Said again when it changes.</param>
    void PutIn(Wpf.Window window, RectD pixels);
    /// <summary>Out of sight, where it goes on as if somebody looked at it.</summary>
    void PutOnShelf();
    /// <summary>It is somewhere else now.</summary>
    event Action? Moved;
    /// <summary>The user has clicked in it. Benson never gives it the keyboard, so nobody else does that.</summary>
    event Action? Touched;
}

/// <summary>A page with the whole seal of the mini apps, for a window.</summary>
internal interface ISealedPlacedPage : ISealedPage
{
    void PutIn(Wpf.Window window, RectD pixels);
}

/// <summary>Makes one. With the text that the app has kept, and with what takes a new one.</summary>
internal delegate Task<ISealedPlacedPage?> MakeSealedPage(SizeD size, string? saved, Action<string>? save);

/// <summary>
/// The web view that this system has for Benson: WebView2, the one of Microsoft Edge. Windows 11 has it and nearly every
/// Windows 10. Where it is missing there is no background browser and there are no mini apps, and Benson does not fetch it.
/// </summary>
internal static class OwnWebView
{
    public static Edge.Found Look() => Edge.Look();
    public static IWebPages? Pages(string folder, WpfThreading.Dispatcher ui, Action<string> log) => new EdgePages(folder, ui, log);
    /// <summary>A page of Benson's own as a PDF, in a browser that nothing gets out of.</summary>
    public static async Task<bool> PrintAsync(string folder, WpfThreading.Dispatcher ui, string html, string path)
    {
        using var page = await new EdgeSealedPages(folder, ui).MakeAsync(new(800, 1_000), null, null).ConfigureAwait(false) as EdgeSealedPage;
        if (page is null) return false;
        await page.LoadAsync(html).ConfigureAwait(false);
        return await page.PrintAsync(path).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
    }

    public static MakeSealedPage? Sealed(string folder, WpfThreading.Dispatcher ui) => new EdgeSealedPages(folder, ui).MakeAsync;
}
