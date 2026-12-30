using Benson.Core.Brain;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>The Schedule part of Settings: every reminder and timed command that is waiting, to add, change, pause, run and delete.</summary>
internal sealed class ScheduleCard : WpfControls.StackPanel
{
    private readonly LocalScheduler _scheduler;
    private readonly Action<ScheduledItem> _runNow;
    private readonly SkillStore? _skills;
    private readonly WpfControls.StackPanel _list = new();
    private readonly WpfControls.StackPanel _editor = new() { Margin = new Wpf.Thickness(0, 8, 0, 0) };
    private readonly WpfControls.TextBlock _problem = Small(string.Empty, WpfHelpers.AccentAmberBrush);
    private readonly WpfControls.Button _new;
    private ScheduleDraft? _draft;

    public ScheduleCard(LocalScheduler scheduler, Action<ScheduledItem> runNow, SkillStore? skills = null)
    {
        _scheduler = scheduler;
        _runNow = runNow;
        _skills = skills;
        _new = Button("New\u2026", () => Edit(new ScheduleDraft()));
        _new.HorizontalAlignment = Wpf.HorizontalAlignment.Right;
        Children.Add(_list);
        Children.Add(_new);
        Children.Add(_editor);
        var footer = Small(ScheduleText.Footer);
        footer.Margin = new Wpf.Thickness(0, 6, 0, 0);
        footer.ToolTip = string.Join("\n", ScheduleText.Examples.Select(e => $"{e.Title}: {e.Example}"));
        Children.Add(footer);
        ShowList();
        ShowEditor();
        // One can go off at any time, on another thread.
        _scheduler.Changed += () => Dispatcher.BeginInvoke(ShowList);
        // "Today" may be yesterday by now.
        IsVisibleChanged += (_, _) => { if (IsVisible) ShowList(); };
    }

    internal static WpfControls.TextBlock Small(string text, System.Windows.Media.Brush? color = null) => new()
    {
        Text = text, FontSize = 10, Foreground = color ?? WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap
    };

    internal static WpfControls.Button Button(string label, Action onClick, bool isDestructive = false) =>
        WpfHelpers.MakeModernButton(label, onClick, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11, isDestructive: isDestructive);

    /// <summary>Words on the left, and what goes with them on the right.</summary>
    internal static WpfControls.Grid Pair(Wpf.UIElement left, Wpf.UIElement right, bool isLabel = false)
    {
        var grid = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new() { Width = isLabel ? new Wpf.GridLength(88) : new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = isLabel ? new Wpf.GridLength(1, Wpf.GridUnitType.Star) : Wpf.GridLength.Auto });
        WpfControls.Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static WpfControls.Grid Labelled(string label, Wpf.UIElement control) =>
        Pair(new WpfControls.TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center }, control, isLabel: true);

    internal static WpfControls.StackPanel Lines(string title, string detail) => new()
    {
        Margin = new Wpf.Thickness(0, 0, 10, 0),
        VerticalAlignment = Wpf.VerticalAlignment.Center,
        Children = { new WpfControls.TextBlock { Text = title, FontSize = 11.8, TextWrapping = Wpf.TextWrapping.Wrap }, Small(detail) }
    };

    private void ShowList()
    {
        var items = _scheduler.Items;
        _list.Children.Clear();
        if (items.Count == 0) _list.Children.Add(Lines(ScheduleText.EmptyTitle, ScheduleText.EmptyDetail));
        foreach (var item in items) _list.Children.Add(Row(item));
        _new.IsEnabled = items.Count < LocalScheduler.MaxPending;
    }

    private WpfControls.Grid Row(ScheduledItem item)
    {
        var isOn = WpfHelpers.MakeDarkToggle(!item.IsPaused, on => _scheduler.SetPaused(!on, item.Id));
        WpfAutomation.AutomationProperties.SetName(isOn, $"{item.Label} is on");
        var menu = new WpfControls.ContextMenu();
        void Add(string label, Action onClick)
        {
            var choice = new WpfControls.MenuItem { Header = label };
            choice.Click += (_, _) => onClick();
            menu.Items.Add(choice);
        }
        Add("Edit\u2026", () => Edit(new ScheduleDraft(item)));
        Add("Run Now", () => _runNow(item));
        menu.Items.Add(new WpfControls.Separator());
        Add("Delete", () => _scheduler.Cancel(item.Id));
        WpfControls.Button more = null!;
        more = Button("\u22EF", () =>
        {
            menu.PlacementTarget = more;
            menu.IsOpen = true;
        });
        more.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfAutomation.AutomationProperties.SetName(more, $"More for {item.Label}");
        var right = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center, Children = { isOn, more } };
        return Pair(Lines(item.Label, ScheduleText.Detail(item)), right);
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
        _editor.Visibility = _draft is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _new.Visibility = _draft is null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _problem.Visibility = Wpf.Visibility.Collapsed;
        if (_draft is not { } draft) return;

        void Changed() => _problem.Visibility = Wpf.Visibility.Collapsed;
        _editor.Children.Add(Labelled("What", Choice([(false, "Do something"), (true, "Remind me")], draft.IsReminder, v => { draft.IsReminder = v; ShowEditor(); })));
        _editor.Children.Add(Labelled(string.Empty, Field(draft.Text, ScheduleText.Hint(draft.IsReminder), $"What {AssistantName.Current} does or reminds you of", v => { draft.Text = v; Changed(); })));
        _editor.Children.Add(Labelled("Repeat", Choice(ScheduleText.Often, draft.Often, v => { draft.Often = v; ShowEditor(); })));
        if (draft.Often == ScheduleOften.Days) _editor.Children.Add(Labelled("On", Days(draft, Changed)));
        if (draft.Often == ScheduleOften.Interval)
        {
            _editor.Children.Add(Labelled("Every", Choice(
                [.. draft.OfferedMinutes.Select(m => (m, LocalScheduler.DescribeDelay(m * 60.0)))], draft.Minutes, v => { draft.Minutes = v; Changed(); })));
        }
        else
        {
            if (draft.Often == ScheduleOften.Once)
            {
                var day = new WpfControls.DatePicker { SelectedDate = draft.Date, FontSize = 11.5 };
                WpfAutomation.AutomationProperties.SetName(day, "Day");
                day.SelectedDateChanged += (_, _) =>
                {
                    if (day.SelectedDate is not { } date) return;
                    draft.Date = date.Date;
                    Changed();
                };
                _editor.Children.Add(Labelled("On", day));
            }
            _editor.Children.Add(Labelled("At", Field(draft.Time, "17:30", "Time", v => { draft.Time = v; Changed(); })));
        }
        _editor.Children.Add(_problem);
        var cancel = Button("Cancel", Close);
        cancel.Margin = new Wpf.Thickness(0, 0, 6, 0);
        _editor.Children.Add(new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Right, Margin = new Wpf.Thickness(0, 4, 0, 0),
            Children = { cancel, Button("Save", Save) }
        });
    }

    internal static WpfControls.ComboBox Choice<T>(IReadOnlyList<(T Value, string Label)> choices, T selected, Action<T> onChange) where T : notnull
    {
        var combo = WpfHelpers.MakeDarkComboBox();
        foreach (var (value, label) in choices)
            combo.Items.Add(new WpfControls.ComboBoxItem { Content = label, Tag = value, IsSelected = EqualityComparer<T>.Default.Equals(value, selected) });
        combo.SelectionChanged += (_, _) =>
        {
            // After the menu has closed: what is chosen here may put other fields in its place.
            if (combo.SelectedItem is WpfControls.ComboBoxItem { Tag: T value }) combo.Dispatcher.BeginInvoke(() => onChange(value));
        };
        return combo;
    }

    internal static WpfControls.Grid Field(string text, string hint, string name, Action<string> onChange)
    {
        var (container, box, _) = WpfHelpers.MakeDarkTextBox(hint, text, fontSize: 11.5);
        WpfAutomation.AutomationProperties.SetName(box, name);
        box.TextChanged += (_, _) => onChange(box.Text ?? string.Empty);
        return container;
    }

    private static WpfControls.WrapPanel Days(ScheduleDraft draft, Action changed)
    {
        var row = new WpfControls.WrapPanel();
        foreach (var (day, name) in ScheduleText.Week())
        {
            int bit = ScheduleRepeat.Bit(day);
            var toggle = new WpfControls.Primitives.ToggleButton
            {
                Content = name, FontSize = 10.5, Padding = new Wpf.Thickness(5, 2, 5, 2), Margin = new Wpf.Thickness(0, 0, 3, 3), IsChecked = (draft.Days & bit) != 0
            };
            WpfAutomation.AutomationProperties.SetName(toggle, day.ToString());
            toggle.Click += (_, _) =>
            {
                draft.Days = toggle.IsChecked == true ? draft.Days | bit : draft.Days & ~bit;
                changed();
            };
            row.Children.Add(toggle);
        }
        return row;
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
            _problem.Visibility = Wpf.Visibility.Visible;
            return;
        }
        Close();
    }
}
