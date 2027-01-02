using Benson.Core.MiniApps;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;

namespace Benson.Windows.UI;

/// <summary>The Mini Apps part of Settings: the ones that were kept, and how to get one. Not there where there are no mini apps.</summary>
internal sealed class MiniAppsCard : WpfControls.StackPanel
{
    private readonly Func<MiniAppWindows?> _find;
    private readonly WpfControls.StackPanel _list = new();
    private readonly WpfControls.StackPanel _editor = new() { Margin = new Wpf.Thickness(0, 8, 0, 0), Visibility = Wpf.Visibility.Collapsed };
    private MiniAppWindows? _windows;

    public MiniAppsCard(Func<MiniAppWindows?> find)
    {
        _find = find;
        Children.Add(_list);
        Children.Add(_editor);
        var footer = Small(MiniAppsText.Footer);
        footer.Margin = new Wpf.Thickness(0, 6, 0, 0);
        Children.Add(footer);
    }

    /// <summary>When Settings opens: whether there are mini apps is known only a while after the start.</summary>
    /// <returns>False: there are none here, so there is nothing to show.</returns>
    public bool Look()
    {
        if (_windows is null && _find() is { } windows)
        {
            _windows = windows;
            // One can be kept or change at any time, on another thread.
            windows.Store.Changed += () => Dispatcher.BeginInvoke(ShowList);
        }
        ShowList();
        return _windows is not null;
    }

    private static WpfControls.TextBlock Small(string text) => new SettingWords() { Text = text, FontSize = 11.5, Foreground = WpfHelpers.TextSecondaryBrush, TextWrapping = Wpf.TextWrapping.Wrap };

    private static WpfControls.Button Button(string label, Action click) =>
        WpfHelpers.MakeModernButton(label, click, cornerRadius: 6, padding: new Wpf.Thickness(10, 4, 10, 4), fontSize: 12);

    private static WpfControls.StackPanel Lines(string title, string detail) => new()
    {
        Margin = new Wpf.Thickness(0, 0, 10, 0), VerticalAlignment = Wpf.VerticalAlignment.Center,
        Children = { new SettingWords { Text = title, FontSize = 12.5, TextWrapping = Wpf.TextWrapping.Wrap }, Small(detail) }
    };

    private void ShowList()
    {
        _list.Children.Clear();
        var apps = _windows?.Store.All ?? [];
        if (apps.Count == 0) _list.Children.Add(Lines(MiniAppsText.EmptyTitle, MiniAppsText.EmptyDetail));
        foreach (var app in apps) _list.Children.Add(Row(app));
    }

    private WpfControls.DockPanel Row(MiniApp app)
    {
        var menu = new WpfControls.ContextMenu();
        void Add(string label, Action click)
        {
            var choice = new WpfControls.MenuItem { Header = label };
            choice.Click += (_, _) => click();
            menu.Items.Add(choice);
        }
        Add(MiniAppsText.Rename, () => Rename(app));
        Add(MiniAppsText.Delete, () => _windows?.Forget(app));
        WpfControls.Button more = null!;
        more = Button("\u22EF", () =>
        {
            menu.PlacementTarget = more;
            menu.IsOpen = true;
        });
        more.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfAutomation.AutomationProperties.SetName(more, MiniAppsText.MoreFor(app));
        var buttons = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center, Children = { Button(MiniAppsText.Open, () => _windows?.Show(app)), more } };
        WpfControls.DockPanel.SetDock(buttons, WpfControls.Dock.Right);
        return new WpfControls.DockPanel { Margin = new Wpf.Thickness(0, 0, 0, 6), Children = { buttons, Lines(app.Name, MiniAppsText.Changed(app)) } };
    }

    private void Rename(MiniApp app)
    {
        var (field, name, _) = WpfHelpers.MakeDarkTextBox(MiniAppsText.RenameField, app.Name, fontSize: 12);
        WpfAutomation.AutomationProperties.SetName(name, MiniAppsText.RenameField);
        name.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) Take(); };
        var cancel = Button(MiniAppsText.Cancel, Close);
        cancel.Margin = new Wpf.Thickness(0, 0, 6, 0);
        _editor.Children.Clear();
        _editor.Children.Add(new SettingWords { Text = MiniAppsText.RenameTitle, FontSize = 12.5, Margin = new Wpf.Thickness(0, 0, 0, 4) });
        _editor.Children.Add(field);
        _editor.Children.Add(Small(MiniAppsText.RenameHint));
        _editor.Children.Add(new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Right, Margin = new Wpf.Thickness(0, 4, 0, 0),
            Children = { cancel, Button(MiniAppsText.RenameButton, Take) }
        });
        _editor.Visibility = Wpf.Visibility.Visible;
        name.Focus();
        name.SelectAll();

        void Take()
        {
            _windows?.Rename(app.Id, name.Text);
            Close();
        }
        void Close()
        {
            _editor.Children.Clear();
            _editor.Visibility = Wpf.Visibility.Collapsed;
        }
    }
}
