using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>The Skills page of Settings: every saved skill with its steps in plain words, to make, change and delete them, or let one start by itself.</summary>
internal sealed class SkillsPage : StackPanel
{
    private readonly AppState _state;
    private readonly SkillEditing _skills;
    private readonly ToggleSwitch _isOn, _suggests;
    private readonly TextBlock _detail;
    private readonly StackPanel _all = new();
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _editor = new() { Spacing = 8 };
    private readonly Border _editorCard;
    private readonly TextBlock _footer = UiKit.Text(SkillSettingsText.Footer, 11, UiKit.Muted, wrap: true);
    private readonly Button _new;
    private readonly HashSet<Guid> _open = [];
    private Guid? _asksToDelete;
    private SkillDraft? _draft;
    private SkillDraftProblem? _problem;

    public SkillsPage(AppState state, SkillEditing skills)
    {
        _state = state;
        _skills = skills;
        _isOn = UiKit.Toggle(state.UsesSkills, on => _state.UsesSkills = on);
        AutomationProperties.SetName(_isOn, SkillSettingsText.Switch);
        var row = (Grid)UiKit.Row(SkillSettingsText.Switch, _isOn, string.Empty);
        _detail = (TextBlock)((StackPanel)row.Children[0]).Children[1];
        _new = UiKit.Button(SkillSettingsText.New, () => Edit(new SkillDraft()));
        _new.HorizontalAlignment = HorizontalAlignment.Right;
        _editorCard = UiKit.Section("New Skill", _editor);
        _suggests = UiKit.Toggle(state.SuggestsSkills, on => _state.SuggestsSkills = on);
        AutomationProperties.SetName(_suggests, SkillSettingsText.Suggests);
        Children.Add(UiKit.Section(SkillSettingsText.PageTitle, row, UiKit.Row(SkillSettingsText.Suggests, _suggests, SkillSettingsText.SuggestsDetail)));
        _all.Children.Add(UiKit.Section(SkillSettingsText.Heading, _list, _new, _footer));
        _all.Children.Add(_editorCard);
        _all.Children.Add(UiKit.Section(SkillSettingsText.TalkHeading, [.. SkillSettingsText.Examples.Select(static e => Line(e.Title, e.Detail))]));
        Children.Add(_all);
        ShowList();
        ShowEditor();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _skills.Store.Changed += OnChanged;
        _state.PropertyChanged += OnStateChanged;
        ShowList();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _skills.Store.Changed -= OnChanged;
        _state.PropertyChanged -= OnStateChanged;
    }

    /// <summary>One can be made, changed or deleted by voice at any time, on another thread.</summary>
    private void OnChanged() => Dispatcher.UIThread.Post(ShowList);

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.UsesSkills) or nameof(AppState.SuggestsSkills)) OnChanged();
    }

    private static StackPanel Line(string title, string detail) => new()
    {
        Spacing = 2,
        Children = { UiKit.Text(title), UiKit.Text(detail, 11, UiKit.Muted, wrap: true) }
    };

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.AddRange(buttons);
        return row;
    }

    private void ShowList()
    {
        var saved = _skills.Store.All();
        bool isOn = _state.UsesSkills;
        _isOn.IsChecked = isOn;
        (_suggests.IsChecked, _suggests.IsEnabled) = (_state.SuggestsSkills, isOn);
        _detail.Text = SkillSettingsText.SwitchDetail(isOn, saved.Count > 0);
        _all.IsVisible = isOn;
        _list.Children.Clear();
        if (saved.Count == 0) _list.Children.Add(Line(SkillSettingsText.EmptyTitle, SkillSettingsText.EmptyDetail));
        foreach (var skill in saved) _list.Children.Add(Row(skill));
        _footer.IsVisible = saved.Count > 0;
    }

    private Control Row(BensonSkill skill)
    {
        bool isOpen = _open.Contains(skill.Id);
        var more = UiKit.Button(isOpen ? "Hide" : "Show", () =>
        {
            if (!_open.Remove(skill.Id)) _open.Add(skill.Id);
            _asksToDelete = null;
            ShowList();
        });
        AutomationProperties.SetName(more, $"{(isOpen ? "Hide" : "Show")} the steps of {skill.Name}");
        var name = (Grid)UiKit.Row(skill.Name, more, SkillSettingsText.Detail(skill));
        if (skill.FlaggedNeedsReview) ((TextBlock)((StackPanel)name.Children[0]).Children[1]).Foreground = UiKit.Amber;
        if (!isOpen) return name;

        var steps = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 6) };
        for (int i = 0; i < skill.Steps.Count; i++) steps.Children.Add(UiKit.Text($"{i + 1}. {SkillText.Describe(skill.Steps[i])}", 12, UiKit.Muted, wrap: true));
        var isAutomatic = UiKit.Toggle(skill.UseAutomatically, on => _skills.Store.SetUseAutomatically(skill.Name, on));
        AutomationProperties.SetName(isAutomatic, $"{skill.Name}: {SkillSettingsText.AutomaticTitle}");
        steps.Children.Add(UiKit.Row(SkillSettingsText.AutomaticTitle, isAutomatic, SkillSettingsText.AutomaticDetail));
        if (_asksToDelete == skill.Id)
        {
            steps.Children.Add(Line(SkillSettingsText.DeleteQuestion(skill.Name), SkillSettingsText.DeleteDetail));
            steps.Children.Add(Buttons(
                UiKit.Button("Cancel", () => AskToDelete(null)),
                UiKit.Button("Delete", () => { _skills.Store.Delete(skill.Name); AskToDelete(null); }, destructive: true)));
        }
        else
        {
            steps.Children.Add(Buttons(
                UiKit.Button("Edit\u2026", () => Edit(new SkillDraft(skill))),
                UiKit.Button("Delete\u2026", () => AskToDelete(skill.Id), destructive: true)));
        }
        return new StackPanel { Spacing = 8, Children = { name, steps } };
    }

    private void AskToDelete(Guid? skill)
    {
        _asksToDelete = skill;
        ShowList();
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
        _editorCard.IsVisible = _draft is not null;
        _new.IsVisible = _draft is null;
        if (_draft is not { } draft) return;
        ((TextBlock)((StackPanel)_editorCard.Child!).Children[0]).Text = draft.Title;

        var name = Field(draft.Name, v => draft.Name = v, "Name", SkillSettingsText.NameExample);
        name.MinWidth = 260;
        _editor.Children.Add(UiKit.Row("Name", name));
        var elsewhere = _skills.Elsewhere(draft);
        for (int i = 0; i < draft.Steps.Count; i++) _editor.Children.Add(StepRow(draft, i, elsewhere.GetValueOrDefault(draft.Steps[i].Id)));

        var add = UiKit.Button("Add Step", () => { });
        var choices = new MenuFlyout();
        foreach (var kind in SkillSettingsText.Choices)
        {
            var choice = new MenuItem { Header = kind.Title() };
            choice.Click += (_, _) => Change(() => draft.Steps.Add(new(kind)));
            choices.Items.Add(choice);
        }
        add.Flyout = choices;
        add.IsEnabled = !draft.IsFull;
        add.HorizontalAlignment = HorizontalAlignment.Left;
        _editor.Children.Add(add);
        _editor.Children.Add(UiKit.Text(SkillSettingsText.EditorFooter, 11, UiKit.Muted, wrap: true));
        if (_problem is not null) _editor.Children.Add(UiKit.Text(_problem.Text, 12, UiKit.Amber, wrap: true));
        _editor.Children.Add(Buttons(UiKit.Button("Cancel", () => Edit(null)), UiKit.Button("Save", Save, primary: true)));
    }

    private void Change(Action change)
    {
        change();
        _problem = null;
        ShowEditor();
    }

    private Control StepRow(SkillDraft draft, int index, string? app)
    {
        var step = draft.Steps[index];
        int number = index + 1;
        var what = new StackPanel { Spacing = 4 };
        if (step.Kind == SkillStepKind.Fixed && step.Saved is { } saved) what.Children.Add(UiKit.Text(SkillText.Describe(saved), wrap: true));
        else
        {
            var kind = UiKit.Combo(step.Kinds.Select(static k => (k, k.Title())), step.Kind, v => Change(() => step.Become(v)));
            AutomationProperties.SetName(kind, $"What to do in step {number}");
            what.Children.Add(kind);
            if (step.Kind.HasText())
            {
                var field = Field(step.Text, v => step.Text = v, $"Step {number}, {step.Kind.Title()}", step.Hint);
                if (step.Kind.IsLong()) field.TextWrapping = TextWrapping.Wrap;
                what.Children.Add(field);
            }
            if (step.Kind is SkillStepKind.OpenSite or SkillStepKind.Arrange)
            {
                bool isSite = step.Kind == SkillStepKind.OpenSite;
                var place = UiKit.Combo(SkillSettingsText.PlacesFor(step.Kind).Select(p => (p, p.Title(isSite))), step.Place, v => step.Place = v);
                AutomationProperties.SetName(place, $"Where step {number} puts it");
                what.Children.Add(place);
            }
        }
        if (app is not null) what.Children.Add(UiKit.Text($"in {app}", 11, UiKit.Muted));

        Button Sign(string sign, string name, Action onClick, bool isOn = true)
        {
            var button = UiKit.Button(sign, onClick, tip: name);
            button.IsEnabled = isOn;
            AutomationProperties.SetName(button, name);
            return button;
        }
        var change = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 0, 0),
            Children =
            {
                Sign("\u2191", $"Move step {number} up", () => Change(() => draft.Move(step.Id, -1)), index > 0),
                Sign("\u2193", $"Move step {number} down", () => Change(() => draft.Move(step.Id, 1)), number < draft.Steps.Count),
                Sign("\u2212", $"Remove step {number}", () => Change(() => draft.Steps.RemoveAll(s => s.Id == step.Id)))
            }
        };
        var label = UiKit.Text($"{number}", 12, _problem?.Step == step.Id ? UiKit.Amber : UiKit.Muted);
        label.VerticalAlignment = VerticalAlignment.Top;
        label.Margin = new Thickness(0, 6, 0, 0);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*,Auto") };
        Grid.SetColumn(what, 1);
        Grid.SetColumn(change, 2);
        row.Children.Add(label);
        row.Children.Add(what);
        row.Children.Add(change);
        return row;
    }

    private static TextBox Field(string text, Action<string> onChange, string name, string hint)
    {
        var field = new TextBox { Text = text, Watermark = hint, FontSize = 12 };
        AutomationProperties.SetName(field, name);
        // Not TextChanged: that comes a moment later, and a row added meanwhile would show the fields without the last words.
        field.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) onChange(field.Text ?? string.Empty); };
        return field;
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
