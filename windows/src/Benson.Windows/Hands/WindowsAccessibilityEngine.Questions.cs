using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

/// <summary>What an app wants answered before it closes or leaves something, see <see cref="AppQuestion"/>.</summary>
public sealed partial class WindowsAccessibilityEngine
{
    private sealed record Asked(long At, int Pid, AppQuestion Question, IReadOnlyList<ControlNode> Buttons);

    /// <summary>How long an app may take to say what it asks. Only the look for it waits for that.</summary>
    private const int QuestionMs = 1000;
    /// <summary>How long a question that is still there is not read again.</summary>
    private const int SameMs = 2000;
    /// <summary>How long a dialog may take to go once its button was pressed.</summary>
    private const int GoneMs = 800;

    private Asked? _asked;

    public AppQuestion? QuestionOf(int pid) => AskedBy(pid)?.Question;

    public bool IsAsking(int pid)
    {
        try
        {
            // A dialog in a window of its own keeps the window behind it from being used, and Windows tells that at once.
            return pid > 0 && BlockedWindowOf(pid) != IntPtr.Zero && QuestionOf(pid) is not null;
        }
        catch
        {
            return false;
        }
    }

    public bool Answer(AppQuestion question, string button, int pid)
    {
        if (AskedBy(pid) is not { } there || !there.Question.Equals(question)) return false;
        int at = there.Question.Buttons.ToList().IndexOf(button);
        if (at < 0) return false;
        // The next page of a browser that quits asks in the same words: only this very button says that nothing has happened.
        var control = there.Buttons[at];
        if (PressOnce(control) == PressOutcome.NotPressed) return false;
        for (long end = Environment.TickCount64 + GoneMs; Environment.TickCount64 < end; Thread.Sleep(60))
            if (!Shows(control)) return true;
        return false;
    }

    /// <summary>What the app asks now. One that is slow to answer counts as one that asks nothing.</summary>
    private Asked? AskedBy(int pid)
    {
        if (pid <= 0) return null;
        long now = Environment.TickCount64;
        // The keyboard can be somewhere else by now, such as on Benson's own card, and the question still there.
        if (_asked is { Buttons: [var first, ..] } known && known.Pid == pid && now - known.At < SameMs && Shows(first)) return _asked = known with { At = now };
        Asked? found = null;
        try
        {
            found = InTime(() => DialogOf(pid) is { } dialog && LiveDialogReader(QuestionMs).QuestionIn(dialog) is { } asked
                ? new Asked(Environment.TickCount64, pid, asked.Question, asked.Buttons) : null, QuestionMs, null);
        }
        catch
        {
            // The dialog went while it was read.
        }
        return _asked = found;
    }

    private static bool Shows(ControlNode control)
    {
        try { return InTime(() => Uia.ReadAgain(control) is { IsOffscreen: false }, QuestionMs, late: true); }
        catch { return false; }
    }

    /// <summary>The dialog that an app waits with: one that keeps the window behind it from being used, or the one around what has the keyboard.</summary>
    private ControlNode? DialogOf(int pid)
    {
        if (BlockedWindowOf(pid) is var blocked && blocked != IntPtr.Zero && Win32.GetLastActivePopup(blocked) is var open && open != blocked && Win32.IsWindowVisible(open))
            return !IsShielded(blocked) && Uia.Window(open) is { } dialog && IsElementAllowed(dialog, out _) ? dialog : null;

        // Firefox and newer apps draw it in their own window. It has buttons, and one of them has the keyboard.
        if (Uia.Focused() is not { } focused || focused.IsWebPage || focused.Type == UiaType.Edit || AppOf(focused).Pid != pid) return null;
        if (!IsElementAllowed(focused, out _) || IsShielded(WindowAround(focused))) return null;
        return LiveDialogReader(QuestionMs).DialogAround(focused) is { } around && !IsOnAPage(around) ? around : null;
    }

    /// <summary>A window of the app that takes neither clicks nor keys until a dialog is answered, the top one first.</summary>
    private static IntPtr BlockedWindowOf(int pid) =>
        TopWindows().Find(w => !Win32.IsWindowEnabled(w.Handle) && (w.Pid == pid || ResolveEffectiveWindowProcess(w.Handle).Pid == pid)).Handle;

    private bool IsShielded(IntPtr window)
    {
        var (pid, process, app) = ResolveEffectiveWindowProcess(window);
        return IsBlocked(app, process, pid, Win32.ReadWindowText(window), GetLiveExcludedApps());
    }

    /// <summary>What a website draws is a part of the page, and no question of the browser.</summary>
    private static bool IsOnAPage(ControlNode dialog)
    {
        var up = dialog;
        for (int i = 0; i < 40 && up is not null; i++)
        {
            if (up.IsWebPage) return true;
            up = Quietly(() => Uia.ParentOf(up));
        }
        return false;
    }
}
