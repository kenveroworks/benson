using Benson.Core.Models;

namespace Benson.Core.Brain;

// The to-do list under the bar (ToDoList). It has no step of its own: `remember` and `forget` with one of its kinds are about it.
public sealed partial class JarvisOrchestrator
{
    private ToDoList? _toDos;

    /// <summary>The app gives it. Null: there is no list, and the model hears of none.</summary>
    public ToDoList? ToDos
    {
        get => _toDos;
        set
        {
            _toDos = value;
            _journal.PutListBack = value is null ? null : value.PutBack;
        }
    }

    private string? ToDoNote()
    {
        if (ToDos is not { } list) return null;
        // What a page put there is read again with every request.
        if (list.HoldsOthersWords) lock (_lock) _sessionWebTainted = true;
        return RedactIfEnabled(list.Note(_state.BarRests));
    }

    private bool IsAboutTheList(ActionStep step) => ToDos is not null && ToDoList.IsKind(step.Kind);

    private SingleExecResult ChangeTheList(ActionStep step)
    {
        if (ToDos is not { } list) return new(false, "there is no to-do list in this copy of Benson");
        List<string> said;
        bool mayBeFromAPage;
        lock (_lock)
        {
            if (_spokenCommand.Length == 0) return new(false, "only the user can ask for that");
            (said, mayBeFromAPage) = (WordsThatCountLocked(UserWordsLifetime), _sessionWebTainted);
        }
        string kind = step.Kind!.Trim().ToLowerInvariant(), words = First(step.Text, step.Label, step.Target);
        string number = step.Id?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, which = First(step.Target, number, step.Text, step.Label);
        bool isFromAPage = mayBeFromAPage && !Forgetting.IsOwn(words, said, everyWord: false);
        var before = list.Copy();
        var done = (step.Op, kind) switch
        {
            ("forget", _) or (_, "forget") => list.Remove(which),
            (_, "done") => list.Tick(which),
            (_, "not_done") => list.Tick(which, isDone: false),
            (_, "list") => words.ToLowerInvariant() switch { "hide" => list.Hide(), "fold" => list.Fold(), _ => list.Show() },
            // With the one it is about as well, it gets other words.
            _ when !isFromAPage && First(step.Text).Length > 0 && First(step.Target, number) is { Length: > 0 } old and not "task" && list.Change(old, words) is { IsFound: true } changed => changed,
            _ => list.Add(words, isFromAPage)
        };
        if (!done.IsFound) return new(false, done.Text);
        if (!list.Copy().SequenceEqual(before)) _journal.Record(ReversibleEntry.ChangedList(before));
        // What the user sees change needs no words.
        if (!list.IsShown || list.IsFolded || !(_state.BarRests || list.KeepsBar)) lock (_lock) _doneOutOfSight.Add(done.Text);
        return new(true, done.Text);

        static string First(params string?[] all) => all.FirstOrDefault(static w => !string.IsNullOrWhiteSpace(w))?.Trim() ?? string.Empty;
    }
}
