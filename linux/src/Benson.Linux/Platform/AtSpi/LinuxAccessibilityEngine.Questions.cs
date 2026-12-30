using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Linux.Platform.Apps;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>What an app wants answered before it closes or leaves something, see <see cref="AppQuestion"/>.</summary>
internal sealed partial class LinuxAccessibilityEngine
{
    private sealed record Asked(AppQuestion Question, IReadOnlyList<AtspiRef> Buttons)
    {
        public long At { get; init; }
        public int Pid { get; init; }
    }

    /// <summary>How long an app may take to say what it asks. Only the look for it waits for that.</summary>
    private const int QuestionMs = 1500;
    /// <summary>How long a question that is still there is not read again.</summary>
    private const int SameMs = 2000;
    /// <summary>How long a dialog may take to go once its button was pressed.</summary>
    private const int GoneMs = 800;

    private Asked? _asked;

    public AppQuestion? QuestionOf(int pid) => AskedBy(pid)?.Question;

    public bool IsAsking(int pid)
    {
        // A dialog in a window of its own says which window it is for. On Wayland nobody tells that quickly enough.
        try { return pid > 0 && _desktop is { } desktop && desktop.DialogOf(pid) != 0 && QuestionOf(pid) is not null; }
        catch { return false; }
    }

    public bool Answer(AppQuestion question, string button, int pid)
    {
        if (GetClient() is not { } client || AskedBy(pid) is not { } there || !there.Question.Equals(question)) return false;
        int at = there.Question.Buttons.ToList().IndexOf(button);
        if (at < 0) return false;
        // The next page of a browser that quits asks in the same words: only this very button says that nothing has happened.
        var control = there.Buttons[at];
        if (Run(() => PressActionAsync(client, control, toolkit: ToolkitOf(control)), TimeSpan.FromSeconds(1)) is not { } action) return false;
        if (PressOnce(client, control, action) == PressOutcome.NotPressed) return false;
        for (long end = Environment.TickCount64 + GoneMs; Environment.TickCount64 < end; Thread.Sleep(60))
            if (!Shows(client, control)) return true;
        return false;
    }

    /// <summary>What the app asks now. One that is slow to answer counts as one that asks nothing.</summary>
    private Asked? AskedBy(int pid)
    {
        if (pid <= 0 || GetClient() is not { } client) return null;
        long now = Environment.TickCount64;
        // Another window can be in front by now, such as Benson's own card, and the question still there.
        if (_asked is { Buttons: [var first, ..] } known && known.Pid == pid && now - known.At < SameMs && Shows(client, first)) return _asked = known with { At = now };
        Asked? found = null;
        try { found = Find(client, pid); }
        catch { }
        return _asked = found is null ? null : found with { At = Environment.TickCount64, Pid = pid };
    }

    private static bool Shows(AtspiClient client, AtspiRef control) =>
        Run(() => client.GetStatesAsync(control), TimeSpan.FromMilliseconds(500)) is var states && AtspiState.Has(states, AtspiState.Showing) && !AtspiState.Has(states, AtspiState.Defunct);

    private Asked? Find(AtspiClient client, int pid)
    {
        // It has only just come up, so what was in front a moment ago is of no use.
        lock (_lock) _frontCache = null;
        var (app, title, _) = ResolveFront();
        bool isInFront = app.Pid == pid;
        if (!isInFront)
        {
            if (_desktop is not { } desktop || desktop.Describe(desktop.DialogOf(pid)) is not { } dialog) return null;
            string process = AppIdentity.ProcessName(pid);
            (app, title) = (new RunningAppInfo(pid, AppIdentity.FriendlyName(dialog.WmInstance, dialog.WmClass, process, SafeEntries()), process, (IntPtr)(long)dialog.Id), dialog.Title);
        }
        if (IsBlocked(app, title) || Run(() => FindFrontFrameAsync(client, app, title), TimeSpan.FromSeconds(1)) is not { } window) return null;

        // Most apps ask in a window of its own.
        bool isGtk4 = client.Gtk4Of(window.Bus) is not null;
        if (!isGtk4 && AtspiWindowReader.IsDialogRole(Run(() => client.GetRoleNameAsync(window), TimeSpan.FromMilliseconds(500)) ?? string.Empty))
            return LiveDialogReader(client, QuestionMs).QuestionIn(new DialogNode(window)) is { } own ? new Asked(own.Question, [.. own.Buttons.Select(b => b.At)]) : null;

        // Others draw it in the window that it is about. To find what has the keyboard, all of that has to be read, which is only
        // worth it with those that do so.
        if (!isInFront || !(isGtk4 || ToolkitOf(window) is null or Chromium or Gecko)) return null;
        if (FocusedElement(isFresh: true) is not { Ref: { } at, Password: false } focus || focus.Role == "document web") return null;
        return ReadDialog(client, app, title, at,
            (reader, n) => reader.DialogAround(n) is { } d && reader.QuestionIn(d) is { } asked ? new Asked(asked.Question, [.. asked.Buttons.Select(b => b.Ref)]) : null,
            (reader, n) => reader.DialogAround(n) is { } d && !IsOnAPage(client, d.At) && reader.QuestionIn(d) is { } asked ? new Asked(asked.Question, [.. asked.Buttons.Select(b => b.At)]) : null,
            QuestionMs);
    }

    /// <summary>What a website draws is a part of the page, and no question of the browser.</summary>
    private static bool IsOnAPage(AtspiClient client, AtspiRef dialog) => Run(async () =>
    {
        AtspiRef? up = dialog;
        for (int i = 0; i < 40 && up is { } at; i++)
        {
            if (await client.GetRoleNameAsync(at).ConfigureAwait(false) == "document web") return true;
            up = await client.GetParentAsync(at).ConfigureAwait(false);
        }
        return false;
    }, TimeSpan.FromSeconds(1));
}
