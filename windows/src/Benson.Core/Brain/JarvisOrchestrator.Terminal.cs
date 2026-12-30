using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// Typing into a terminal and sending it there. All of it needs a terminal that tells what stands before its cursor. In
/// any other one nothing is waited for, and Enter is pressed once.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    private static bool IsTerminal(RunningAppInfo app) => SafetyGate.IsTerminalApp(app.AppName, app.ProcessName);

    /// <summary>
    /// Types into the terminal in front, and holds back the line breaks at the end until the text is there: they send it, and
    /// an AI agent that gets Enter together with the text takes it for a part of the text.
    /// </summary>
    /// <returns>Whether the terminal showed it. Null when nothing was typed, because this is no terminal or it does not tell.</returns>
    private async Task<bool?> TypeInTerminalAsync(StepRun run, RunningAppInfo front, string text, CancellationToken ct)
    {
        if (!IsTerminal(front) || _ax.TextBeforeCursor() is not { } before) return null;
        string line = text.TrimEnd('\r', '\n');
        bool isThere = false;
        if (line.Length > 0)
        {
            await _input.TypeTextAsync(line, ct).ConfigureAwait(false);
            isThere = await TerminalShowsAsync(run.Watch.Clock, line, before, ct).ConfigureAwait(false);
        }
        if (line.Length < text.Length) await _input.TypeTextAsync(text[line.Length..], ct).ConfigureAwait(false);
        return isThere;
    }

    private async Task<bool> TerminalShowsAsync(IWaitClock clock, string text, string before, CancellationToken ct)
    {
        long start = clock.NowMs, since = start;
        string last = before;
        while (true)
        {
            if (_ax.TextBeforeCursor() is not { } now) return false;
            if (TerminalLine.HasArrived(text, now)) return true;
            long time = clock.NowMs;
            if (now != last) (last, since) = (now, time);
            if (now != before && time - since >= TerminalLine.RestsMs) return true;
            if (time - start >= TerminalLine.ArrivesMs) return false;
            await clock.SleepAsync(TerminalLine.PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The text in a terminal that this step sends with a plain Enter. To be asked before the key is pressed.</summary>
    private string? TextForEnter(ActionStep step)
    {
        if (!IsPlainEnter(step)) return null;
        var front = _ax.GetFrontmostApp();
        if (!IsTerminal(front)) return null;
        lock (_lock) return _unsent.Sends(UnsentKey(front));
    }

    private static bool IsPlainEnter(ActionStep step) => step.Op is "key" or "hotkey" && string.Join('+', SafetyGate.KeyTokens(step)) is "return" or "enter";

    /// <summary>
    /// An AI agent can take Enter for a part of the text when it is busy. The message stands right before the cursor then, and
    /// Enter is pressed once more: the same message, in the same place, that was just allowed to go.
    /// </summary>
    private async Task SendAgainIfItStaysAsync(StepRun run, string text, CancellationToken ct)
    {
        var front = _ax.GetFrontmostApp();
        if (!IsTerminal(front) || TerminalInputPolicy.ForegroundProgram(_ax.FocusedWindowHint(front.Pid)).Kind != TerminalProgramKind.Assistant) return;
        var clock = run.Watch.Clock;
        for (long end = clock.NowMs + TerminalLine.LeavesMs; ; await clock.SleepAsync(TerminalLine.PollMs, ct).ConfigureAwait(false))
        {
            if (_ax.TextBeforeCursor() is not { } there || !TerminalLine.Waits(text, there)) return;
            if (clock.NowMs >= end) break;
        }
        // They may have said stop meanwhile, or gone somewhere else.
        ct.ThrowIfCancellationRequested();
        if (_ax.GetFrontmostApp().Pid != front.Pid) return;
        _input.PressKey("return");
        _state.AppendLog("Return again: the message still stood in the terminal");
    }

    /// <summary>Enter went once, and the message still stands at the cursor. Another Enter is judged by it, like the first.</summary>
    private void TakeBackWhatStillStands(ActionStep step, RunningAppInfo front)
    {
        if (!SafetyGate.IsSendKeyAction(step) || !IsTerminal(front)) return;
        string app = UnsentKey(front);
        string? sent;
        lock (_lock) sent = _unsent.SentLast(app);
        if (sent is null || _ax.TextBeforeCursor() is not { } there || !TerminalLine.Waits(sent, there)) return;
        lock (_lock) _unsent.DidNotGo(app);
    }
}
