using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.Models;
using Benson.Core.State;
using Path = Avalonia.Controls.Shapes.Path;

namespace Benson.Linux.UI;

/// <summary>
/// What the pages of Settings are made of: cards with an icon, a name, one short line and one control. What is rarely needed
/// stands behind the Advanced card, as rows. The words are in <see cref="SettingsCards"/>.
/// </summary>
internal static class CardKit
{
    public static readonly IBrush Ground = UiKit.Hex("#0EFFFFFF"), UnderMouse = UiKit.Hex("#16FFFFFF"), Edge = UiKit.Hex("#1FFFFFFF"), EdgeUnderMouse = UiKit.Hex("#33FFFFFF");
    public static readonly IBrush Blue = UiKit.Hex("#FF3B82F6"), Link = UiKit.Hex("#FF3A9BFF"), ChosenGround = UiKit.Hex("#293B82F6"), Green = UiKit.Hex("#FF34C95C"), Coral = UiKit.Hex("#FFF0654F"), Rest = UiKit.Hex("#1AFFFFFF");
    public const double Radius = 12, Room = 12, IconSize = 36;

    /// <summary>The switches, lists and fields of a window in Benson's colours instead of the toolkit's.</summary>
    public static void Dress(Window window)
    {
        IBrush field = UiKit.Hex("#FF1C1F26"), edge = UiKit.Hex("#1EFFFFFF"), edgeUnderMouse = UiKit.Hex("#3DFFFFFF"), off = UiKit.Hex("#FF55575D");
        void Give(IBrush brush, params string[] names) { foreach (string name in names) window.Resources[name] = brush; }
        Give(Green, "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed", "ToggleSwitchStrokeOn", "ToggleSwitchStrokeOnPointerOver", "ToggleSwitchStrokeOnPressed");
        Give(off, "ToggleSwitchFillOff", "ToggleSwitchFillOffPointerOver", "ToggleSwitchFillOffPressed", "ToggleSwitchStrokeOff", "ToggleSwitchStrokeOffPointerOver", "ToggleSwitchStrokeOffPressed");
        Give(UiKit.White, "ToggleSwitchKnobFillOff", "ToggleSwitchKnobFillOffPointerOver", "ToggleSwitchKnobFillOffPressed", "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed");
        Give(field, "ComboBoxBackground", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Give(edge, "ComboBoxBorderBrush", "TextControlBorderBrush");
        Give(edgeUnderMouse, "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "TextControlBorderBrushPointerOver");
        Give(Blue, "TextControlBorderBrushFocused");
        window.Resources["ControlCornerRadius"] = new CornerRadius(7);
    }

    /// <summary>What stands on a page, one below the other.</summary>
    public static StackPanel Stack(params Control[] parts)
    {
        var stack = new StackPanel { Spacing = SettingsCards.Gap };
        stack.Children.AddRange(parts);
        return stack;
    }

    /// <summary>Small grey words over a group of cards.</summary>
    public static TextBlock Heading(string text)
    {
        var line = UiKit.Words(text, 12.5, UiKit.Muted, FontWeight.SemiBold);
        line.Margin = new Thickness(0, 8, 0, -2);
        AutomationProperties.SetHeadingLevel(line, 2);
        return line;
    }

    /// <summary>A grey or orange line of its own between the cards.</summary>
    public static TextBlock Note(string? text, bool isProblem = false)
    {
        var line = UiKit.Words(text ?? string.Empty, 12, isProblem ? UiKit.Amber : UiKit.Muted, wrap: true);
        line.IsVisible = !string.IsNullOrEmpty(text);
        return line;
    }

    public static Border Card(Control content, double room = Room) => new()
    {
        Background = Ground, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Radius), Padding = new Thickness(room), Child = content
    };

    /// <summary>An icon, a name, one short line, and the control at the top right. <paramref name="more"/> stands below the words.</summary>
    public static Border Card(CardText text, Control? control = null, params Control[] more) => Card(new CardWords(text), text.Icon, control, more);

    public static Border Card(CardWords words, string icon, Control? control = null, params Control[] more)
    {
        var stack = new StackPanel { Spacing = 9, Children = { Top(new SettingsIcon(icon, IconSize), control), words } };
        stack.Children.AddRange(more);
        return Card(stack);
    }

    /// <summary>The picture at the left, and what can be done at the right of it.</summary>
    /// <summary>A number a card is about: what counts stands large, and its unit small beside it.</summary>
    public static TextBlock Figure() => UiKit.Words(string.Empty, 25, UiKit.White, FontWeight.Bold);

    public static void Tell(TextBlock figure, IEnumerable<(string Text, bool IsLarge)> parts)
    {
        figure.Inlines = [];
        foreach (var (text, isLarge) in parts)
            figure.Inlines.Add(isLarge ? new Run(text) : new Run(text) { FontSize = 14.5, FontWeight = FontWeight.SemiBold, Foreground = UiKit.Muted });
    }

    public static Grid Top(Control picture, Control? control)
    {
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { picture } };
        (picture.HorizontalAlignment, picture.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
        if (control is null) return top;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(control, 1);
        top.Children.Add(control);
        return top;
    }

    /// <summary>Only the switch: the words beside it are on the card.</summary>
    public static ToggleSwitch Switch(string name, bool isOn, Action<bool> turn)
    {
        var toggle = UiKit.Toggle(isOn, turn);
        toggle.Margin = new Thickness(0, 0, -UiKit.BesideSwitch, 0);
        AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    /// <summary>As wide as its card.</summary>
    public static ComboBox Wide(string name, ComboBox choice)
    {
        (choice.MinWidth, choice.HorizontalAlignment) = (0, HorizontalAlignment.Stretch);
        AutomationProperties.SetName(choice, name);
        return choice;
    }

    /// <summary>A card that is a button as a whole.</summary>
    public static Button Pressable(Control content, Action act, bool isChosen = false)
    {
        var button = UiKit.Button(string.Empty, act);
        button.Content = content;
        button.CornerRadius = new CornerRadius(Radius);
        (button.HorizontalAlignment, button.VerticalAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        (button.HorizontalContentAlignment, button.VerticalContentAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Top);
        button.Cursor = new Cursor(StandardCursorType.Hand);
        Choose(button, isChosen);
        return button;
    }

    /// <summary>The one in use has a blue edge.</summary>
    public static void Choose(Button card, bool isChosen)
    {
        double edge = isChosen ? 2 : 1;
        (card.BorderThickness, card.Padding) = (new Thickness(edge), new Thickness(Room + 1 - edge));
        (card.Background, card.BorderBrush) = (isChosen ? ChosenGround : Ground, isChosen ? Blue : Edge);
        // The theme has colours of its own for a button under the mouse.
        foreach (string held in new[] { "PointerOver", "Pressed" })
            (card.Resources[$"ButtonBackground{held}"], card.Resources[$"ButtonBorderBrush{held}"], card.Resources[$"ButtonForeground{held}"]) =
                (isChosen ? ChosenGround : UnderMouse, isChosen ? Blue : EdgeUnderMouse, UiKit.White);
        AutomationProperties.SetItemStatus(card, isChosen ? "Selected" : string.Empty);
    }

    /// <summary>The way to what is rarely needed, with what is in there.</summary>
    public static Button Advanced(string what, Action open)
    {
        var sign = Chevron(UiKit.Faint);
        DockPanel.SetDock(sign, Dock.Right);
        var card = Pressable(new DockPanel { Children = { sign, new CardWords(new CardText(string.Empty, SettingsText.AdvancedTitle, what)) } }, open);
        (card.Name, card.Margin) = ("AdvancedCard", new Thickness(0, 4, 0, 0));
        AutomationProperties.SetName(card, $"{SettingsText.AdvancedTitle}. {what}");
        return card;
    }

    public static Path Chevron(IBrush color, double size = 1) => new()
    {
        Data = UiKit.Geo("M 0,0 L 4.5,4.5 L 0,9"), Stroke = color, StrokeThickness = 1.7, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        Width = 6 * size, Height = 10 * size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    /// <summary>A small round label, such as "Works".</summary>
    public static Border Badge(string text, IBrush? color = null)
    {
        var tint = (color ?? Green) as ISolidColorBrush;
        return new Border
        {
            Background = new SolidColorBrush(tint!.Color, 0.16), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = UiKit.Text(text, 10.5, tint, FontWeight.Bold)
        };
    }

    /// <summary>A name with a cross to take it away.</summary>
    public static Border Chip(string text, Action remove)
    {
        var close = Cross($"Remove {text}", remove, CardKit.Link);
        var name = UiKit.Text(text, 11.5, CardKit.Link, FontWeight.SemiBold);
        name.MaxWidth = 150;
        return new Border
        {
            Background = UiKit.Hex("#1F5BC7FF"), CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 2, 3, 2), Margin = new Thickness(0, 0, 5, 5),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { name, close } }
        };
    }

    /// <summary>A small button with only a cross.</summary>
    public static Button Cross(string name, Action act, IBrush color)
    {
        var button = UiKit.Button(string.Empty, act, tip: name);
        button.Content = new Path { Data = UiKit.Geo("M 0,0 L 7,7 M 7,0 L 0,7"), Stroke = color, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round };
        (button.Padding, button.Background, button.CornerRadius, button.MinHeight) = (new Thickness(5), UiKit.Transparent, new CornerRadius(9), 0);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>A button that asks for a few words in a small window at its side.</summary>
    /// <param name="add">Gets what was typed. True closes the window.</param>
    public static T Asks<T>(T button, string hint, string word, Func<string, bool> add) where T : Button
    {
        var field = new TextBox { Name = "AskedFor", Watermark = hint, Width = 210, FontSize = 12 };
        AutomationProperties.SetName(field, hint);
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Done()
        {
            string text = (field.Text ?? string.Empty).Trim();
            if (text.Length == 0) return;
            field.Text = string.Empty;
            if (add(text)) flyout.Hide();
            else field.Focus();
        }
        field.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Done();
        };
        flyout.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { field, UiKit.Button(word, Done, primary: true) } };
        flyout.Opened += (_, _) => field.Focus();
        flyout.Closed += (_, _) => field.Text = string.Empty;
        button.Flyout = flyout;
        return button;
    }
}

/// <summary>The name on a card and the line below it, which can change.</summary>
internal sealed class CardWords : StackPanel
{
    private readonly TextBlock _title, _detail;

    public CardWords(CardText text, IBrush? badge = null)
    {
        Spacing = 2;
        _title = UiKit.Words(text.Title, 13.5, UiKit.White, FontWeight.SemiBold);
        _detail = UiKit.Words(string.Empty, 12, UiKit.Muted, wrap: true);
        Children.Add(text.Badge is null ? _title : Beside(_title, CardKit.Badge(text.Badge, badge)));
        Children.Add(_detail);
        Say(text.Detail, text.IsProblem);
    }

    /// <summary>The badge goes below the name where both don't fit beside each other, as with a wide system font.</summary>
    private static WrapPanel Beside(Control name, Control badge)
    {
        name.Margin = new Thickness(0, 0, 6, 0);
        return new WrapPanel { Children = { name, badge } };
    }

    public void Say(string detail, bool isProblem = false)
    {
        (_detail.Text, _detail.IsVisible) = (detail, detail.Length > 0);
        _detail.Foreground = isProblem ? UiKit.Amber : UiKit.Muted;
    }

    public void Say(CardText text)
    {
        _title.Text = text.Title;
        Say(text.Detail, text.IsProblem);
    }

    /// <summary>In blue: what a click does.</summary>
    public void Offer(string detail)
    {
        Say(detail);
        _detail.Foreground = CardKit.Link;
    }
}

/// <summary>One of a few to choose from: a dot at the top right and a blue edge when it is the one in use.</summary>
internal sealed class PickCard : Button
{
    private readonly Border _dot = new() { Width = 17, Height = 17, CornerRadius = new CornerRadius(8.5) };
    protected override Type StyleKeyOverride => typeof(Button);

    public PickCard(string id, string title, string? badge, string detail, Control picture, bool isChosen, Action choose)
    {
        (Name, Tag) = ("PickCard", id);
        Content = new StackPanel { Spacing = 9, Children = { CardKit.Top(picture, _dot), new CardWords(new CardText(string.Empty, title, detail, badge)) } };
        CornerRadius = new CornerRadius(CardKit.Radius);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        (HorizontalContentAlignment, VerticalContentAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Top);
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, string.Join(". ", new[] { title, badge, detail.TrimEnd('.') }.Where(static part => part is not null)));
        Click += (_, _) => choose();
        IsChosen = isChosen;
    }

    public bool IsChosen
    {
        get => _dot.BorderThickness.Left > 2;
        set
        {
            CardKit.Choose(this, value);
            _dot.BorderThickness = new Thickness(value ? 5.5 : 1.5);
            (_dot.BorderBrush, _dot.Background) = (value ? CardKit.Blue : UiKit.Hex("#38FFFFFF"), value ? UiKit.White : UiKit.Transparent);
        }
    }
}

/// <summary>How much of something is used. Near its end it turns orange.</summary>
internal sealed class ShareBar : Border
{
    private readonly Border _used = new() { CornerRadius = new CornerRadius(3.5), Height = 7, HorizontalAlignment = HorizontalAlignment.Left };
    private double _part;

    public ShareBar()
    {
        (Background, CornerRadius, Height, Child, Margin) = (CardKit.Rest, new CornerRadius(3.5), 7, _used, new Thickness(0, 2, 0, 0));
        SizeChanged += (_, _) => Show(_part);
    }

    public void Show(double part)
    {
        _part = part;
        _used.Background = part < SettingsCards.NearLimit ? CardKit.Green : UiKit.Amber;
        _used.Width = part == 0 ? 0 : Math.Max(7, Bounds.Width * part);
    }
}

/// <summary>Cards beside each other, those of one row equally high.</summary>
/// <param name="narrowest">No card gets narrower than this. There are fewer beside each other then.</param>
internal sealed class CardGrid(double narrowest = SettingsCards.Usual) : Panel
{
    private readonly List<double> _rows = [];

    private Control[] Shown => [.. Children.Where(static card => card.IsVisible)];

    private static double Wide(int columns, double width) => (width - SettingsCards.Gap * (columns - 1)) / columns;

    protected override Size MeasureOverride(Size room)
    {
        var cards = Shown;
        _rows.Clear();
        if (cards.Length == 0) return default;
        int columns = SettingsCards.Columns(cards.Length, room.Width, narrowest);
        double wide = double.IsFinite(room.Width) ? Wide(columns, room.Width) : narrowest;
        for (int i = 0; i < cards.Length; i++)
        {
            cards[i].Measure(new Size(wide, double.PositiveInfinity));
            if (i % columns == 0) _rows.Add(0);
            _rows[^1] = Math.Max(_rows[^1], cards[i].DesiredSize.Height);
        }
        return new Size(wide * columns + SettingsCards.Gap * (columns - 1), _rows.Sum() + SettingsCards.Gap * (_rows.Count - 1));
    }

    protected override Size ArrangeOverride(Size room)
    {
        var cards = Shown;
        if (cards.Length == 0) return room;
        int columns = SettingsCards.Columns(cards.Length, room.Width, narrowest);
        double wide = Wide(columns, room.Width), y = 0;
        for (int i = 0; i < cards.Length; i++)
        {
            int row = i / columns;
            double high = row < _rows.Count ? _rows[row] : cards[i].DesiredSize.Height;
            cards[i].Arrange(new Rect(i % columns * (wide + SettingsCards.Gap), y, wide, high));
            if (i % columns == columns - 1) y += high + SettingsCards.Gap;
        }
        return room;
    }
}
