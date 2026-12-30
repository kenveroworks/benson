using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Windows.Native;
using Wpf = System.Windows;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Lets the user take hold of the drawings: a drag moves one, and a click chooses it, which shows an X that takes it away. The
/// layer they are on lets every click through to the app below. So a small window that can't be seen lies under the pointer
/// while that is on ink or on the X, and takes the press. The wheel and the other buttons go on to the app. The Mac does the
/// same (InkHandle.swift).
/// </summary>
internal sealed class InkHandle : IDisposable
{
    private const double Side = 44;

    private readonly InkHand _hand;
    private readonly Wpf.Window _window;
    private readonly WpfThreading.DispatcherTimer _timer;
    /// <summary>After a click that goes on to the app, the next one goes there directly.</summary>
    private long _asideUntil;

    public InkHandle(InkHand hand, WpfThreading.Dispatcher dispatcher)
    {
        _hand = hand;
        _window = new Wpf.Window
        {
            Title = "Benson Drawing",
            Width = Side,
            Height = Side,
            AllowsTransparency = true,
            WindowStyle = Wpf.WindowStyle.None,
            // Not quite clear: a click goes through wherever nothing is painted.
            Background = WpfHelpers.Freeze(new WpfMedia.SolidColorBrush(WpfMedia.Color.FromArgb(1, 128, 128, 128))),
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = Wpf.ResizeMode.NoResize,
            Focusable = false
        };
        WpfHelpers.ApplyOverlayWindowStyles(_window, clickThrough: false, noActivate: true);
        WpfHelpers.SetStealthExcludeFromCapture(_window, true);
        _window.MouseDown += (_, e) =>
        {
            _window.CaptureMouse();
            if (e.ChangedButton == WpfInput.MouseButton.Left && Pointer is { } p) _hand.Press(p);
        };
        _window.MouseMove += (_, _) =>
        {
            if (_hand.IsHolding && Pointer is { } p) _hand.Drag(p);
        };
        _window.MouseUp += (_, e) =>
        {
            bool isOurs = e.ChangedButton == WpfInput.MouseButton.Left && Pointer is { } p && _hand.Release(p);
            _window.ReleaseMouseCapture();
            if (isOurs) return;
            switch (e.ChangedButton)
            {
                case WpfInput.MouseButton.Left: PassOn(0, Win32.MOUSEEVENTF_LEFTDOWN, Win32.MOUSEEVENTF_LEFTUP); break;
                case WpfInput.MouseButton.Right: PassOn(0, Win32.MOUSEEVENTF_RIGHTDOWN, Win32.MOUSEEVENTF_RIGHTUP); break;
                case WpfInput.MouseButton.Middle: PassOn(0, Win32.MOUSEEVENTF_MIDDLEDOWN, Win32.MOUSEEVENTF_MIDDLEUP); break;
            }
        };
        _window.MouseWheel += (_, e) => PassOn(e.Delta, Win32.MOUSEEVENTF_WHEEL);
        WpfHelpers.EnsureWindowHandle(_window);
        _timer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Look();
    }

    /// <param name="isNeeded">There are drawings in sight. Without them nothing looks where the pointer is.</param>
    public void Follow(bool isNeeded)
    {
        if (isNeeded == _timer.IsEnabled) return;
        if (isNeeded)
        {
            _timer.Start();
            return;
        }
        _timer.Stop();
        _hand.LetGo();
        Hide();
    }

    private static PointD? Pointer => Win32.GetCursorPos(out var p) ? new PointD(p.X, p.Y) : null;

    private void Look()
    {
        if (_window.IsMouseCaptured)
        {
            // Benson starts to work: they stay where they are by now.
            if (_hand.IsHolding && !_hand.IsFree) _hand.Drop();
            return;
        }
        bool isPressed = Win32.IsKeyDown(0x01) || Win32.IsKeyDown(0x02) || Win32.IsKeyDown(0x04);
        // The press is on its way to the window: hidden now, it would never get there.
        if (isPressed && _window.IsVisible && _hand.IsFree) return;
        // A press anywhere else ends the choice.
        if (isPressed || !_hand.IsFree) _hand.ChooseNone();
        if (!_hand.IsFree || isPressed || Environment.TickCount64 < _asideUntil || Pointer is not { } p || !_hand.IsOver(p))
        {
            Hide();
            return;
        }
        _window.Cursor = _hand.IsOnCross(p) ? WpfInput.Cursors.Hand : WpfInput.Cursors.SizeAll;
        WpfHelpers.SetWindowPhysicalBounds(_window, new RectD(p.X - Side / 2, p.Y - Side / 2, Side, Side));
        if (!_window.IsVisible) _window.Show();
    }

    private void Hide()
    {
        if (_window.IsVisible) _window.Hide();
    }

    /// <summary>What is no drag was meant for the app below.</summary>
    private async void PassOn(int data, params uint[] flags)
    {
        _asideUntil = Environment.TickCount64 + 500;
        Hide();
        // The window has to be gone before the click comes.
        await Task.Delay(30);
        Win32.SendTaggedMouse(data, flags);
    }

    public void Dispose()
    {
        _timer.Stop();
        _hand.LetGo();
        try { _window.Close(); } catch { }
    }
}
