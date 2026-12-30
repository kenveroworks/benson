using Benson.Core.Brain;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using static Benson.Windows.UI.ScheduleCard;

namespace Benson.Windows.UI;

/// <summary>The Skills part of Settings: every saved skill with its steps in plain words, to make, change and delete them, or let one start by itself.</summary>
internal sealed class SkillsCard : WpfControls.StackPanel
{
    private readonly AppState _state;
    private readonly SkillEditing _skills;
    private readonly WpfControls.CheckBox _isOn, _suggests;
    private readonly WpfControls.TextBlock _detail = Small(string.Empty);
    private readonly WpfControls.StackPanel _all = new() { Margin = new Wpf.Thickness(0, 8, 0, 0) };
    private readonly WpfControls.StackPanel _list = new();
    private readonly WpfControls.StackPanel _editor = new() { Margin = new Wpf.Thickness(0, 8, 0, 0) };
    private readonly WpfControls.TextBlock _footer = Small(SkillSettingsText.Footer);
    private readonly WpfControls.Button _new;
    private readonly HashSet<Guid> _open = [];
    private Guid? _asksToDelete;
    private SkillDraft? _draft;
    private SkillDraftProblem? _problem;

    public SkillsCard(AppState state, SkillEditing skills)
    {
        _state = state;
        _skills = skills;
        _isOn = WpfHelpers.MakeDarkToggle(state.UsesSkills, on => _state.UsesSkills = on);
        WpfAutomation.AutomationProperties.SetName(_isOn, SkillSettingsText.Switch);
        _new = Button(SkillSettingsText.New, () => Edit(new SkillDraft()));
        _new.HorizontalAlignment = Wpf.HorizontalAlignment.Right;
        Children.Add(Pair(new WpfControls.StackPanel
        {
            Margin = new Wpf.Thickness(0, 0, 10, 0),
            Children = { new WpfControls.TextBlock { Text = SkillSettingsText.Switch, FontSize = 11.8 }, _detail }
        }, _isOn));
        _suggests = WpfHelpers.MakeDarkToggle(state.SuggestsSkills, on => _state.SuggestsSkills = on);
        WpfAutomation.AutomationProperties.SetName(_suggests, SkillSettingsText.Suggests);
        var suggests = Pair(Lines(SkillSettingsText.Suggests, SkillSettingsText.SuggestsDetail), _suggests);
        suggests.Margin = new Wpf.Thickness(0, 0, 0, 8);
        _all.Children.Add(suggests);
        _footer.Margin = new Wpf.Thickness(0, 6, 0, 0);
        _all.Children.Add(_list);
        _all.Children.Add(_new);
        _all.Children.Add(_editor);
        _all.Children.Add(_footer);
        foreach (var (title, detail) in SkillSettingsText.Examples)
        {
            var example = Lines(title, detail);
            example.Margin = new Wpf.Thickness(0, 6, 0, 0);
            _all.Children.Add(example);
        }
        Children.Add(_all);
        ShowList();
        ShowEditor();
        // One can be made, changed or deleted by voice at any time, on another thread.
        _skills.Store.Changed += () => Dispatcher.BeginInvoke(ShowList);
        _state.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AppState.UsesSkills) or nameof(AppState.SuggestsSkills)) Dispatcher.BeginInvoke(ShowList); };
    }

    private void ShowList()
    {
        var saved = _skills.Store.All();
        bool isOn = _state.UsesSkills;
        _isOn.IsChecked = isOn;
        _suggests.IsChecked = _state.SuggestsSkills;
        _detail.Text = SkillSettingsText.SwitchDetail(isOn, saved.Count > 0);
        _all.Visibility = isOn ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _list.Children.Clear();
        if (saved.Count == 0) _list.Children.Add(Lines(SkillSettingsText.EmptyTitle, SkillSettingsText.EmptyDetail));
        foreach (var skill in saved) _list.Children.Add(Row(skill));
        _footer.Visibility = saved.Count == 0 ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
    }

    private WpfControls.StackPanel Row(BensonSkill skill)
    {
        bool isOpen = _open.Contains(skill.Id);
        var more = Button(isOpen ? "Hide" : "Show", () =>
        {
            if (!_open.Remove(skill.Id)) _open.Add(skill.Id);
            _asksToDelete = null;
            ShowList();
        });
        WpfAutomation.AutomationProperties.SetName(more, $"{(isOpen ? "Hide" : "Show")} the steps of {skill.Name}");
        var name = Lines(skill.Name, SkillSettingsText.Detail(skill));
        if (skill.FlaggedNeedsReview) ((WpfControls.TextBlock)name.Children[1]).Foreground = WpfHelpers.AccentAmberBrush;
        var row = new WpfControls.StackPanel { Children = { Pair(name, more) } };
        if (!isOpen) return row;

        var steps = new WpfControls.StackPanel { Margin = new Wpf.Thickness(10, 0, 0, 8) };
        for (int i = 0; i < skill.Steps.Count; i++) steps.Children.Add(Small($"{i + 1}. {SkillText.Describe(skill.Steps[i])}"));
        var isAutomatic = WpfHelpers.MakeDarkToggle(skill.UseAutomatically, on => _skills.Store.SetUseAutomatically(skill.Name, on));
        WpfAutomation.AutomationProperties.SetName(isAutomatic, $"{skill.Name}: {SkillSettingsText.AutomaticTitle}");
        var automatic = Pair(Lines(SkillSettingsText.AutomaticTitle, SkillSettingsText.AutomaticDetail), isAutomatic);
        automatic.Margin = new Wpf.Thickness(0, 6, 0, 6);
        steps.Children.Add(automatic);
        if (_asksToDelete == skill.Id)
        {
            steps.Children.Add(Lines(SkillSettingsText.DeleteQuestion(skill.Name), SkillSettingsText.DeleteDetail));
            steps.Children.Add(Buttons(
                Button("Cancel", () => { _asksToDelete = null; ShowList(); }),
                Button("Delete", () => { _asksToDelete = null; _skills.Store.Delete(skill.Name); ShowList(); }, isDestructive: true)));
        }
        else
        {
            steps.Children.Add(Buttons(
                Button("Edit\u2026", () => Edit(new SkillDraft(skill))),
                Button("Delete\u2026", () => { _asksToDelete = skill.Id; ShowList(); }, isDestructive: true)));
        }
        row.Children.Add(steps);
        return row;
    }

    private static WpfControls.StackPanel Buttons(WpfControls.Button first, WpfControls.Button second)
    {
        first.Margin = new Wpf.Thickness(0, 0, 6, 0);
        return new()
        {
            Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Right, Margin = new Wpf.Thickness(0, 4, 0, 0),
            Children = { first, second }
        };
    }

    // ---------------- writing one ----------------

    private void Edit(SkillDraft? draft)
    {
        _draft = draft;
        _problem = null;
        ShowEditor();
    }

    /// <summary>Shown again after a change to which rows there are. What was written is in the draft.</summary>
    private void ShowEditor()
    {
        _editor.Children.Clear();
        _editor.Visibility = _draft is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _new.Visibility = _draft is null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (_draft is not { } draft) return;

        _editor.Children.Add(new WpfControls.TextBlock { Text = draft.Title, FontSize = 11.8, FontWeight = Wpf.FontWeights.SemiBold, Margin = new Wpf.Thickness(0, 0, 0, 6) });
        _editor.Children.Add(Pair(new WpfControls.TextBlock { Text = "Name", FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center },
            Field(draft.Name, SkillSettingsText.NameExample, "Name", v => draft.Name = v), isLabel: true));
        var elsewhere = _skills.Elsewhere(draft);
        for (int i = 0; i < draft.Steps.Count; i++) _editor.Children.Add(StepRow(draft, i, elsewhere.GetValueOrDefault(draft.Steps[i].Id)));

        if (_problem is not null) _editor.Children.Add(Small(_problem.Text, WpfHelpers.AccentAmberBrush));
        var add = Menu("Add Step", [.. SkillSettingsText.Choices.Select(kind => (kind.Title(), (Action)(() => Change(() => draft.Steps.Add(new(kind))))))]);
        add.IsEnabled = !draft.IsFull;
        _editor.Children.Add(Pair(Small(SkillSettingsText.EditorFooter), add));
        _editor.Children.Add(Buttons(Button("Cancel", () => Edit(null)), Button("Save", Save)));
    }

    private void Change(Action change)
    {
        change();
        _problem = null;
        ShowEditor();
    }

    private static WpfControls.Button Menu(string label, IReadOnlyList<(string Label, Action OnClick)> choices)
    {
        var menu = new WpfControls.ContextMenu();
        foreach (var (name, onClick) in choices)
        {
            var choice = new WpfControls.MenuItem { Header = name };
            choice.Click += (_, _) => onClick();
            menu.Items.Add(choice);
        }
        WpfControls.Button button = null!;
        button = Button(label, () =>
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        });
        return button;
    }

    private WpfControls.StackPanel StepRow(SkillDraft draft, int index, string? app)
    {
        var step = draft.Steps[index];
        int number = index + 1;
        var what = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 0, 6, 0) };
        if (step.Kind == SkillStepKind.Fixed && step.Saved is { } saved) what.Children.Add(new WpfControls.TextBlock { Text = SkillText.Describe(saved), FontSize = 11.5, TextWrapping = Wpf.TextWrapping.Wrap });
        else
        {
            var kind = Choice([.. step.Kinds.Select(static k => (k, k.Title()))], step.Kind, v => Change(() => step.Become(v)));
            WpfAutomation.AutomationProperties.SetName(kind, $"What to do in step {number}");
            what.Children.Add(kind);
            if (step.Kind.HasText())
            {
                var field = Field(step.Text, step.Hint, $"Step {number}, {step.Kind.Title()}", v => step.Text = v);
                field.Margin = new Wpf.Thickness(0, 4, 0, 0);
                what.Children.Add(field);
            }
            if (step.Kind is SkillStepKind.OpenSite or SkillStepKind.Arrange)
            {
                bool isSite = step.Kind == SkillStepKind.OpenSite;
                var place = Choice([.. SkillSettingsText.PlacesFor(step.Kind).Select(p => (p, p.Title(isSite)))], step.Place, v => step.Place = v);
                place.Margin = new Wpf.Thickness(0, 4, 0, 0);
                WpfAutomation.AutomationProperties.SetName(place, $"Where step {number} puts it");
                what.Children.Add(place);
            }
        }
        if (app is not null) what.Children.Add(Small($"in {app}"));

        WpfControls.Button Sign(string sign, string name, Action onClick, bool isOn = true)
        {
            var button = Button(sign, onClick);
            button.IsEnabled = isOn;
            button.Margin = new Wpf.Thickness(2, 0, 0, 0);
            button.VerticalAlignment = Wpf.VerticalAlignment.Top;
            button.ToolTip = name;
            WpfAutomation.AutomationProperties.SetName(button, name);
            return button;
        }
        var change = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            Children =
            {
                Sign("\u2191", $"Move step {number} up", () => Change(() => draft.Move(step.Id, -1)), index > 0),
                Sign("\u2193", $"Move step {number} down", () => Change(() => draft.Move(step.Id, 1)), number < draft.Steps.Count),
                Sign("\u2212", $"Remove step {number}", () => Change(() => draft.Steps.RemoveAll(s => s.Id == step.Id)))
            }
        };
        var label = new WpfControls.TextBlock { Text = $"{number}", FontSize = 11.5, Width = 20, Margin = new Wpf.Thickness(0, 4, 0, 0) };
        label.Foreground = _problem?.Step == step.Id ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextMutedBrush;
        var row = new WpfControls.DockPanel();
        WpfControls.DockPanel.SetDock(label, WpfControls.Dock.Left);
        row.Children.Add(label);
        row.Children.Add(Pair(what, change));
        return new() { Children = { row } };
    }

    private void Save()
    {
        if (_draft is null) return;
        _problem = _skills.Save(_draft);
        if (_problem is null) _draft = null;
        ShowEditor();
        ShowList();
    }
}
