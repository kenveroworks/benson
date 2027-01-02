using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>The Schedule page of Settings: every reminder and timed command that is waiting, to add, change, pause, run and delete.</summary>
internal sealed class SchedulePage : StackPanel
{
    private readonly LocalScheduler _scheduler;
    private readonly Action<ScheduledItem> _runNow;
    private readonly SkillStore? _skills;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _editor = new() { Spacing = 8 };
    private readonly Border _editorCard;
    private readonly TextBlock _problem = UiKit.Words(string.Empty, 12, UiKit.Amber, wrap: true);
    private readonly Button _new;
    private ScheduleDraft? _draft;

    public SchedulePage(LocalScheduler scheduler, Action<ScheduledItem> runNow, SkillStore? skills = null)
    {
        _scheduler = scheduler;
        _runNow = runNow;
        _skills = skills;
        _new = UiKit.Button("New\u2026", () => Edit(new ScheduleDraft()));
        _new.HorizontalAlignment = HorizontalAlignment.Right;
        _editorCard = UiKit.Section("New", _editor);
        Children.Add(UiKit.Section(ScheduleText.Title, _list, _new, UiKit.Words(ScheduleText.Footer, 11, UiKit.Muted, wrap: true)));
        Children.Add(_editorCard);
        Children.Add(UiKit.Section(ScheduleText.SayItTitle, [.. ScheduleText.Examples.Select(e => Line(e.Title, e.Example))]));
        ShowList();
        ShowEditor();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scheduler.Changed += OnChanged;
        ShowList();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _scheduler.Changed -= OnChanged;
    }

    /// <summary>One can go off at any time, on another thread.</summary>
    private void OnChanged() => Dispatcher.UIThread.Post(ShowList);

    private static Control Line(string title, string detail) => new StackPanel
    {
        Spacing = 2,
        Children = { UiKit.Words(title), UiKit.Words(detail, 11, UiKit.Muted, wrap: true) }
    };

    private void ShowList()
    {
        var items = _scheduler.Items;
        _list.Children.Clear();
        if (items.Count == 0) _list.Children.Add(Line(ScheduleText.EmptyTitle, ScheduleText.EmptyDetail));
        foreach (var item in items) _list.Children.Add(Row(item));
        _new.IsEnabled = items.Count < LocalScheduler.MaxPending;
    }

    private Control Row(ScheduledItem item)
    {
        var isOn = UiKit.Toggle(!item.IsPaused, on => _scheduler.SetPaused(!on, item.Id));
        AutomationProperties.SetName(isOn, $"{item.Label} is on");
        var more = UiKit.Button("\u22EF", () => { });
        AutomationProperties.SetName(more, $"More for {item.Label}");
        more.Flyout = new MenuFlyout
        {
            Items =
            {
                Choice("Edit\u2026", () => Edit(new ScheduleDraft(item))),
                Choice("Run Now", () => _runNow(item)),
                new Separator(),
                Choice("Delete", () => _scheduler.Cancel(item.Id))
            }
        };
        return UiKit.Row(item.Label, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { isOn, more } }, ScheduleText.Detail(item));
    }

    private static MenuItem Choice(string label, Action onClick)
    {
        var choice = new MenuItem { Header = label };
        choice.Click += (_, _) => onClick();
        return choice;
    }

    private void Edit(ScheduleDraft draft)
    {
        _draft = draft;
        ShowEditor();
    }

    /// <summary>Shown again after a choice that changes which fields there are. What was written is in the draft.</summary>
    private void ShowEditor()
    {
        _editor.Children.Clear();
        _editorCard.IsVisible = _draft is not null;
        _problem.IsVisible = false;
        if (_draft is not { } draft) return;
        ((TextBlock)((StackPanel)_editorCard.Child!).Children[0]).Text = draft.Item is null ? "New" : "Edit";

        void Changed() => _problem.IsVisible = false;
        _editor.Children.Add(UiKit.Row("What", UiKit.Combo([(false, "Do something"), (true, "Remind me")], draft.IsReminder, v => { draft.IsReminder = v; ShowEditor(); })));
        var words = Field(draft.Text, v => { draft.Text = v; Changed(); }, $"What {AssistantName.Current} does or reminds you of", ScheduleText.Hint(draft.IsReminder));
        words.TextWrapping = TextWrapping.Wrap;
        _editor.Children.Add(words);
        _editor.Children.Add(UiKit.Row("Repeat", UiKit.Combo(ScheduleText.Often, draft.Often, v => { draft.Often = v; ShowEditor(); })));
        if (draft.Often == ScheduleOften.Days) _editor.Children.Add(UiKit.Row("On", Days(draft, Changed)));
        if (draft.Often == ScheduleOften.Interval)
            _editor.Children.Add(UiKit.Row("Every", UiKit.Combo(draft.OfferedMinutes.Select(m => (m, LocalScheduler.DescribeDelay(m * 60.0))), draft.Minutes, v => { draft.Minutes = v; Changed(); })));
        else
            _editor.Children.Add(UiKit.Row("At", At(draft, Changed)));
        _editor.Children.Add(_problem);
        _editor.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { UiKit.Button("Cancel", Close), UiKit.Button("Save", Save, primary: true) }
        });
    }

    private static Control At(ScheduleDraft draft, Action changed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (draft.Often == ScheduleOften.Once)
        {
            var day = new CalendarDatePicker { SelectedDate = draft.Date, FontSize = 12, MinWidth = 130 };
            AutomationProperties.SetName(day, "Day");
            day.SelectedDateChanged += (_, _) =>
            {
                if (day.SelectedDate is not { } date) return;
                draft.Date = date.Date;
                changed();
            };
            row.Children.Add(day);
        }
        var time = Field(draft.Time, v => { draft.Time = v; changed(); }, "Time", "17:30");
        time.MinWidth = 80;
        row.Children.Add(time);
        return row;
    }

    private static Control Days(ScheduleDraft draft, Action changed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (day, name) in ScheduleText.Week())
        {
            int bit = ScheduleRepeat.Bit(day);
            var toggle = new ToggleButton { Content = name, FontSize = 11, Padding = new Thickness(6, 3), IsChecked = (draft.Days & bit) != 0 };
            AutomationProperties.SetName(toggle, day.ToString());
            toggle.IsCheckedChanged += (_, _) =>
            {
                draft.Days = toggle.IsChecked == true ? draft.Days | bit : draft.Days & ~bit;
                changed();
            };
            row.Children.Add(toggle);
        }
        return row;
    }

    private static TextBox Field(string text, Action<string> onChange, string name, string hint)
    {
        var field = new TextBox { Text = text, Watermark = hint, FontSize = 12 };
        AutomationProperties.SetName(field, name);
        // Not TextChanged: that comes a moment later, and a choice made meanwhile would show the fields without the last words.
        field.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) onChange(field.Text ?? string.Empty); };
        return field;
    }

    private void Close()
    {
        _draft = null;
        ShowEditor();
    }

    private void Save()
    {
        if (_draft?.SaveTo(_scheduler, skills: _skills) is { } problem)
        {
            _problem.Text = ScheduleText.Of(problem);
            _problem.IsVisible = true;
            return;
        }
        Close();
    }
}
