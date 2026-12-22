using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DeskScape;

public partial class App : System.Windows.Application
{
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private RawInputSinkWindow? _inputSink;
    private readonly List<WallpaperHostWindow> _hosts = [];
    private readonly SystemTelemetryService _telemetry = new();
    private List<DisplayAssignment> _activeDisplays = [];
    private string _activeLayout = "duplicate";
    private DispatcherTimer? _telemetryTimer;
    private bool _telemetryBusy;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _inputSink = new RawInputSinkWindow();
        _inputSink.MouseInput += InputSink_MouseInput;
        _inputSink.Show();
        _inputSink.Hide();

        _window = new MainWindow(this);
        _window.Show();
        CreateTray();
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += async (_, _) => await PublishSystemInformationAsync();
        _telemetryTimer.Start();
        await _window.RestoreWallpaperAsync();
    }

    public void ShowSettings()
    {
        if (_window is null) return;
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public async Task ApplyLayoutAsync(SavedState state, IReadOnlyList<DisplayAssignment> displays)
    {
        await CloseHostsAsync();
        if (displays.Count == 0) return;
        _activeDisplays = displays.ToList();
        _activeLayout = state.LayoutMode;

        if (state.LayoutMode.Equals("span", StringComparison.OrdinalIgnoreCase))
        {
            var spanning = state.ActivePath is null ? null : WallpaperCatalog.FromFile(state.ActivePath);
            if (spanning is null) return;
            var bounds = displays.Select(x => x.Bounds).Aggregate(Rectangle.Union);
            await AddHostAsync(spanning, "span", bounds);
            return;
        }

        foreach (var display in displays)
        {
            var path = state.LayoutMode.Equals("per", StringComparison.OrdinalIgnoreCase)
                ? state.MonitorWallpapers.GetValueOrDefault(display.Id) ?? state.ActivePath
                : state.ActivePath;
            var item = path is null ? null : WallpaperCatalog.FromFile(path);
            if (item is null) continue;
            await AddHostAsync(item, display.Id, display.Bounds);
        }
    }

    private async Task AddHostAsync(WallpaperItem item, string screenId, Rectangle bounds)
    {
        var host = new WallpaperHostWindow(item, screenId, bounds, _window?.GetOverrides(item));
        _hosts.Add(host);
        host.Show();
        await host.StartAsync();
    }

    private async Task CloseHostsAsync()
    {
        foreach (var host in _hosts)
        {
            await host.StopAsync();
            host.Close();
        }
        _hosts.Clear();
    }

    public Task SetPropertyAsync(string key, JsonNode? value, WallpaperItem item)
        => Task.WhenAll(_hosts.Where(x => x.Item.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.SetPropertyAsync(key, value)));

    private void InputSink_MouseInput(object? sender, DesktopMouseEventArgs e)
    {
        if (_hosts.Count == 0 || !IsDesktopForeground()) return;
        var display = _activeDisplays.FirstOrDefault(x => x.Bounds.Contains(e.Position));
        if (display is null) return;
        var host = _activeLayout.Equals("span", StringComparison.OrdinalIgnoreCase)
            ? _hosts.FirstOrDefault()
            : _hosts.FirstOrDefault(x => x.ScreenId.Equals(display.Id, StringComparison.OrdinalIgnoreCase));
        if (host is null || host.InputHandle == IntPtr.Zero || host.Item.Kind != WallpaperKind.Html) return;

        var localX = e.Position.X - host.ScreenBounds.Left;
        var localY = e.Position.Y - host.ScreenBounds.Top;
        var lParam = new IntPtr((localX & 0xffff) | ((localY & 0xffff) << 16));
        var (message, buttonState) = e.Action switch
        {
            DesktopMouseAction.Move => (0x0200, 0x0020), // Lively also sets MK_MOVE for forwarded movement.
            DesktopMouseAction.LeftDown => (0x0201, 0x0001),
            DesktopMouseAction.LeftUp => (0x0202, 0x0001),
            DesktopMouseAction.RightDown => (0x0204, 0x0002),
            DesktopMouseAction.RightUp => (0x0205, 0x0002),
            _ => (0, 0)
        };
        if (message != 0) PostMessage(host.InputHandle, message, new IntPtr(buttonState), lParam);
    }

    private async Task PublishSystemInformationAsync()
    {
        if (_telemetryBusy || !_hosts.Any(x => x.UsesSystemInformation) || !IsDesktopForeground()) return;
        _telemetryBusy = true;
        try
        {
            var info = _telemetry.Sample();
            foreach (var host in _hosts.Where(x => x.UsesSystemInformation))
                await host.SendSystemInformationAsync(info);
        }
        catch { }
        finally { _telemetryBusy = false; }
    }

    private static bool IsDesktopForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        var name = new StringBuilder(128);
        GetClassName(foreground, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW";
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Settings", null, (_, _) => ShowSettings());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        _tray = new Forms.NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "DeskScape",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowSettings();
    }

    public async void ExitApplication()
    {
        _telemetryTimer?.Stop();
        _telemetryTimer = null;
        _telemetry.Dispose();
        await CloseHostsAsync();
        if (_inputSink is not null)
        {
            _inputSink.Close();
            _inputSink = null;
        }
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        if (_window is not null) _window.AllowClose = true;
        Shutdown();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
