using Linearstar.Windows.RawInput;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskScape;

public enum DesktopMouseAction { Move, LeftDown, LeftUp, RightDown, RightUp, MiddleDown, MiddleUp, X1Down, X1Up, X2Down, X2Up, Wheel, HorizontalWheel }

public sealed class DesktopMouseEventArgs : EventArgs
{
    public System.Drawing.Point Position { get; }
    public DesktopMouseAction Action { get; }
    public int Delta { get; }
    public DesktopMouseEventArgs(System.Drawing.Point position, DesktopMouseAction action, int delta = 0)
        => (Position, Action, Delta) = (position, action, delta);
}

/// <summary>Receives global raw mouse input while the wallpaper app itself is in the background.</summary>
public sealed class RawInputSinkWindow : Window
{
    public event EventHandler<DesktopMouseEventArgs>? MouseInput;
    private const int WmInput = 0x00FF;

    public RawInputSinkWindow()
    {
        Width = 1;
        Height = 1;
        Left = -32000;
        Top = -32000;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        SourceInitialized += OnSourceInitialized;
        Closing += (_, _) => RawInputDevice.UnregisterDevice(HidUsageAndPage.Mouse);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            RawInputDevice.RegisterDevice(HidUsageAndPage.Mouse, RawInputDeviceFlags.ExInputSink, hwnd);
            HwndSource.FromHwnd(hwnd)?.AddHook(WindowProc);
            DiagnosticLog.Info("Global mouse input forwarding is ready.");
        }
        catch (Exception ex) { DiagnosticLog.Error("Could not register global mouse input.", ex); }
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmInput) return IntPtr.Zero;
        try
        {
            if (RawInputData.FromHandle(lParam) is RawInputMouseData mouse && GetCursorPos(out var point))
            {
                var buttons = mouse.Mouse.Buttons;
                var position = new System.Drawing.Point(point.X, point.Y);
                if (mouse.Mouse.LastX != 0 || mouse.Mouse.LastY != 0 || buttons == Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.None)
                    MouseInput?.Invoke(this, new DesktopMouseEventArgs(position, DesktopMouseAction.Move));

                void RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags flag, DesktopMouseAction action, int delta = 0)
                {
                    if ((buttons & flag) != 0) MouseInput?.Invoke(this, new DesktopMouseEventArgs(position, action, delta));
                }

                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.LeftButtonDown, DesktopMouseAction.LeftDown);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.LeftButtonUp, DesktopMouseAction.LeftUp);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.RightButtonDown, DesktopMouseAction.RightDown);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.RightButtonUp, DesktopMouseAction.RightUp);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.MiddleButtonDown, DesktopMouseAction.MiddleDown);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.MiddleButtonUp, DesktopMouseAction.MiddleUp);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.Button4Down, DesktopMouseAction.X1Down);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.Button4Up, DesktopMouseAction.X1Up);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.Button5Down, DesktopMouseAction.X2Down);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.Button5Up, DesktopMouseAction.X2Up);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.MouseWheel, DesktopMouseAction.Wheel, mouse.Mouse.ButtonData);
                RaiseIf(Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.MouseHorizontalWheel, DesktopMouseAction.HorizontalWheel, mouse.Mouse.ButtonData);
            }
        }
        catch (Exception ex) { DiagnosticLog.Error("Could not process raw mouse input.", ex); }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out POINT point);
}
