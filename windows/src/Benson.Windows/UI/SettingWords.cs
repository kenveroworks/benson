using System.Reflection;
using System.Windows.Media;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfPrimitives = System.Windows.Controls.Primitives;

namespace Benson.Windows.UI;

/// <summary>
/// Words in Settings that can be selected and copied. On a button they stay plain, because selectable words would keep its click.
/// WPF has this for its own text viewers but does not offer it for a TextBlock, so the editor is asked for by name. Where that
/// fails the words are shown as before.
/// </summary>
internal sealed class SettingWords : WpfControls.TextBlock
{
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Type? Editor = typeof(WpfControls.TextBox).Assembly.GetType("System.Windows.Documents.TextEditor");
    private static readonly bool CanSelect = Register();
    private object? _editor;

    public SettingWords()
    {
        WpfInput.KeyboardNavigation.SetIsTabStop(this, false);
        FocusVisualStyle = null;
        Loaded += (_, _) => MakeSelectable();
    }

    private static bool Register()
    {
        try
        {
            var register = Editor?.GetMethod("RegisterCommandHandlers", Inside, [typeof(Type), typeof(bool), typeof(bool), typeof(bool)]);
            if (register is null) return false;
            register.Invoke(null, [typeof(SettingWords), true, true, true]);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
    }

    private void MakeSelectable()
    {
        if (!CanSelect || _editor is not null || IsOnButton()) return;
        try
        {
            object? words = typeof(WpfControls.TextBlock).GetProperty("TextContainer", Inside)?.GetValue(this);
            object? view = words?.GetType().GetInterface("System.Windows.Documents.ITextContainer")?.GetProperty("TextView")?.GetValue(words);
            if (words is null || view is null) return;
            object editor = Activator.CreateInstance(Editor!, Inside | BindingFlags.CreateInstance, null, [words, this, false], null)!;
            Editor!.GetProperty("IsReadOnly", Inside)!.SetValue(editor, true);
            Editor!.GetProperty("TextView", Inside)!.SetValue(editor, view);
            _editor = editor;
            Focusable = true;
            Cursor = WpfInput.Cursors.IBeam;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private bool IsOnButton()
    {
        for (Wpf.DependencyObject? above = this; above is not null; above = VisualTreeHelper.GetParent(above) ?? Wpf.LogicalTreeHelper.GetParent(above))
            if (above is WpfPrimitives.ButtonBase or WpfControls.ListBoxItem or WpfControls.ComboBox) return true;
        return false;
    }
}
