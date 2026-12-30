using System.Text.Json;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.WebViewChecks;
using Microsoft.Web.WebView2.Core;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.Web;

/// <summary>
/// "Benson.exe --web-check": whether the library for WebView2 is found in the finished app, whether the background browser
/// works in it, and whether anything gets out of the seal of the mini apps. For a real computer, and with the pages of the app
/// itself. All of Benson's own files stay as they are: what this needs goes into a throwaway folder. Ends with 0 when all is
/// well, 1 when something is wrong and 2 when not everything could be checked.
/// </summary>
internal static class WebCheck
{
    /// <summary>On the first thread, which the windows need.</summary>
    public static int Run(Action<string> say)
    {
        var found = Edge.Look();
        say($"library: {found.Problem ?? "ok"}");
        if (found.Problem is not null) return SealCheck.IsWrong;
        if (found.Version is null)
        {
            say($"This computer does not have {OwnBrowserText.WebView2}.");
            return SealCheck.IsNotProven;
        }
        say($"WebView2 {found.Version}");

        string folder = Directory.CreateTempSubdirectory("benson-web-check-").FullName;
        int code = SealCheck.IsWrong;
        var app = new Wpf.Application { ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown };
        var ui = app.Dispatcher;
        app.Startup += async (_, _) =>
        {
            try { code = await Task.Run(() => CheckAsync(folder, ui, say)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { say($"Result: FAILED, {ex.Message}"); }
            finally { app.Shutdown(); }
        };
        app.Run();
        // The browsers need a moment to let go of their files.
        for (int i = 0; i < 20 && Directory.Exists(folder); i++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        return code;
    }

    private static async Task<int> CheckAsync(string folder, WpfThreading.Dispatcher ui, Action<string> say)
    {
        int agent = await AgentCheck.RunAsync(new EdgePages(Path.Combine(folder, "browser"), ui, say), say);

        string Log(string name) => Path.Combine(folder, $"{name}.json");
        string Told(string name) => $" --log-net-log=\"{Log(name)}\" {NetLog.Everything}";
        // Each of these has a browser of its own, which ends with its last page.
        SealRound Round(string name, string words, Func<Task<ICheckedPage?>> make) => new(words, make) { NamesAskedFor = () => NetLog.NamesInWhenDoneAsync(Log(name), TimeSpan.FromSeconds(30)) };
        var plain = new PlainPages(Path.Combine(folder, "plain"), Told("plain"), isGivenAsText: false, ui);
        var switches = new PlainPages(Path.Combine(folder, "switches"), $"{MiniAppSeal.SwitchesInOneLine}{Told("switches")}", isGivenAsText: true, ui);
        var whole = new EdgeSealedPages(Path.Combine(folder, "whole"), ui, Told("whole"));
        int seal = await SealCheck.RunAsync(
            Round("plain", "a page without the seal", plain.MakeAsync) with { IsSealed = false, HasProgram = false },
            [
                Round("whole", "a page of a mini app", async () =>
                {
                    var page = await whole.MakeAsync(new SizeD(320, 330), null, null);
                    return SealCheck.Checked(page, page is EdgeSealedPage edge ? edge.PressAsync : null);
                }),
                Round("switches", "a page with only the switches of the seal", switches.MakeAsync) with { HasProgram = false }
            ], say);
        return SealCheck.End(agent, seal, say);
    }

    /// <summary>Pages of WebView2 as it comes, for the counter-check, or with only the switches that it was started with.</summary>
    private sealed class PlainPages(string folder, string told, bool isGivenAsText, WpfThreading.Dispatcher ui)
    {
        private Task<CoreWebView2Environment>? _environment;

        public Task<ICheckedPage?> MakeAsync() => ui.InvokeAsync(async () =>
        {
            var environment = await (_environment ??= CoreWebView2Environment.CreateAsync(null, folder, new CoreWebView2EnvironmentOptions($"{Edge.StaysAwake} {told}")));
            var shelf = new EdgeShelf(320, 330);
            var controller = await environment.CreateCoreWebView2ControllerAsync(shelf.Handle);
            shelf.Put(controller);
            return (ICheckedPage?)new PlainPage(environment, controller, shelf, isGivenAsText, ui);
        }).Task.Unwrap();
    }

    private sealed class PlainPage : ICheckedPage
    {
        private readonly CoreWebView2Controller _controller;
        private readonly EdgeShelf _shelf;
        private readonly bool _isGivenAsText;
        private readonly WpfThreading.Dispatcher _ui;
        private readonly List<CoreWebView2Controller> _windows = [];
        private bool _isGone;

        public PlainPage(CoreWebView2Environment environment, CoreWebView2Controller controller, EdgeShelf shelf, bool isGivenAsText, WpfThreading.Dispatcher ui)
        {
            (_controller, _shelf, _isGivenAsText, _ui) = (controller, shelf, isGivenAsText, ui);
            // A new window is let in, but nobody has to see it.
            controller.CoreWebView2.NewWindowRequested += async (_, e) =>
            {
                e.Handled = true;
                using var later = e.GetDeferral();
                try
                {
                    var window = await environment.CreateCoreWebView2ControllerAsync(shelf.Handle);
                    if (_isGone) window.Close();
                    else
                    {
                        _windows.Add(window);
                        e.NewWindow = window.CoreWebView2;
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            };
            // Nothing is saved, but this is only asked once the answer is there: by then it has got out.
            controller.CoreWebView2.DownloadStarting += static (_, e) => (e.Cancel, e.Handled) = (true, true);
        }

        public int Refused => 0;

        public async Task OpenAsync(string html, Uri address)
        {
            await _ui.InvokeAsync(() =>
            {
                // With the switches it can't fetch the page itself.
                if (_isGivenAsText) _controller.CoreWebView2.NavigateToString("<!doctype html><meta charset=\"utf-8\">" + html);
                else _controller.CoreWebView2.Navigate(address.AbsoluteUri);
            });
            for (int i = 0; i < 50 && await AskAsync("document.title") != "tried"; i++) await Task.Delay(100);
        }

        public Task PressAsync(string script) => _ui.InvokeAsync(() => Edge.PressAsync(_controller.CoreWebView2, script)).Task.Unwrap();

        public async Task<string?> AskAsync(string expression)
        {
            string json = await _ui.InvokeAsync(() => _controller.CoreWebView2.ExecuteScriptAsync(expression)).Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(5));
            return json.StartsWith('"') ? JsonSerializer.Deserialize<string>(json) : null;
        }

        public void Dispose() => _ui.BeginInvoke(() =>
        {
            _isGone = true;
            foreach (var one in _windows.Append(_controller))
            {
                try { one.Close(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
            _shelf.Dispose();
        });
    }
}
