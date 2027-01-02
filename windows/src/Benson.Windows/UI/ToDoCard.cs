using System.Windows.Automation;
using System.Windows.Shapes;
using Benson.Core.Brain;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;

namespace Benson.Windows.UI;

/// <summary>
/// The user's to-do list, right under the bar and part of the same card. A click on a circle ticks off, the X that shows
/// under the pointer deletes, the plus takes a new one from the keyboard, and the arrow, like a click
/// anywhere on that line, folds the list to one line.
/// </summary>
internal sealed class ToDoCard : WpfControls.Border
{
    private const double Side = 13, TickSize = 16;
    private static readonly WpfMedia.Brush Words = WpfHelpers.HexBrush("#EBFFFFFF"), DoneWords = WpfHelpers.HexBrush("#61FFFFFF"), Signs = WpfHelpers.HexBrush("#99FFFFFF"),
        Ring = WpfHelpers.HexBrush("#66FFFFFF"), Filled = WpfHelpers.HexBrush("#FF0A6EED"), Line = WpfHelpers.HexBrush("#1AFFFFFF"),
        BrightSigns = WpfHelpers.HexBrush("#E0FFFFFF"), Round = WpfHelpers.HexBrush("#21FFFFFF");

    private readonly ToDoList _list;
    private readonly Action<bool> _wantsKeyboard;
    private readonly WpfControls.StackPanel _content = new();
    private readonly WpfControls.TextBox _new;
    private readonly WpfControls.TextBlock _hint;
    private readonly WpfControls.Grid _newRow;
    private bool _isWriting, _isAbove;
    private string? _shown;

    /// <param name="wantsKeyboard">Whether the keys go to the line for a new one.</param>
    public ToDoCard(ToDoList list, Action<bool> wantsKeyboard)
    {
        (_list, _wantsKeyboard) = (list, wantsKeyboard);
        Background = WpfHelpers.BlackBrush;
        BorderBrush = WpfHelpers.HexBrush("#24FFFFFF");
        HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        Visibility = Wpf.Visibility.Collapsed;
        Effect = WpfHelpers.MakeShadow(blurRadius: 14, shadowDepth: 4, opacity: 0.34);
        Child = _content;
        AutomationProperties.SetName(this, "To-do list");
        _new = new WpfControls.TextBox
        {
            Background = WpfHelpers.TransparentBrush,
            BorderThickness = new Wpf.Thickness(0),
            Padding = new Wpf.Thickness(0),
            Margin = new Wpf.Thickness(-2, 0, 0, 0),
            Foreground = WpfHelpers.WhiteBrush,
            CaretBrush = WpfHelpers.WhiteBrush,
            FontFamily = WpfHelpers.UiFont,
            FontSize = 13,
            MaxLength = ToDoList.LongestText
        };
        AutomationProperties.SetName(_new, "New to-do");
        _hint = Text("What is there to do?", 13, WpfHelpers.HexBrush("#5CFFFFFF"));
        _hint.IsHitTestVisible = false;
        _new.TextChanged += (_, _) => _hint.Visibility = _new.Text.Length == 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _new.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (WpfInput.Key.Enter or WpfInput.Key.Escape)) return;
            e.Handled = true;
            string words = e.Key == WpfInput.Key.Enter ? _new.Text : string.Empty;
            _new.Text = string.Empty;
            // Enter on an empty line, or Escape, ends the writing. After a line the next one can follow.
            if (string.IsNullOrWhiteSpace(words) || !_list.Add(words).IsFound || _list.Open >= ToDoList.Most) StopWriting();
        };
        var field = new WpfControls.Grid();
        field.Children.Add(_hint);
        field.Children.Add(_new);
        _newRow = Row(Circle(isDone: false), field, null);
    }

    public bool IsWriting => _isWriting;

    /// <summary>
    /// Draws the list again when it has changed. A row that stays is not touched: it may be under a press. The list ends the
    /// card that the bar begins, or begins it when it opens above the bar.
    /// </summary>
    public void Sync(bool above)
    {
        _isAbove = above;
        string look = $"{above} {_list.IsFolded} {_isWriting}\n{string.Join('\n', _list.Tasks.Select(static t => $"{t.Id} {t.IsDone} {t.Text}"))}";
        if (look == _shown) return;
        _shown = look;
        CornerRadius = above ? new Wpf.CornerRadius(19, 19, 0, 0) : new Wpf.CornerRadius(0, 0, 19, 19);
        BorderThickness = above ? new Wpf.Thickness(0.9, 0.9, 0.9, 0) : new Wpf.Thickness(0.9, 0, 0.9, 0.9);
        _content.Children.Clear();
        Fill();
        _content.Children.Insert(above ? _content.Children.Count : 0, new Rectangle { Height = 1, Fill = Line, Margin = new Wpf.Thickness(Side, 0, Side, 0) });
    }

    private void Fill()
    {
        int open = _list.Open;
        if (_list.IsFolded)
        {
            var sign = Sign(_isAbove ? "M 0,4 L 4,0 L 8,4" : "M 0,0 L 4,4 L 8,0", BrightSigns);
            sign.Margin = new Wpf.Thickness(6, 1, 0, 0);
            var line = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Center, Margin = new Wpf.Thickness(0, 4, 0, 5) };
            line.Children.Add(Text(open == 0 ? "All done" : $"{open} to do", 11.5, WpfHelpers.HexBrush("#9EFFFFFF"), Wpf.FontWeights.Medium));
            line.Children.Add(sign);
            _content.Children.Add(Pressable(line, "Show the to-do list", () => _list.Fold(false)));
            return;
        }
        var head = new WpfControls.Grid { Margin = new Wpf.Thickness(Side, 0, Side - 8, 0), Height = 34, Background = WpfHelpers.TransparentBrush };
        foreach (var width in new[] { Wpf.GridLength.Auto, Wpf.GridLength.Auto, new Wpf.GridLength(1, Wpf.GridUnitType.Star), Wpf.GridLength.Auto, Wpf.GridLength.Auto })
            head.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = width });
        var count = Text(open.ToString(System.Globalization.CultureInfo.CurrentCulture), 12, WpfHelpers.HexBrush("#73FFFFFF"), Wpf.FontWeights.Medium);
        count.Margin = new Wpf.Thickness(6, 0, 0, 0);
        var plus = Pressable(InCircle("M 4.5,0 L 4.5,9 M 0,4.5 L 9,4.5"), "Add one", StartWriting, 29);
        var fold = Pressable(InCircle(_isAbove ? "M 0,0 L 4,4 L 8,0" : "M 0,4 L 4,0 L 8,4"), "Minimise", () => _list.Fold(), 29);
        plus.Visibility = open < ToDoList.Most ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        foreach (var (part, column) in new (Wpf.FrameworkElement, int)[]
                 { (Text("To do", 12, Words, Wpf.FontWeights.SemiBold), 0), (count, 1), (plus, 3), (fold, 4) })
        {
            WpfControls.Grid.SetColumn(part, column);
            head.Children.Add(part);
        }
        head.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _list.Fold();
        };
        _content.Children.Add(head);
        if (_isWriting) _content.Children.Add(_newRow);
        foreach (var task in _list.Tasks) _content.Children.Add(TaskRow(task));
        _content.Children.Add(new WpfControls.Border { Height = 8 });
        if (_isWriting) Dispatcher.BeginInvoke(FocusField);
    }

    public void FocusField()
    {
        _new.Focus();
        WpfInput.Keyboard.Focus(_new);
    }

    public void StopWriting()
    {
        if (!_isWriting) return;
        _isWriting = false;
        _new.Text = string.Empty;
        _wantsKeyboard(false);
        Sync(_isAbove);
    }

    private void StartWriting()
    {
        if (_isWriting) return;
        _isWriting = true;
        Sync(_isAbove);
        _wantsKeyboard(true);
    }

    private WpfControls.Grid TaskRow(ToDo task)
    {
        var words = Text(task.Text, 13, task.IsDone ? DoneWords : Words);
        words.TextWrapping = Wpf.TextWrapping.Wrap;
        if (task.IsDone) words.TextDecorations = Wpf.TextDecorations.Strikethrough;
        var tick = Pressable(Circle(task.IsDone), task.IsDone ? $"Not done: {task.Text}" : $"Done: {task.Text}", () => _list.Toggle(task.Id));
        var away = Pressable(Sign("M 0,0 L 7,7 M 7,0 L 0,7"), $"Delete: {task.Text}", () => _list.Remove(task.Id), 20);
        away.Opacity = 0;
        var row = Row(tick, words, away);
        row.MouseEnter += (_, _) => away.Opacity = 1;
        row.MouseLeave += (_, _) => away.Opacity = 0;
        return row;
    }

    private static WpfControls.Grid Row(Wpf.FrameworkElement tick, Wpf.FrameworkElement words, Wpf.FrameworkElement? away)
    {
        // Its own ground, so that the pointer is also on it between the words.
        var row = new WpfControls.Grid { Margin = new Wpf.Thickness(Side, 0, Side - 7, 0), Background = WpfHelpers.TransparentBrush };
        foreach (var width in new[] { Wpf.GridLength.Auto, new Wpf.GridLength(1, Wpf.GridUnitType.Star), new Wpf.GridLength(20) })
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = width });
        tick.VerticalAlignment = Wpf.VerticalAlignment.Top;
        tick.Margin = new Wpf.Thickness(0, 6, 9, 6);
        words.Margin = new Wpf.Thickness(0, 5, 0, 5);
        words.VerticalAlignment = Wpf.VerticalAlignment.Center;
        WpfControls.Grid.SetColumn(words, 1);
        row.Children.Add(tick);
        row.Children.Add(words);
        if (away is null) return row;
        away.VerticalAlignment = Wpf.VerticalAlignment.Top;
        away.Margin = new Wpf.Thickness(0, 4, 0, 0);
        WpfControls.Grid.SetColumn(away, 2);
        row.Children.Add(away);
        return row;
    }

    private static WpfControls.Grid Circle(bool isDone)
    {
        var circle = new WpfControls.Grid { Width = TickSize, Height = TickSize, Background = WpfHelpers.TransparentBrush };
        circle.Children.Add(new Ellipse { Fill = isDone ? Filled : WpfHelpers.TransparentBrush, Stroke = isDone ? null : Ring, StrokeThickness = 1.4 });
        if (isDone) circle.Children.Add(Sign("M 0,3.2 L 2.6,5.8 L 7.4,0", WpfHelpers.WhiteBrush, 1.6));
        return circle;
    }

    /// <summary>A button that is seen without looking for it.</summary>
    private static WpfControls.Grid InCircle(string sign)
    {
        var circle = new WpfControls.Grid { Width = 21, Height = 21, HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center };
        circle.Children.Add(new Ellipse { Fill = Round });
        circle.Children.Add(Sign(sign, BrightSigns));
        return circle;
    }

    private static Path Sign(string data, WpfMedia.Brush? color = null, double thickness = 1.5) => new()
    {
        Data = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(data)),
        Stroke = color ?? Signs,
        StrokeThickness = thickness,
        StrokeStartLineCap = WpfMedia.PenLineCap.Round,
        StrokeEndLineCap = WpfMedia.PenLineCap.Round,
        StrokeLineJoin = WpfMedia.PenLineJoin.Round,
        HorizontalAlignment = Wpf.HorizontalAlignment.Center,
        VerticalAlignment = Wpf.VerticalAlignment.Center
    };

    private static WpfControls.TextBlock Text(string text, double size, WpfMedia.Brush color, Wpf.FontWeight? weight = null) => new()
    {
        Text = text,
        FontFamily = WpfHelpers.UiFont,
        FontSize = size,
        FontWeight = weight ?? Wpf.FontWeights.Normal,
        Foreground = color,
        VerticalAlignment = Wpf.VerticalAlignment.Center
    };

    /// <summary>Counts when the button goes up, as on the bar: the press can also be the start of a drag.</summary>
    private static Target Pressable(Wpf.UIElement inside, string name, Action click, double size = double.NaN)
    {
        var area = new Target(click) { Child = inside, Background = WpfHelpers.TransparentBrush, Cursor = WpfInput.Cursors.Hand, Width = size, Height = size };
        AutomationProperties.SetName(area, name);
        if (!name.Contains(':')) area.ToolTip = name;
        area.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return area;
    }

    /// <summary>A button for whoever reads the screen or presses by name.</summary>
    private sealed class Target(Action click) : WpfControls.Border
    {
        protected override Wpf.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this, click);

        private sealed class Peer(Target owner, Action click) : Wpf.Automation.Peers.FrameworkElementAutomationPeer(owner), Wpf.Automation.Provider.IInvokeProvider
        {
            protected override Wpf.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => Wpf.Automation.Peers.AutomationControlType.Button;
            public override object? GetPattern(Wpf.Automation.Peers.PatternInterface pattern) => pattern == Wpf.Automation.Peers.PatternInterface.Invoke ? this : base.GetPattern(pattern);
            public void Invoke() => owner.Dispatcher.BeginInvoke(click);
        }
    }
}
