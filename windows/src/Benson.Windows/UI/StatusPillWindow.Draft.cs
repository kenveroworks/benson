using Benson.Core.Models;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfInterop = System.Windows.Interop;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>The user changes a message on its card: they click into its text.</summary>
public sealed partial class StatusPillWindow
{
    private const double MessageHeight = 168;
    private MessageEditor _editor = null!;
    private readonly WpfShapes.Path _pencil = MessageEditor.Pencil();
    private bool _wasDraftOpen;

    private bool IsChangingMessage => _appState.Draft.IsOpen;

    private void BuildMessageEditor(WpfControls.UIElementCollection cardParts)
    {
        _editor = new MessageEditor(_appState.Draft, MessageHeight, AllowIfReady);
        cardParts.Insert(cardParts.IndexOf(_confirmDetailBox) + 1, _editor);
        var scroll = _confirmDetailBox.Child;
        _confirmDetailBox.Child = null;
        var layers = new WpfControls.Grid();
        layers.Children.Add(scroll);
        layers.Children.Add(_pencil);
        _confirmDetailBox.Child = layers;
        _confirmDetailBox.BorderThickness = new Wpf.Thickness(1);
        void Hover(bool isOver)
        {
            bool shows = isOver && _pencil.Visibility == Wpf.Visibility.Visible;
            _confirmDetailBox.BorderBrush = shows ? WpfHelpers.HexBrush("#47FFFFFF") : WpfHelpers.TransparentBrush;
            _pencil.Opacity = shows ? 0.95 : 0.45;
        }
        Hover(false);
        _confirmDetailBox.MouseEnter += (_, _) => Hover(true);
        _confirmDetailBox.MouseLeave += (_, _) => Hover(false);
        _confirmDetailBox.MouseLeftButtonUp += (_, _) => ChangeMessage();
        _appState.Draft.Changed += OnDraftChanged;
    }

    /// <summary>The text of a message, or the field for it, with the buttons that go with it.</summary>
    private void SyncMessageEditor(PendingConfirmation pending, string deny)
    {
        bool isMessage = pending.IsMessage, isOpen = isMessage && IsChangingMessage;
        _pencil.Visibility = isMessage ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _confirmDetail.Margin = new Wpf.Thickness(12, 10, isMessage ? 29 : 12, 10);
        _confirmDetailBox.Cursor = isMessage ? WpfInput.Cursors.IBeam : null;
        _confirmDetailBox.ToolTip = isMessage ? "Click to change it" : null;
        _editor.Sync();
        if (isOpen)
        {
            _confirmDetailBox.Visibility = Wpf.Visibility.Collapsed;
            _dontAskAgain.Visibility = Wpf.Visibility.Collapsed;
            _confirmVoiceHint.Text = MessageEditor.Hint;
        }
        else if (pending.SendsTo is not null) _dontAskAgain.Visibility = Wpf.Visibility.Visible;
        _confirmDeny.Content = isOpen ? MessageEditor.Leave : deny;
        _confirmAllow.Opacity = isOpen && string.IsNullOrWhiteSpace(_appState.Draft.Words) ? 0.6 : 1;
    }

    private void DenyOrLeave()
    {
        if (IsChangingMessage) _appState.Draft.Words = null;
        else _onResolveConfirmation(false);
    }

    private void ChangeMessage()
    {
        if (IsChangingMessage || !CanAcceptConfirmationApproval() || _appState.PendingConfirmation is not { IsMessage: true } card) return;
        var before = _previousHwnd;
        if (_isTypingMode)
        {
            ExitTypingMode(restoreFocus: false);
            _previousHwnd = before;
        }
        else _toDo?.StopWriting();
        _appState.Draft.Words = card.CommandPreview;
        TakeKeys(true, _editor.TakeKeyboard);
    }

    /// <summary>Opened, changed or closed, by whatever closed it. After the end the app with the message has the keyboard again.</summary>
    private void OnDraftChanged() => RunOnUi(() =>
    {
        bool isOpen = IsChangingMessage, was = _wasDraftOpen;
        _wasDraftOpen = isOpen;
        SyncOnUiThread();
        if (was && !isOpen) TakeKeys(false, null);
    });
}
