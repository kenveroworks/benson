using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Benson.Core.MiniApps;

namespace Benson.Linux.UI;

/// <summary>The Mini Apps page of Settings: the ones that were kept, and how to get one.</summary>
internal sealed class MiniAppsPage : StackPanel
{
    private readonly MiniAppWindows _windows;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _editor = new() { Spacing = 8 };
    private readonly Border _editorCard;

    public MiniAppsPage(MiniAppWindows windows)
    {
        _windows = windows;
        _editorCard = UiKit.Section(MiniAppsText.RenameTitle, _editor);
        _editorCard.IsVisible = false;
        Children.Add(UiKit.Section(MiniAppsText.Title, _list, UiKit.Words(MiniAppsText.Footer, 11, UiKit.Muted, wrap: true)));
        Children.Add(_editorCard);
        Children.Add(UiKit.Section(MiniAppsText.SayItTitle, [.. MiniAppsText.Examples.Select(static e => Line(e.Title, e.Example))]));
        ShowList();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _windows.Store.Changed += OnChanged;
        ShowList();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _windows.Store.Changed -= OnChanged;
    }

    /// <summary>One can be kept or change at any time, on another thread.</summary>
    private void OnChanged() => Dispatcher.UIThread.Post(ShowList);

    private static Control Line(string title, string detail) => new StackPanel
    {
        Spacing = 2,
        Children = { UiKit.Words(title), UiKit.Words(detail, 11, UiKit.Muted, wrap: true) }
    };

    private void ShowList()
    {
        var apps = _windows.Store.All;
        _list.Children.Clear();
        if (apps.Count == 0) _list.Children.Add(Line(MiniAppsText.EmptyTitle, MiniAppsText.EmptyDetail));
        foreach (var app in apps) _list.Children.Add(Row(app));
    }

    private Control Row(MiniApp app)
    {
        var more = UiKit.Button("\u22EF", () => { });
        AutomationProperties.SetName(more, MiniAppsText.MoreFor(app));
        more.Flyout = new MenuFlyout { Items = { Choice(MiniAppsText.Rename, () => Rename(app)), Choice(MiniAppsText.Delete, () => _windows.Forget(app)) } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { UiKit.Button(MiniAppsText.Open, () => _windows.Show(app)), more } };
        return UiKit.Row(app.Name, buttons, MiniAppsText.Changed(app));
    }

    private static MenuItem Choice(string label, Action onClick)
    {
        var choice = new MenuItem { Header = label };
        choice.Click += (_, _) => onClick();
        return choice;
    }

    internal void Rename(MiniApp app)
    {
        var name = new TextBox { Text = app.Name, FontSize = 12 };
        AutomationProperties.SetName(name, MiniAppsText.RenameField);
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Take(); };
        _editor.Children.Clear();
        _editor.Children.AddRange(
        [
            name, UiKit.Words(MiniAppsText.RenameHint, 11, UiKit.Muted, wrap: true),
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { UiKit.Button(MiniAppsText.Cancel, Close), UiKit.Button(MiniAppsText.RenameButton, Take, primary: true) }
            }
        ]);
        _editorCard.IsVisible = true;
        name.Focus();
        name.SelectAll();

        void Take()
        {
            _windows.Rename(app.Id, name.Text ?? string.Empty);
            Close();
        }
        void Close()
        {
            _editorCard.IsVisible = false;
            _editor.Children.Clear();
        }
    }
}
