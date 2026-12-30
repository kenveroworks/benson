namespace Benson.Core.Errands;

/// <summary>
/// One web page in a browser that Benson has to itself, as the web view of the system gives it. It decides nothing: it asks
/// its <see cref="IWebPageOwner"/>. Every member may be called from any thread.
/// </summary>
public interface IWebPage : IDisposable
{
    /// <summary>Where it is now. Null before the first page.</summary>
    Uri? Address { get; }
    bool IsLoading { get; }
    void Load(Uri address);
    void GoBack();
    void StopLoading();

    /// <summary>
    /// Runs the body of an async function in the page itself, in a world of Benson's own that the page's scripts can't reach,
    /// and gives back the text it returns. Throws a <see cref="WebPageException"/> with what the script said went wrong. It may
    /// never end when the page goes elsewhere meanwhile: <see cref="ErrandPage"/> does not wait for that.
    /// </summary>
    Task<string?> RunAsync(string body);
}

/// <summary>What the page wants, and what became of it. May be called on any thread, and has to answer at once.</summary>
public interface IWebPageOwner
{
    /// <summary>Before every load, also after a redirect. False: it stays where it is.</summary>
    bool MayGo(string address, bool isMainFrame);
    /// <summary>Another page is there now.</summary>
    void WentTo(Uri address);
    /// <summary>For anything but a page that went elsewhere or was stopped.</summary>
    void DidNotOpen(string why);
    /// <summary>The page wanted to save a file. The web view has refused it already.</summary>
    void WantedToDownload();
    /// <summary>A link for a new window. Null: it was refused. Otherwise the same page goes there.</summary>
    Uri? WantsWindow(string address);
    /// <summary>The page's process has ended. The web view opens it again.</summary>
    void Crashed();
    void Said(string text);
    /// <summary>The page asked a yes or no. The web view has said no already.</summary>
    void Asked(string question);
}

/// <summary>
/// The browser that Benson has to itself. It keeps its own cookies on disk, apart from the user's browser. A web view that
/// gives a page a camera, a microphone, the place of the user, a file, a download or a window of its own is no good for it.
/// </summary>
public interface IWebPages
{
    /// <param name="script">
    /// Runs when a page is there, in every page, only in its main frame, and in the same world as <see cref="IWebPage.RunAsync"/>.
    /// </param>
    /// <returns>Null when the web view of the system can't be started.</returns>
    IWebPage? Make(IWebPageOwner owner, string script);

    /// <summary>Signs out everywhere: its cookies and all that pages have kept.</summary>
    Task ForgetEverythingAsync();
}

/// <summary>Something in the page did not work, in words for the AI.</summary>
public class WebPageException(string message) : Exception(message);
