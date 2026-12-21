using Linearstar.Windows.RawInput;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskScape;

public enum DesktopMouseAction { Move, LeftDown, LeftUp, RightDown, RightUp }

public sealed class DesktopMouseEventArgs : EventArgs
{
    public System.Drawing.Point Position { get; }
    public DesktopMouseAction Action { get; }
    public DesktopMouseEventArgs(System.Drawing.Point position, DesktopMouseAction action)
        => (Position, Action) = (position, action);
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
        var hwnd = new WindowInteropHelper(this).Handle;
        RawInputDevice.RegisterDevice(HidUsageAndPage.Mouse, RawInputDeviceFlags.ExInputSink, hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmInput) return IntPtr.Zero;
        try
        {
            if (RawInputData.FromHandle(lParam) is RawInputMouseData mouse && GetCursorPos(out var point))
            {
                var action = mouse.Mouse.Buttons switch
                {
                    Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.LeftButtonDown => DesktopMouseAction.LeftDown,
                    Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.LeftButtonUp => DesktopMouseAction.LeftUp,
                    Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.RightButtonDown => DesktopMouseAction.RightDown,
                    Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.RightButtonUp => DesktopMouseAction.RightUp,
                    Linearstar.Windows.RawInput.Native.RawMouseButtonFlags.None => DesktopMouseAction.Move,
                    _ => (DesktopMouseAction?)null
                };
                if (action is not null) MouseInput?.Invoke(this, new DesktopMouseEventArgs(new System.Drawing.Point(point.X, point.Y), action.Value));
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out POINT point);
}
