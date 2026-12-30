using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

// `forget`: a skill, a voice shortcut or something remembered goes because the user asked for it.
public sealed partial class JarvisOrchestrator
{
    private Forgetting WhatIsKept => new(Skills, Shortcuts, _memory);

    private static string NameToForget(ActionStep step) => step.Target ?? step.Label ?? step.Text ?? string.Empty;

    /// <summary>What is kept decides what is asked: how much would go, and what it is.</summary>
    private SafetyOutboundContext WithForgetting(SafetyOutboundContext outbound, ActionStep step, bool mayBeFromAPage)
    {
        if (step.Op != "forget") return outbound;
        List<string> said;
        lock (_lock)
        {
            // The step says no by itself then, so there is nothing to ask.
            if (_spokenCommand.Length == 0) return outbound with { Forgetting = new(null) };
            said = WordsThatCountLocked(UserWordsLifetime);
        }
        return outbound with { Forgetting = new(Forgetting.KindOf(step.Kind) is { } kind ? WhatIsKept.Question(kind, NameToForget(step), said, mayBeFromAPage) : null) };
    }

    /// <summary>A lasting fact the user mentioned, which the model keeps without being asked. The bar shows it, with a way to take it back.</summary>
    private SingleExecResult Notice(string fact)
    {
        List<string> said;
        bool mayBeFromAPage;
        lock (_lock) (said, mayBeFromAPage) = (WordsThatCountLocked(UserWordsLifetime), _sessionWebTainted);
        var noticed = WhatIsKept.Notice(fact, said, mayBeFromAPage);
        if (!noticed.IsFound) return new(true, noticed.Text);
        _journal.Record(ReversibleEntry.Remembered(noticed.Text));
        _state.AppendLog($"Remembered by itself: {noticed.Text}");
        return new(true, "remembered. The user sees it, so do not mention it");
    }

    private SingleExecResult Forget(ActionStep step)
    {
        lock (_lock)
            if (_spokenCommand.Length == 0) return new(false, "only the user can ask for that");
        if (Forgetting.KindOf(step.Kind) is not { } kind) return new(false, "not deleted: `kind` is skill, shortcut or memory");
        var gone = WhatIsKept.Run(kind, NameToForget(step));
        // The user reads what it was, and can say it again.
        if (gone.IsFound) lock (_lock) _doneOutOfSight.Add(gone.Text);
        return new(gone.IsFound, gone.Text);
    }
}
