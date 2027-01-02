using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Models;

namespace Benson.Linux.UI;

/// <summary>The user changes a message on its card: they click into its text.</summary>
internal sealed partial class TopBarWindow
{
    private const double MessageHeight = 168;
    private MessageEditor _editor = null!;
    private readonly Avalonia.Controls.Shapes.Path _pencil = MessageEditor.Pencil();
    private bool _wasDraftOpen;

    private bool IsChangingMessage => _state.Draft.IsOpen;
    private bool IsConfirmReady => (DateTime.UtcNow - _confirmShownAt).TotalMilliseconds >= 300;

    /// <summary>The text of the card with the pencil over it, and the field that takes its place.</summary>
    private void BuildMessageEditor()
    {
        _editor = new MessageEditor(_state.Draft, MessageHeight, () => AllowIfReady());
        _confirmDetailBox.Child = new Panel { Children = { _confirmScroll, _pencil } };
        _confirmDetailBox.BorderThickness = new Thickness(1);
        void Hover(bool isOver)
        {
            bool shows = isOver && _pencil.IsVisible;
            _confirmDetailBox.BorderBrush = shows ? UiKit.Hex("#47FFFFFF") : Brushes.Transparent;
            _pencil.Opacity = shows ? 0.95 : 0.45;
        }
        Hover(false);
        _confirmDetailBox.PointerEntered += (_, _) => Hover(true);
        _confirmDetailBox.PointerExited += (_, _) => Hover(false);
        OnClick(_confirmDetailBox, ChangeMessage);
        _state.Draft.Changed += OnDraftChanged;
    }

    /// <summary>The text of a message, or the field for it, with the buttons that go with it.</summary>
    private void SyncMessageEditor(PendingConfirmation pending, string deny)
    {
        bool isMessage = pending.IsMessage, isOpen = isMessage && IsChangingMessage;
        _pencil.IsVisible = isMessage;
        _confirmDetail.Margin = new Thickness(12, 10, isMessage ? 29 : 12, 10);
        _confirmDetailBox.Cursor = isMessage ? new Cursor(StandardCursorType.Ibeam) : null;
        ToolTip.SetTip(_confirmDetailBox, isMessage ? "Click to change it" : null);
        _editor.Sync();
        if (isOpen)
        {
            _confirmDetailBox.IsVisible = false;
            _confirmHint.Text = MessageEditor.Hint;
        }
        _dontAskAgain.IsVisible = pending.SendsTo is not null && !isOpen;
        _confirmDeny.Content = isOpen ? MessageEditor.Leave : deny;
        _confirmAllow.Opacity = isOpen && string.IsNullOrWhiteSpace(_state.Draft.Words) ? 0.6 : 1;
    }

    private void DenyOrLeave()
    {
        if (IsChangingMessage) _state.Draft.Words = null;
        else _onResolveConfirmation(false);
    }

    internal void ChangeMessage()
    {
        if (IsChangingMessage || !IsConfirmReady || _state.PendingConfirmation is not { IsMessage: true } card) return;
        if (_typing)
        {
            _typing = false;
            _input.Text = string.Empty;
        }
        else _toDo?.StopWriting();
        _state.Draft.Words = card.CommandPreview;
        TakeKeys(true);
        _editor.TakeKeyboard();
    }

    /// <summary>Opened, changed or closed, by whatever closed it. After the end the app with the message has the keyboard again.</summary>
    private void OnDraftChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnDraftChanged);
            return;
        }
        if (_disposed) return;
        bool isOpen = IsChangingMessage, was = _wasDraftOpen;
        _wasDraftOpen = isOpen;
        SyncCore();
        if (was && !isOpen) TakeKeys(false);
    }
}
