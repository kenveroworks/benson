using Benson.Core.State;
using Wpf = System.Windows;
using WpfAnimation = System.Windows.Media.Animation;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfDocuments = System.Windows.Documents;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>
/// What the pages of Settings are made of: cards with an icon, a name, one short line and one control. What is rarely needed
/// stands behind the Advanced card, as rows. The words are in <see cref="SettingsCards"/>.
/// </summary>
internal static class CardKit
{
    public static readonly WpfMedia.SolidColorBrush Ground = WpfHelpers.HexBrush("#0EFFFFFF"), UnderMouse = WpfHelpers.HexBrush("#16FFFFFF"), Edge = WpfHelpers.HexBrush("#1FFFFFFF"), EdgeUnderMouse = WpfHelpers.HexBrush("#33FFFFFF");
    public static readonly WpfMedia.SolidColorBrush Blue = WpfHelpers.HexBrush("#FF3B82F6"), ChosenGround = WpfHelpers.HexBrush("#293B82F6"), Green = WpfHelpers.HexBrush("#FF34C95C"), Coral = WpfHelpers.HexBrush("#FFF0654F"), Rest = WpfHelpers.HexBrush("#1AFFFFFF");
    /// <summary>The ground of the whole window.</summary>
    public static readonly WpfMedia.SolidColorBrush Window = WpfHelpers.HexBrush("#FF16171B");
    public const double Radius = 12, Room = 12, IconSize = 36;

    public static Wpf.Visibility Shown(bool isShown) => isShown ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

    /// <summary>What stands on a page, one below the other.</summary>
    public static SpacedRows Stack(params Wpf.UIElement?[] parts) => Stack(SettingsCards.Gap, parts);

    public static SpacedRows Stack(double gap, params Wpf.UIElement?[] parts)
    {
        var stack = new SpacedRows(gap);
        foreach (var part in parts)
            if (part is not null) stack.Children.Add(part);
        return stack;
    }

    /// <summary>Things beside each other. One that is hidden takes no room.</summary>
    public static WpfControls.StackPanel Line(double gap, params Wpf.FrameworkElement[] parts)
    {
        var line = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        foreach (var part in parts)
        {
            if (line.Children.Count > 0) part.Margin = new Wpf.Thickness(gap, 0, 0, 0);
            line.Children.Add(part);
        }
        return line;
    }

    /// <summary>A picture, words that take the room there is, and what can be done at the right of them.</summary>
    public static WpfControls.Grid Across(double gap, params Wpf.FrameworkElement[] parts)
    {
        var row = new WpfControls.Grid();
        foreach (var part in parts)
        {
            int column = row.ColumnDefinitions.Count;
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = column == 1 ? new Wpf.GridLength(1, Wpf.GridUnitType.Star) : Wpf.GridLength.Auto });
            if (column > 0) part.Margin = new Wpf.Thickness(gap, 0, 0, 0);
            part.VerticalAlignment = Wpf.VerticalAlignment.Center;
            WpfControls.Grid.SetColumn(part, column);
            row.Children.Add(part);
        }
        return row;
    }

    /// <summary>Words that can be selected.</summary>
    public static SettingWords Words(string text, double size, WpfMedia.Brush ink, Wpf.FontWeight? weight = null, bool wrap = false) => new()
    {
        Text = text, FontSize = size, Foreground = ink, FontWeight = weight ?? Wpf.FontWeights.Normal,
        TextWrapping = wrap ? Wpf.TextWrapping.Wrap : Wpf.TextWrapping.NoWrap, TextTrimming = wrap ? Wpf.TextTrimming.None : Wpf.TextTrimming.CharacterEllipsis
    };

    /// <summary>Words in a picture or on a button.</summary>
    public static WpfControls.TextBlock Text(string text, double size, WpfMedia.Brush ink, Wpf.FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = ink, FontWeight = weight ?? Wpf.FontWeights.Normal, TextTrimming = Wpf.TextTrimming.CharacterEllipsis, VerticalAlignment = Wpf.VerticalAlignment.Center
    };

    /// <summary>Small grey words over a group of cards.</summary>
    public static SettingWords Heading(string text)
    {
        var line = Words(text, 12.5, WpfHelpers.TextSecondaryBrush, Wpf.FontWeights.SemiBold);
        line.Margin = new Wpf.Thickness(0, 8, 0, -2);
        WpfAutomation.AutomationProperties.SetHeadingLevel(line, WpfAutomation.AutomationHeadingLevel.Level2);
        return line;
    }

    /// <summary>A grey line of its own between the cards.</summary>
    public static SettingWords Note(string? text)
    {
        var line = Words(string.Empty, 12, WpfHelpers.TextSecondaryBrush, wrap: true);
        Say(line, text);
        return line;
    }

    /// <summary>Without words the line is gone.</summary>
    public static void Say(WpfControls.TextBlock line, string? text) => (line.Text, line.Visibility) = (text ?? string.Empty, Shown(!string.IsNullOrEmpty(text)));

    public static WpfControls.Border Card(Wpf.UIElement content, double room = Room) => new()
    {
        Background = Ground, BorderBrush = Edge, BorderThickness = new Wpf.Thickness(1), CornerRadius = new Wpf.CornerRadius(Radius), Padding = new Wpf.Thickness(room), Child = content, SnapsToDevicePixels = true
    };

    /// <summary>An icon, a name, one short line, and the control at the top right. <paramref name="more"/> stands below the words.</summary>
    public static WpfControls.Border Card(CardText text, Wpf.FrameworkElement? control = null, params Wpf.UIElement[] more) => Card(new CardWords(text), text.Icon, control, more);

    public static WpfControls.Border Card(CardWords words, string icon, Wpf.FrameworkElement? control = null, params Wpf.UIElement[] more) =>
        Card(Stack(9, [Top(new SettingsIcon(icon, IconSize), control), words, .. more]));

    /// <summary>The picture at the left, and what can be done at the right of it.</summary>
    /// <summary>A number a card is about: what counts stands large, and its unit small beside it.</summary>
    public static SettingWords Figure() => Words(string.Empty, 28, WpfHelpers.WhiteBrush, Wpf.FontWeights.Bold);

    public static void Tell(WpfControls.TextBlock figure, IEnumerable<(string Text, bool IsLarge)> parts)
    {
        figure.Inlines.Clear();
        foreach (var (text, isLarge) in parts)
            figure.Inlines.Add(isLarge ? new WpfDocuments.Run(text) : new WpfDocuments.Run(text) { FontSize = 16, FontWeight = Wpf.FontWeights.SemiBold, Foreground = WpfHelpers.TextSecondaryBrush });
    }

    public static WpfControls.Grid Top(Wpf.FrameworkElement picture, Wpf.FrameworkElement? control)
    {
        var top = new WpfControls.Grid { Children = { picture } };
        (picture.HorizontalAlignment, picture.VerticalAlignment) = (Wpf.HorizontalAlignment.Left, Wpf.VerticalAlignment.Top);
        if (control is null) return top;
        top.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        top.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        (control.HorizontalAlignment, control.VerticalAlignment, control.Margin) = (Wpf.HorizontalAlignment.Right, Wpf.VerticalAlignment.Top, new Wpf.Thickness(8, 0, 0, 0));
        WpfControls.Grid.SetColumn(control, 1);
        top.Children.Add(control);
        return top;
    }

    /// <summary>As wide as its card.</summary>
    public static WpfControls.ComboBox Wide(WpfControls.ComboBox choice)
    {
        (choice.Width, choice.HorizontalAlignment) = (double.NaN, Wpf.HorizontalAlignment.Stretch);
        return choice;
    }

    /// <summary>The way to what is rarely needed, with what is in there.</summary>
    public static CardButton Advanced(string what, Action open)
    {
        var sign = Chevron(WpfHelpers.TextMutedBrush);
        WpfControls.DockPanel.SetDock(sign, WpfControls.Dock.Right);
        var row = new WpfControls.DockPanel { Children = { sign, new CardWords(new CardText(string.Empty, SettingsText.AdvancedTitle, what)) } };
        var card = new CardButton(row, open) { Margin = new Wpf.Thickness(0, 4, 0, 0) };
        WpfAutomation.AutomationProperties.SetName(card, $"{SettingsText.AdvancedTitle}. {what}");
        return card;
    }

    public static WpfShapes.Path Chevron(WpfMedia.Brush color, double size = 1)
    {
        var sign = Drawing("M 0,0 L 4.5,4.5 L 0,9", color, 1.7);
        (sign.Width, sign.Height, sign.Stretch) = (6 * size, 10 * size, WpfMedia.Stretch.Uniform);
        return sign;
    }

    /// <summary>Lines with round ends, or a filled shape when it has no width.</summary>
    public static WpfShapes.Path Drawing(string path, WpfMedia.Brush color, double width = 0)
    {
        var shape = new WpfShapes.Path { Data = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(path)), IsHitTestVisible = false, VerticalAlignment = Wpf.VerticalAlignment.Center };
        if (width == 0) shape.Fill = color;
        else (shape.Stroke, shape.StrokeThickness, shape.StrokeStartLineCap, shape.StrokeEndLineCap, shape.StrokeLineJoin) = (color, width, WpfMedia.PenLineCap.Round, WpfMedia.PenLineCap.Round, WpfMedia.PenLineJoin.Round);
        return shape;
    }

    /// <summary>A small round label, such as "Works".</summary>
    public static WpfControls.Border Badge(string text, WpfMedia.SolidColorBrush? color = null)
    {
        var tint = color ?? Green;
        return new WpfControls.Border
        {
            Background = WpfHelpers.BrushOf(tint.Color, 0.16), CornerRadius = new Wpf.CornerRadius(9), Padding = new Wpf.Thickness(7, 2, 7, 2), VerticalAlignment = Wpf.VerticalAlignment.Center,
            Child = Text(text, 10.5, tint, Wpf.FontWeights.Bold)
        };
    }

    /// <summary>A name with a cross to take it away.</summary>
    public static WpfControls.Border Chip(string text, Action remove)
    {
        var name = Text(text, 11.5, WpfHelpers.AccentBlueBrush, Wpf.FontWeights.SemiBold);
        name.MaxWidth = 150;
        return new WpfControls.Border
        {
            Background = WpfHelpers.HexBrush("#1F5BC7FF"), CornerRadius = new Wpf.CornerRadius(11), Padding = new Wpf.Thickness(10, 2, 3, 2), Margin = new Wpf.Thickness(0, 0, 5, 5),
            Child = Line(2, name, Cross($"Remove {text}", remove, WpfHelpers.AccentBlueBrush))
        };
    }

    /// <summary>A small button with only a cross.</summary>
    public static WpfControls.Button Cross(string name, Action act, WpfMedia.Brush color) => WpfHelpers.MakeModernButton(
        Drawing("M 0,0 L 7,7 M 7,0 L 0,7", color, 1.5), act, cornerRadius: 9, padding: new Wpf.Thickness(5), background: WpfHelpers.TransparentBrush, borderBrush: WpfHelpers.TransparentBrush, toolTip: name);

    /// <summary>The shadow is of a shape behind it, because words inside something with a shadow get blurred.</summary>
    public static WpfControls.Border ShadowOf(WpfMedia.Brush ground, double corner, double blur, double depth, double strength) => new()
    {
        Background = ground, CornerRadius = new Wpf.CornerRadius(corner), Effect = WpfHelpers.MakeShadow(blur, depth, strength), IsHitTestVisible = false
    };

    /// <summary>Goes there in a moment, or at once where the user has animations switched off.</summary>
    public static void Glide(WpfAnimation.IAnimatable what, Wpf.DependencyProperty where, double to, double seconds) =>
        what.BeginAnimation(where, new WpfAnimation.DoubleAnimation(to, TimeSpan.FromSeconds(Wpf.SystemParameters.ClientAreaAnimation ? seconds : 0)));
}

/// <summary>The name on a card and the line below it, which can change.</summary>
internal sealed class CardWords : WpfControls.StackPanel
{
    private readonly SettingWords _title, _detail;

    public CardWords(CardText text, WpfMedia.SolidColorBrush? badge = null)
    {
        _title = CardKit.Words(text.Title, 13.5, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);
        _detail = CardKit.Words(string.Empty, 12, WpfHelpers.TextSecondaryBrush, wrap: true);
        _detail.Margin = new Wpf.Thickness(0, 2, 0, 0);
        Children.Add(text.Badge is null ? _title : Beside(_title, CardKit.Badge(text.Badge, badge)));
        Children.Add(_detail);
        Say(text.Detail, text.IsProblem);
    }

    /// <summary>The badge goes below the name where both don't fit beside each other, as with large text in Windows.</summary>
    private static WpfControls.WrapPanel Beside(Wpf.FrameworkElement name, Wpf.FrameworkElement badge)
    {
        name.Margin = new Wpf.Thickness(0, 0, 6, 0);
        return new WpfControls.WrapPanel { Children = { name, badge } };
    }

    public void Say(string detail, bool isProblem = false)
    {
        CardKit.Say(_detail, detail);
        _detail.Foreground = isProblem ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextSecondaryBrush;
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
        _detail.Foreground = WpfHelpers.AccentBlueBrush;
    }
}

/// <summary>A card that is a button as a whole. The one in use has a blue edge.</summary>
internal class CardButton : WpfControls.Button
{
    private readonly double _space;
    private readonly bool _isFeature;
    private bool _isChosen, _isPointedAt;

    /// <param name="isFeature">Its content reaches to the edge, which gets blue under the mouse.</param>
    public CardButton(Wpf.UIElement content, Action act, bool isFeature = false)
    {
        (_isFeature, _space) = (isFeature, isFeature ? 0.4 : CardKit.Room);
        var inside = new Wpf.FrameworkElementFactory(typeof(WpfControls.ContentPresenter));
        inside.SetValue(HorizontalAlignmentProperty, Wpf.HorizontalAlignment.Stretch);
        inside.SetValue(VerticalAlignmentProperty, Wpf.VerticalAlignment.Top);
        inside.SetValue(WpfControls.ContentPresenter.RecognizesAccessKeyProperty, false);
        var card = new Wpf.FrameworkElementFactory(typeof(WpfControls.Border));
        card.SetValue(WpfControls.Border.CornerRadiusProperty, new Wpf.CornerRadius(CardKit.Radius));
        card.SetValue(WpfControls.Border.BackgroundProperty, new Wpf.TemplateBindingExtension(BackgroundProperty));
        card.SetValue(WpfControls.Border.BorderBrushProperty, new Wpf.TemplateBindingExtension(BorderBrushProperty));
        card.SetValue(WpfControls.Border.BorderThicknessProperty, new Wpf.TemplateBindingExtension(BorderThicknessProperty));
        card.SetValue(WpfControls.Border.PaddingProperty, new Wpf.TemplateBindingExtension(PaddingProperty));
        card.AppendChild(inside);
        Template = new WpfControls.ControlTemplate(typeof(WpfControls.Button)) { VisualTree = card };
        (Content, Cursor, Foreground, SnapsToDevicePixels) = (content, WpfInput.Cursors.Hand, WpfHelpers.WhiteBrush, true);
        Click += (_, _) => act();
        Look();
    }

    public virtual bool IsChosen
    {
        get => _isChosen;
        set
        {
            _isChosen = value;
            WpfAutomation.AutomationProperties.SetItemStatus(this, value ? "Selected" : string.Empty);
            Look();
        }
    }

    /// <summary>The mouse is on it, or on what lies over it.</summary>
    public bool IsPointedAt { get => _isPointedAt; set { _isPointedAt = value; Look(); } }

    protected override void OnMouseEnter(WpfInput.MouseEventArgs e) { base.OnMouseEnter(e); Look(); }
    protected override void OnMouseLeave(WpfInput.MouseEventArgs e) { base.OnMouseLeave(e); Look(); }

    private void Look()
    {
        bool isPointedAt = IsMouseOver || _isPointedAt;
        double edge = _isChosen ? 2 : _isFeature && isPointedAt ? 1.4 : 1;
        (BorderThickness, Padding) = (new Wpf.Thickness(edge), new Wpf.Thickness(_space + 1 - edge));
        Background = _isChosen ? CardKit.ChosenGround : isPointedAt ? CardKit.UnderMouse : CardKit.Ground;
        BorderBrush = _isChosen || _isFeature && isPointedAt ? CardKit.Blue : isPointedAt ? CardKit.EdgeUnderMouse : CardKit.Edge;
    }
}

/// <summary>A card that comes up a little under the mouse. What sees the mouse stays where it is.</summary>
internal sealed class LiftedCard : WpfControls.Grid
{
    public LiftedCard(CardButton card)
    {
        Background = WpfHelpers.TransparentBrush;
        var shadow = CardKit.ShadowOf(CardKit.Window, CardKit.Radius, blur: 14, depth: 4, strength: 0.4);
        shadow.Opacity = 0;
        var lift = new WpfMedia.TranslateTransform();
        Children.Add(new WpfControls.Grid { RenderTransform = lift, Children = { shadow, card } });
        void Point(bool isPointedAt)
        {
            card.IsPointedAt = isPointedAt;
            CardKit.Glide(lift, WpfMedia.TranslateTransform.YProperty, isPointedAt ? -2 : 0, 0.14);
            CardKit.Glide(shadow, OpacityProperty, isPointedAt ? 1 : 0, 0.14);
        }
        MouseEnter += (_, _) => Point(true);
        MouseLeave += (_, _) => Point(false);
    }
}

/// <summary>One of a few to choose from: a dot at the top right and a blue edge when it is the one in use.</summary>
internal sealed class PickCard : CardButton
{
    private readonly WpfControls.Border _dot;

    public PickCard(string title, string? badge, string detail, Wpf.FrameworkElement picture, bool isChosen, Action choose) : base(new SpacedRows(9), choose)
    {
        _dot = new WpfControls.Border { Width = 17, Height = 17, CornerRadius = new Wpf.CornerRadius(8.5) };
        var rows = (SpacedRows)Content;
        rows.Children.Add(CardKit.Top(picture, _dot));
        rows.Children.Add(new CardWords(new CardText(string.Empty, title, detail, badge)));
        WpfAutomation.AutomationProperties.SetName(this, string.Join(". ", new[] { title, badge, detail.TrimEnd('.') }.Where(static part => part is not null)));
        IsChosen = isChosen;
    }

    public override bool IsChosen
    {
        get => base.IsChosen;
        set
        {
            base.IsChosen = value;
            _dot.BorderThickness = new Wpf.Thickness(value ? 5.5 : 1.5);
            (_dot.BorderBrush, _dot.Background) = value ? (CardKit.Blue, WpfHelpers.WhiteBrush) : (WpfHelpers.HexBrush("#38FFFFFF"), WpfHelpers.TransparentBrush);
        }
    }
}

/// <summary>Cards beside each other, those of one row equally high.</summary>
/// <param name="narrowest">No card gets narrower than this. There are fewer beside each other then.</param>
internal sealed class CardGrid(double narrowest = SettingsCards.Usual) : WpfControls.Panel
{
    private readonly List<double> _rows = [];

    private Wpf.UIElement[] Shown => [.. InternalChildren.Cast<Wpf.UIElement>().Where(static card => card.Visibility != Wpf.Visibility.Collapsed)];

    private static double Wide(int columns, double width) => Math.Max(0, (width - SettingsCards.Gap * (columns - 1)) / columns);

    protected override Wpf.Size MeasureOverride(Wpf.Size room)
    {
        var cards = Shown;
        _rows.Clear();
        if (cards.Length == 0) return default;
        int columns = SettingsCards.Columns(cards.Length, room.Width, narrowest);
        double wide = double.IsFinite(room.Width) ? Wide(columns, room.Width) : narrowest;
        for (int i = 0; i < cards.Length; i++)
        {
            cards[i].Measure(new Wpf.Size(wide, double.PositiveInfinity));
            if (i % columns == 0) _rows.Add(0);
            _rows[^1] = Math.Max(_rows[^1], cards[i].DesiredSize.Height);
        }
        return new Wpf.Size(wide * columns + SettingsCards.Gap * (columns - 1), _rows.Sum() + SettingsCards.Gap * (_rows.Count - 1));
    }

    protected override Wpf.Size ArrangeOverride(Wpf.Size room)
    {
        var cards = Shown;
        if (cards.Length == 0) return room;
        int columns = SettingsCards.Columns(cards.Length, room.Width, narrowest);
        double wide = Wide(columns, room.Width), y = 0;
        for (int i = 0; i < cards.Length; i++)
        {
            double high = i / columns < _rows.Count ? _rows[i / columns] : cards[i].DesiredSize.Height;
            cards[i].Arrange(new Wpf.Rect(i % columns * (wide + SettingsCards.Gap), y, wide, high));
            if (i % columns == columns - 1) y += high + SettingsCards.Gap;
        }
        return room;
    }
}

/// <summary>How much of something is used. Near its end it turns orange.</summary>
internal sealed class ShareBar : WpfControls.Border
{
    private readonly WpfControls.Border _used = new() { CornerRadius = new Wpf.CornerRadius(3.5), Height = 7, HorizontalAlignment = Wpf.HorizontalAlignment.Left };
    private double _part;

    public ShareBar()
    {
        (Background, CornerRadius, Height, Child, Margin) = (CardKit.Rest, new Wpf.CornerRadius(3.5), 7, _used, new Wpf.Thickness(0, 2, 0, 0));
        SizeChanged += (_, _) => Show(_part);
    }

    public void Show(double part)
    {
        _part = part;
        _used.Background = part < SettingsCards.NearLimit ? CardKit.Green : WpfHelpers.AccentAmberBrush;
        _used.Width = part == 0 ? 0 : Math.Max(7, ActualWidth * part);
    }
}

/// <summary>Rows below each other with the same space between those that show.</summary>
internal sealed class SpacedRows(double gap = 10) : WpfControls.Panel
{
    protected override Wpf.Size MeasureOverride(Wpf.Size room)
    {
        double wide = 0, high = 0;
        foreach (Wpf.UIElement row in InternalChildren)
        {
            row.Measure(new Wpf.Size(room.Width, double.PositiveInfinity));
            wide = Math.Max(wide, row.DesiredSize.Width);
            // One that is there but has nothing in it takes no space either.
            if (row.DesiredSize.Height > 0) high += row.DesiredSize.Height + (high > 0 ? gap : 0);
        }
        return new Wpf.Size(wide, high);
    }

    protected override Wpf.Size ArrangeOverride(Wpf.Size room)
    {
        double y = 0;
        foreach (Wpf.UIElement row in InternalChildren)
        {
            double high = row.DesiredSize.Height;
            row.Arrange(new Wpf.Rect(0, y, room.Width, high));
            if (high > 0) y += high + gap;
        }
        return room;
    }
}

/// <summary>
/// A few words asked for right below a button. It lies over the page in the same window: one of its own would take the keyboard,
/// and Settings goes when something else has it.
/// </summary>
internal sealed class AskField : WpfControls.Canvas
{
    private readonly WpfControls.Grid _box;
    private readonly WpfControls.TextBox _field;
    private readonly WpfControls.TextBlock _hint;
    private readonly WpfControls.Button _add;
    private Func<string, bool>? _take;
    private Wpf.FrameworkElement? _asker;

    public AskField()
    {
        (var holder, _field, _hint) = WpfHelpers.MakeDarkTextBox(string.Empty, width: 210);
        _add = WpfHelpers.MakeModernButton(string.Empty, Done, cornerRadius: 6, padding: new Wpf.Thickness(12, 4, 12, 4), fontSize: 12, isPrimary: true);
        var ground = WpfHelpers.HexBrush("#FF2A2C33");
        _box = new WpfControls.Grid
        {
            Children =
            {
                CardKit.ShadowOf(ground, 10, blur: 18, depth: 4, strength: 0.5),
                new WpfControls.Border
                {
                    Background = ground, BorderBrush = WpfHelpers.BorderStrongBrush, BorderThickness = new Wpf.Thickness(1), CornerRadius = new Wpf.CornerRadius(10), Padding = new Wpf.Thickness(10),
                    Child = CardKit.Line(7, holder, _add)
                }
            }
        };
        Children.Add(_box);
        (Background, Visibility) = (WpfHelpers.TransparentBrush, Wpf.Visibility.Collapsed);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != this) return;
            e.Handled = true;
            Close();
        };
        MouseWheel += (_, _) => Close();
        _field.KeyDown += (_, e) =>
        {
            if (e.Key == WpfInput.Key.Enter) Done();
            else if (e.Key == WpfInput.Key.Escape) Close();
            else return;
            e.Handled = true;
        };
    }

    /// <param name="take">Gets what was typed. True closes the field, else it stays for the next one.</param>
    public void Open(Wpf.FrameworkElement asker, string hint, string word, Func<string, bool> take)
    {
        (_asker, _take, _hint.Text, _add.Content) = (asker, take, hint, word);
        _field.Text = string.Empty;
        WpfAutomation.AutomationProperties.SetName(_field, hint);
        Visibility = Wpf.Visibility.Visible;
        UpdateLayout();
        const double beside = 6, edge = 12;
        var corner = asker.TranslatePoint(new Wpf.Point(asker.ActualWidth, asker.ActualHeight), this);
        SetLeft(_box, Math.Max(edge, Math.Min(corner.X, ActualWidth - edge) - _box.ActualWidth));
        SetTop(_box, corner.Y + beside + _box.ActualHeight + edge <= ActualHeight ? corner.Y + beside : corner.Y - asker.ActualHeight - beside - _box.ActualHeight);
        _field.Focus();
    }

    public void Close()
    {
        if (Visibility != Wpf.Visibility.Visible) return;
        bool hadKeys = IsKeyboardFocusWithin;
        Visibility = Wpf.Visibility.Collapsed;
        _field.Text = string.Empty;
        if (hadKeys) _asker?.Focus();
        (_asker, _take) = (null, null);
    }

    private void Done()
    {
        string text = _field.Text.Trim();
        if (text.Length == 0 || _take is not { } take) return;
        _field.Text = string.Empty;
        if (take(text)) Close();
        else _field.Focus();
    }
}
