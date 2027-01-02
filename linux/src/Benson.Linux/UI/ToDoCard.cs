using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;
using Benson.Core.Brain;

namespace Benson.Linux.UI;

/// <summary>
/// The user's to-do list, right under the bar and part of the same card. A click on a circle ticks off, the X that shows
/// under the pointer deletes, the plus takes a new one from the keyboard, and the arrow, like a click
/// anywhere on that line, folds the list to one line.
/// </summary>
internal sealed class ToDoCard : Border
{
    private const double Side = 13, TickSize = 16;
    private static readonly IBrush Words = UiKit.Hex("#EBFFFFFF"), DoneWords = UiKit.Hex("#61FFFFFF"), Signs = UiKit.Hex("#99FFFFFF"), Ring = UiKit.Hex("#66FFFFFF"),
        Filled = UiKit.Hex("#FF0A6EED"), Line = UiKit.Hex("#1AFFFFFF"),
        BrightSigns = UiKit.Hex("#E0FFFFFF"), Round = UiKit.Hex("#21FFFFFF");

    private readonly ToDoList _list;
    private readonly Action<bool> _wantsKeyboard;
    private readonly StackPanel _content = new();
    private readonly TextBox _new;
    private readonly Grid _newRow;
    private bool _isWriting, _isAbove;
    private string? _shown;

    /// <param name="wantsKeyboard">Whether the keys go to the line for a new one.</param>
    public ToDoCard(ToDoList list, Action<bool> wantsKeyboard)
    {
        (_list, _wantsKeyboard) = (list, wantsKeyboard);
        Name = "ToDoCard";
        Background = UiKit.Black;
        BorderBrush = UiKit.Hex("#1FFFFFFF");
        Child = _content;
        AutomationProperties.SetName(this, "To-do list");
        _new = UiKit.Bare(new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Foreground = UiKit.White,
            CaretBrush = UiKit.White,
            FontSize = 13,
            MinHeight = 0,
            MaxLength = ToDoList.LongestText,
            Watermark = "What is there to do?"
        });
        AutomationProperties.SetName(_new, "New to-do");
        _newRow = Row(Circle(isDone: false), _new, null);
        _new.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            string words = e.Key == Key.Enter ? _new.Text ?? string.Empty : string.Empty;
            _new.Text = string.Empty;
            // Enter on an empty line, or Escape, ends the writing. After a line the next one can follow.
            if (string.IsNullOrWhiteSpace(words) || !_list.Add(words).IsFound || _list.Open >= ToDoList.Most) StopWriting();
        };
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
        CornerRadius = above ? new CornerRadius(19, 19, 0, 0) : new CornerRadius(0, 0, 19, 19);
        BorderThickness = above ? new Thickness(1, 1, 1, 0) : new Thickness(1, 0, 1, 1);
        _content.Children.Clear();
        Fill();
        _content.Children.Insert(above ? _content.Children.Count : 0, new Rectangle { Height = 1, Fill = Line, Margin = new Thickness(Side, 0) });
    }

    private void Fill()
    {
        int open = _list.Open;
        if (_list.IsFolded)
        {
            _content.Children.Add(Pressable(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 6,
                Margin = new Thickness(0, 5),
                Children = { UiKit.Text(open == 0 ? "All done" : $"{open} to do", 11.5, UiKit.Hex("#9EFFFFFF"), FontWeight.Medium), Sign(_isAbove ? "M 0,4 L 4,0 L 8,4" : "M 0,0 L 4,4 L 8,0", BrightSigns) }
            }, "Show the to-do list", () => _list.Fold(false)));
            return;
        }
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), Margin = new Thickness(Side, 0, Side - 8, 0), Height = 34, Background = Brushes.Transparent };
        var title = UiKit.Text("To do", 12, Words, FontWeight.SemiBold);
        var count = UiKit.Text(open.ToString(System.Globalization.CultureInfo.CurrentCulture), 12, UiKit.Hex("#73FFFFFF"), FontWeight.Medium);
        count.Margin = new Thickness(6, 0, 0, 0);
        var plus = Pressable(InCircle("M 4.5,0 L 4.5,9 M 0,4.5 L 9,4.5"), "Add one", StartWriting, 29);
        var fold = Pressable(InCircle(_isAbove ? "M 0,0 L 4,4 L 8,0" : "M 0,4 L 4,0 L 8,4"), "Minimise", () => _list.Fold(), 29);
        plus.IsVisible = open < ToDoList.Most;
        (title.VerticalAlignment, count.VerticalAlignment) = (VerticalAlignment.Center, VerticalAlignment.Center);
        foreach (var (part, column) in new (Control, int)[] { (title, 0), (count, 1), (plus, 3), (fold, 4) })
        {
            Grid.SetColumn(part, column);
            head.Children.Add(part);
        }
        head.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            _list.Fold();
        };
        _content.Children.Add(head);
        if (_isWriting) _content.Children.Add(_newRow);
        foreach (var task in _list.Tasks) _content.Children.Add(TaskRow(task));
        _content.Children.Add(new Border { Height = 8 });
        if (_isWriting) Avalonia.Threading.Dispatcher.UIThread.Post(() => _new.Focus());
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
        _new.Focus();
    }

    private Control TaskRow(ToDo task)
    {
        var words = UiKit.Text(task.Text, 13, task.IsDone ? DoneWords : Words, wrap: true);
        if (task.IsDone) words.TextDecorations = TextDecorations.Strikethrough;
        var tick = Pressable(Circle(task.IsDone), task.IsDone ? $"Not done: {task.Text}" : $"Done: {task.Text}", () => _list.Toggle(task.Id));
        var away = Pressable(Sign("M 0,0 L 7,7 M 7,0 L 0,7"), $"Delete: {task.Text}", () => _list.Remove(task.Id), 20);
        away.Opacity = 0;
        var row = Row(tick, words, away);
        row.PointerEntered += (_, _) => away.Opacity = 1;
        row.PointerExited += (_, _) => away.Opacity = 0;
        return row;
    }

    private static Grid Row(Control tick, Control words, Control? away)
    {
        // Its own ground, so that the pointer is also on it between the words.
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,20"), Margin = new Thickness(Side, 0, Side - 7, 0), Background = Brushes.Transparent };
        tick.VerticalAlignment = VerticalAlignment.Top;
        tick.Margin = new Thickness(0, 6, 9, 6);
        words.Margin = new Thickness(0, 5);
        words.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(words, 1);
        row.Children.AddRange([tick, words]);
        if (away is null) return row;
        away.VerticalAlignment = VerticalAlignment.Top;
        away.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetColumn(away, 2);
        row.Children.Add(away);
        return row;
    }

    private static Panel Circle(bool isDone) => new()
    {
        Width = TickSize,
        Height = TickSize,
        Background = Brushes.Transparent,
        Children =
        {
            new Ellipse { Fill = isDone ? Filled : Brushes.Transparent, Stroke = isDone ? null : Ring, StrokeThickness = 1.4 },
            new Path
            {
                Data = UiKit.Geo("M 0,3.2 L 2.6,5.8 L 7.4,0"), Stroke = UiKit.White, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = isDone
            }
        }
    };

    /// <summary>A button that is seen without looking for it.</summary>
    private static Panel InCircle(string sign) => new()
    {
        Width = 21, Height = 21, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Children = { new Ellipse { Fill = Round }, Sign(sign, BrightSigns) }
    };

    private static Path Sign(string data, IBrush? color = null) => new()
    {
        Data = UiKit.Geo(data), Stroke = color ?? Signs, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Counts when the button goes up, as on the bar: the press can also be the start of a drag.</summary>
    private static Border Pressable(Control inside, string name, Action click, double size = double.NaN)
    {
        var area = new Border { Child = inside, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Width = size, Height = size };
        AutomationProperties.SetName(area, name);
        ToolTip.SetTip(area, name.Contains(':') ? null : name);
        area.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            click();
        };
        return area;
    }
}
