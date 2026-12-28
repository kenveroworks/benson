using Benson.Core.Security;
using Benson.Windows.UI.Liquid;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using Point = System.Windows.Point;

namespace Benson.Windows.UI;

public sealed partial class LiquidGlassCornerWindow
{
    // ───────────────────────────── Input box ─────────────────────────────

    private WpfControls.TextBox CreateInputBox()
    {
        var template = (WpfControls.ControlTemplate)Wpf.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='TextBox'>" +
            "<ScrollViewer x:Name='PART_ContentHost' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden' Background='Transparent'/>" +
            "</ControlTemplate>");

        var box = new WpfControls.TextBox
        {
            Template = template,
            Background = WpfHelpers.TransparentBrush,
            BorderThickness = new Wpf.Thickness(0),
            BorderBrush = WpfHelpers.TransparentBrush,
            Padding = new Wpf.Thickness(0),
            Margin = new Wpf.Thickness(0),
            Foreground = BrushOf(LiquidSpec.Text),
            CaretBrush = BrushOf(LiquidSpec.Caret),
            SelectionBrush = BrushOf(WithAlpha(LiquidSpec.White, 0.35)),
            FontFamily = WpfHelpers.UiFont,
            FontSize = LiquidSpec.InputFontSize,
            FontWeight = Wpf.FontWeights.Medium,
            AcceptsReturn = false,
            AcceptsTab = false,
            TextWrapping = Wpf.TextWrapping.NoWrap,
            VerticalContentAlignment = Wpf.VerticalAlignment.Center,
            HorizontalContentAlignment = Wpf.HorizontalAlignment.Left,
            VerticalAlignment = Wpf.VerticalAlignment.Top,
            HorizontalAlignment = Wpf.HorizontalAlignment.Left,
            FocusVisualStyle = null,
            IsUndoEnabled = true,
            IsInactiveSelectionHighlightEnabled = false,
            Visibility = Wpf.Visibility.Collapsed
        };
        box.TextChanged += OnInputTextChanged;
        box.PreviewKeyDown += OnInputPreviewKeyDown;
        box.PreviewMouseLeftButtonDown += OnInputPreviewMouseDown;
        box.GotKeyboardFocus += OnInputGotKeyboardFocus;
        return box;
    }

    private void OnInputTextChanged(object sender, WpfControls.TextChangedEventArgs e)
    {
        if (_disposed || _suppressTextChanged) return;
        if (_historyIndex is { } idx && idx >= 0 && idx < _cmdHistory.Count && _cmdHistory[idx] != _inputBox.Text)
            _historyIndex = null;
        InvalidateLayout();
        UpdateTargets();
    }

    private void OnInputPreviewMouseDown(object sender, WpfInput.MouseButtonEventArgs e)
    {
        if (_disposed) return;
        if (!_typingMode) EnterTypingMode();
    }

    private void OnInputGotKeyboardFocus(object sender, WpfInput.KeyboardFocusChangedEventArgs e)
    {
        if (_disposed) return;
        if (!_typingMode) EnterTypingMode();
    }

    private void OnInputPreviewKeyDown(object sender, WpfInput.KeyEventArgs e)
    {
        if (_disposed) return;
        switch (e.Key)
        {
            case WpfInput.Key.Enter:
                e.Handled = true;
                SubmitInput();
                break;
            case WpfInput.Key.Up:
                if (_cmdHistory.Count > 0)
                {
                    e.Handled = true;
                    NavigateHistoryUp();
                }
                break;
            case WpfInput.Key.Down:
                if (_historyIndex is not null)
                {
                    e.Handled = true;
                    NavigateHistoryDown();
                }
                break;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, WpfInput.KeyEventArgs e)
    {
        if (_disposed) return;
        if (e.Key == WpfInput.Key.Escape)
        {
            e.Handled = true;
            HandleEscape();
        }
    }

    private void HandleEscape()
    {
        if (_typingMode)
        {
            ExitTypingMode(restoreFocus: true);
            return;
        }
        if (_mode == LiquidUiMode.Capsule)
        {
            if (HasUrgentCapsuleContent(_snapshot)) return;
            _capsuleDismissed = true;
            _forceReadyPill = false;
            _userDismissed = true;
            InvalidateLayout();
            UpdateTargets();
            return;
        }
        if (_mode == LiquidUiMode.ReadyPill)
        {
            _userDismissed = true;
            _forceReadyPill = false;
            InvalidateLayout();
            UpdateTargets();
        }
    }

    private void SubmitInput()
    {
        if (_disposed) return;
        string text = (_inputBox.Text ?? string.Empty).Trim();
        if (text.Length == 0) return;

        PushHistory(text);
        _historyIndex = null;
        _historyDraft = string.Empty;
        _suppressTextChanged = true;
        try { _inputBox.Text = string.Empty; }
        finally { _suppressTextChanged = false; }

        _typingMode = false;
        _capsuleDismissed = false;
        _forceReadyPill = false;
        _userDismissed = false;
        double nowMs = _clock.Elapsed.TotalMilliseconds;
        _workingGraceUntilMs = nowMs + 900;
        _happyUntilMs = nowMs + 650;

        var prev = _previousHwnd;
        _previousHwnd = IntPtr.Zero;
        _suppressDeactivate = true;
        try
        {
            ReleaseTypingFocus();
        }
        finally
        {
            _suppressDeactivate = false;
        }
        if (prev != IntPtr.Zero) WpfHelpers.SetForegroundWindow(prev);

        _controller.SubmitCommand(text);
        InvalidateLayout();
        UpdateTargets();
    }

    private void PushHistory(string text)
    {
        if (text.Length == 0 || PrivacyRedactor.ContainsSecret(text)) return;
        if (_cmdHistory.Count == 0 || !string.Equals(_cmdHistory[^1], text, StringComparison.Ordinal))
        {
            _cmdHistory.Add(text);
            if (_cmdHistory.Count > MaxHistoryCount)
                _cmdHistory.RemoveRange(0, _cmdHistory.Count - MaxHistoryCount);
        }
    }

    private void NavigateHistoryUp()
    {
        if (_cmdHistory.Count == 0) return;
        if (_historyIndex is { } idx)
        {
            int next = Math.Max(0, idx - 1);
            _historyIndex = next;
            SetInputWithCaret(_cmdHistory[next]);
        }
        else
        {
            _historyDraft = _inputBox.Text;
            int last = _cmdHistory.Count - 1;
            _historyIndex = last;
            SetInputWithCaret(_cmdHistory[last]);
        }
    }

    private void NavigateHistoryDown()
    {
        if (_historyIndex is not { } idx) return;
        if (idx + 1 < _cmdHistory.Count)
        {
            int next = idx + 1;
            _historyIndex = next;
            SetInputWithCaret(_cmdHistory[next]);
        }
        else
        {
            _historyIndex = null;
            SetInputWithCaret(_historyDraft);
        }
    }

    private void SetInputWithCaret(string text)
    {
        _suppressTextChanged = true;
        try
        {
            _inputBox.Text = text;
            _inputBox.CaretIndex = text.Length;
        }
        finally
        {
            _suppressTextChanged = false;
        }
        InvalidateLayout();
        UpdateTargets();
    }

    // ───────────────────────────── Focus ─────────────────────────────

    private void FocusInputHard()
    {
        if (_disposed) return;
        var own = _hwnd;
        if (own != IntPtr.Zero)
        {
            var fg = WpfHelpers.GetForegroundWindow();
            uint fgThread = fg != IntPtr.Zero && fg != own ? GetWindowThreadProcessId(fg, out _) : 0;
            uint myThread = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != myThread && AttachThreadInput(myThread, fgThread, true);
            try
            {
                _ = BringWindowToTop(own);
                WpfHelpers.SetForegroundWindow(own);
                Activate();
            }
            finally
            {
                if (attached) _ = AttachThreadInput(myThread, fgThread, false);
            }
        }
        else
        {
            Activate();
        }
        _inputBox.Focus();
        WpfInput.Keyboard.Focus(_inputBox);
        _inputBox.CaretIndex = _inputBox.Text.Length;
    }

    private void ReleaseTypingFocus()
    {
        WpfInput.Keyboard.ClearFocus();
        WpfInput.FocusManager.SetFocusedElement(this, null);
        Focusable = false;
        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
    }

    // ───────────────────────────── Surface mouse ─────────────────────────────

    private void OnSurfaceMouseMove(object sender, WpfInput.MouseEventArgs e)
    {
        if (_disposed) return;
        var p = e.GetPosition(_surface);
        _mousePos = p;
        var layout = GetFrameLayout();
        string? hover = HitTestTarget(layout, p);
        if (hover != _hoverId)
        {
            _hoverId = hover;
            _surface.InvalidateVisual();
        }
        double cx = _center.X.Value;
        double cy = _center.Y.Value;
        double nx = Math.Clamp((p.X - cx) / 140.0, -1, 1);
        double ny = Math.Clamp((p.Y - cy) / 140.0, -1, 1);
        _animator.SetCursorBias(nx, ny);
    }

    private void OnSurfaceMouseLeave(object sender, WpfInput.MouseEventArgs e)
    {
        if (_disposed) return;
        if (_hoverId is not null)
        {
            _hoverId = null;
            _surface.InvalidateVisual();
        }
        _animator.SetCursorBias(0, 0);
    }

    private void OnSurfaceMouseLeftButtonDown(object sender, WpfInput.MouseButtonEventArgs e)
    {
        if (_disposed) return;
        var p = e.GetPosition(_surface);
        var layout = GetFrameLayout();
        string? target = HitTestTarget(layout, p);
        if (target is null) return;
        e.Handled = true;
        HandleTargetClick(target);
    }

    private void OnSurfaceMouseWheel(object sender, WpfInput.MouseWheelEventArgs e)
    {
        if (_disposed) return;
        var p = e.GetPosition(_surface);
        var layout = GetFrameLayout();
        if (layout.Mode != LiquidUiMode.Capsule || layout.Capsule is not { } cap) return;
        double delta = e.Delta / 120.0 * 36.0;
        bool changed = false;
        if (cap.Reply is { } reply && reply.MaxScroll > 0 && reply.ChatRect.Contains(p))
        {
            double next = Math.Clamp(_chatScrollOffset + delta, 0, reply.MaxScroll);
            if (Math.Abs(next - _chatScrollOffset) > 0.01)
            {
                _chatScrollOffset = next;
                changed = true;
            }
        }
        else if (cap.Confirm is { } confirm && confirm.DetailScrollable && confirm.DetailBox is { } box && box.Contains(p))
        {
            double max = Math.Max(0, confirm.DetailContentHeight - 110);
            double next = Math.Clamp(_detailScrollOffset + delta, 0, max);
            if (Math.Abs(next - _detailScrollOffset) > 0.01)
            {
                _detailScrollOffset = next;
                changed = true;
            }
        }
        if (changed)
        {
            e.Handled = true;
            InvalidateLayout();
            UpdateTargets();
        }
    }

    private string? HitTestTarget(FrameLayout layout, Point p)
    {
        if (!layout.HitRect.Contains(p)) return null;
        foreach (var b in layout.Buttons)
        {
            if (b.Rect.Contains(p)) return b.Id;
        }
        return layout.Mode switch
        {
            LiquidUiMode.Capsule => "capsule",
            LiquidUiMode.ReadyPill => "pill",
            LiquidUiMode.Orb => "orb",
            _ => null
        };
    }

    private void HandleTargetClick(string id)
    {
        switch (id)
        {
            case "voice":
                _controller.VoiceTap();
                break;
            case "newChat":
                _showFullChat = false;
                _chatScrollOffset = 0;
                _suppressTextChanged = true;
                try { _inputBox.Text = string.Empty; }
                finally { _suppressTextChanged = false; }
                _controller.NewSession();
                InvalidateLayout();
                UpdateTargets();
                if (_typingMode) FocusInputHard();
                break;
            case "expandChat":
                _showFullChat = !_showFullChat;
                _chatScrollOffset = 0;
                InvalidateLayout();
                UpdateTargets();
                break;
            case "mic":
                _controller.VoiceTap();
                break;
            case "settings":
                ShowSettings();
                break;
            case "send":
                SubmitInput();
                break;
            case "confirmStop":
                _controller.EmergencyStop();
                break;
            case "confirmDeny":
                _happyUntilMs = _clock.Elapsed.TotalMilliseconds + 650;
                _controller.ResolveConfirmation(false);
                break;
            case "confirmAllow":
                _happyUntilMs = _clock.Elapsed.TotalMilliseconds + 650;
                _controller.ResolveConfirmation(true);
                break;
            case "confirmDetail":
                _showConfirmDetail = !_showConfirmDetail;
                _detailScrollOffset = 0;
                InvalidateLayout();
                UpdateTargets();
                break;
            case "bannerReplyAction":
                _controller.InvokeReplyAction();
                break;
            case "bannerResume":
                _controller.ResumeFromPause();
                break;
            case "bannerUndo":
                _controller.UndoLastTask();
                break;
            case "bannerStop":
                if (_snapshot.IsScreenRecording || (_snapshot.ScreenRecordingCountdown ?? 0) > 0)
                    _controller.StopRecording();
                else
                    _controller.EmergencyStop();
                break;
            case "bannerDismiss":
                if (_snapshot.CanUndoLastTask) _controller.DismissUndo();
                else _controller.DismissError();
                break;
            case "clearDrawings":
                _controller.ClearDrawings();
                break;
            case "readyResume":
                _controller.ResumeFromPause();
                break;
            case "readyStop":
                _controller.EmergencyStop();
                break;
            case "readyDismiss":
                _controller.DismissError();
                break;
            case "readySettings":
                ShowSettings();
                break;
            case "pill":
            case "orb":
                EnterTypingMode();
                break;
            case "capsule":
                if (!_typingMode) EnterTypingMode();
                else FocusInputHard();
                break;
        }
    }
}
