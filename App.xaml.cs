using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DeskScape;

public partial class App : System.Windows.Application
{
    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "DeskScape";
    private const string StartupArgument = "--startup";
    private Forms.NotifyIcon? _tray;
    private Icon? _trayIcon;
    private MainWindow? _window;
    private RawInputSinkWindow? _inputSink;
    private readonly List<WallpaperHostWindow> _hosts = [];
    private readonly SemaphoreSlim _layoutGate = new(1, 1);
    private readonly SystemTelemetryService _telemetry = new();
    private List<DisplayAssignment> _activeDisplays = [];
    private string _activeLayout = "duplicate";
    private DispatcherTimer? _telemetryTimer;
    private DispatcherTimer? _activityTimer;
    private bool _telemetryBusy;
    private bool _visibilityBusy;
    private bool _isExiting;
    private Task? _telemetryTask;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var startInTray = e.Args.Contains(StartupArgument, StringComparer.OrdinalIgnoreCase);
        DiagnosticLog.Info("DeskScape is starting.");
        _inputSink = new RawInputSinkWindow();
        _inputSink.MouseInput += InputSink_MouseInput;
        _inputSink.Show();
        _inputSink.Hide();

        _window = new MainWindow(this);
        _window.Show();
        CreateTray();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += (_, _) => _telemetryTask = PublishSystemInformationAsync();
        _telemetryTimer.Start();
        _activityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _activityTimer.Tick += async (_, _) => await UpdateWallpaperVisibilityAsync();
        _activityTimer.Start();
        try { await _window.RestoreWallpaperAsync(); }
        catch (Exception ex)
        {
            DiagnosticLog.Error("Failed to restore the saved wallpaper layout.", ex);
            Forms.MessageBox.Show($"DeskScape could not restore the saved wallpaper.\n\n{ex.Message}\n\nLog: {DiagnosticLog.PathOnDisk}",
                "Wallpaper restore failed", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Error);
        }
        if (startInTray) _window.Hide();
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
        if (_isExiting) throw new InvalidOperationException("DeskScape is shutting down.");
        await _layoutGate.WaitAsync();
        var nextHosts = new List<WallpaperHostWindow>();
        try
        {
            if (_isExiting) throw new InvalidOperationException("DeskScape is shutting down.");
            if (displays.Count == 0) throw new InvalidOperationException("Windows did not report any active displays.");
            if (state.LayoutMode.Equals("span", StringComparison.OrdinalIgnoreCase))
            {
                var spanning = state.ActivePath is null ? null : WallpaperCatalog.FromFile(state.ActivePath);
                if (spanning is null) throw new FileNotFoundException("The selected spanning wallpaper could not be found.", state.ActivePath);
                var bounds = displays.Select(x => x.Bounds).Aggregate(Rectangle.Union);
                await AddHostAsync(nextHosts, spanning, "span", bounds);
            }
            else
            {
                foreach (var display in displays)
                {
                    var path = state.LayoutMode.Equals("per", StringComparison.OrdinalIgnoreCase)
                        ? state.MonitorWallpapers.GetValueOrDefault(display.Id) ?? state.ActivePath
                        : state.ActivePath;
                    if (path is null) throw new InvalidOperationException($"No wallpaper is assigned to display {display.Name}.");
                    var item = WallpaperCatalog.FromFile(path);
                    if (item is null) throw new FileNotFoundException($"The wallpaper assigned to {display.Name} could not be opened.", path);
                    await AddHostAsync(nextHosts, item, display.Id, display.Bounds);
                }
            }

            if (nextHosts.Count == 0) throw new InvalidOperationException("No wallpaper could be started for the selected layout.");
            var oldHosts = _hosts.ToList();
            _hosts.Clear();
            _hosts.AddRange(nextHosts);
            nextHosts.Clear();
            _activeDisplays = displays.ToList();
            _activeLayout = state.LayoutMode;
            await CloseHostListAsync(oldHosts);
            DiagnosticLog.Info($"Applied {state.LayoutMode} layout with {_hosts.Count} wallpaper host(s) across {displays.Count} display(s).");
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error("Could not apply wallpaper layout; keeping the previous layout active.", ex);
            await CloseHostListAsync(nextHosts);
            throw;
        }
        finally { _layoutGate.Release(); }
    }

    private async Task AddHostAsync(List<WallpaperHostWindow> target, WallpaperItem item, string screenId, Rectangle bounds)
    {
        var host = new WallpaperHostWindow(item, screenId, bounds, _window?.GetOverrides(item));
        target.Add(host);
        try
        {
            host.Show();
            await host.StartAsync();
        }
        catch
        {
            target.Remove(host);
            await SafeCloseHostAsync(host);
            throw;
        }
    }

    private async Task CloseHostsAsync()
    {
        var hosts = _hosts.ToList();
        _hosts.Clear();
        await CloseHostListAsync(hosts);
    }

    private static async Task CloseHostListAsync(IEnumerable<WallpaperHostWindow> hosts)
    {
        foreach (var host in hosts) await SafeCloseHostAsync(host);
    }

    private static async Task SafeCloseHostAsync(WallpaperHostWindow host)
    {
        try { await host.StopAsync(); }
        catch (Exception ex) { DiagnosticLog.Error($"Failed to stop wallpaper host '{host.Item.Title}'.", ex); }
        try { host.Close(); }
        catch (Exception ex) { DiagnosticLog.Error($"Failed to close wallpaper host '{host.Item.Title}'.", ex); }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_isExiting) return;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (_window is null) return;
                var changed = _window.RefreshDisplays();
                if (!changed || _hosts.Count == 0) return;
                await ApplyLayoutAsync(_window.GetAppliedState(), _window.Displays);
            }
            catch (Exception ex) { DiagnosticLog.Error("Could not reapply wallpapers after a display change.", ex); }
        });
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

        var targetPoint = new POINT { X = e.Position.X, Y = e.Position.Y };
        if (!ScreenToClient(host.InputHandle, ref targetPoint)) return;
        var wheel = e.Action is DesktopMouseAction.Wheel or DesktopMouseAction.HorizontalWheel;
        var lParam = wheel
            ? new IntPtr((e.Position.X & 0xffff) | ((e.Position.Y & 0xffff) << 16))
            : new IntPtr((targetPoint.X & 0xffff) | ((targetPoint.Y & 0xffff) << 16));
        var (message, buttonState) = e.Action switch
        {
            DesktopMouseAction.Move => (0x0200, 0x0020),
            DesktopMouseAction.LeftDown => (0x0201, 0x0001),
            DesktopMouseAction.LeftUp => (0x0202, 0),
            DesktopMouseAction.RightDown => (0x0204, 0x0002),
            DesktopMouseAction.RightUp => (0x0205, 0),
            DesktopMouseAction.MiddleDown => (0x0207, 0x0010),
            DesktopMouseAction.MiddleUp => (0x0208, 0),
            DesktopMouseAction.X1Down => (0x020B, 0x00010000),
            DesktopMouseAction.X1Up => (0x020C, 0x00010000),
            DesktopMouseAction.X2Down => (0x020B, 0x00020000),
            DesktopMouseAction.X2Up => (0x020C, 0x00020000),
            DesktopMouseAction.Wheel => (0x020A, (e.Delta & 0xffff) << 16),
            DesktopMouseAction.HorizontalWheel => (0x020E, (e.Delta & 0xffff) << 16),
            _ => (0, 0)
        };
        if (message != 0 && !PostMessage(host.InputHandle, message, new IntPtr(buttonState), lParam) && e.Action != DesktopMouseAction.Move)
            DiagnosticLog.Error($"Windows rejected mouse message 0x{message:X} for wallpaper '{host.Item.Title}'.");
    }

    private async Task PublishSystemInformationAsync()
    {
        var targets = _hosts.Where(x => x.UsesSystemInformation && !x.IsPaused).ToList();
        if (_telemetryBusy || targets.Count == 0) return;
        _telemetryBusy = true;
        try
        {
            var info = await Task.Run(_telemetry.Sample);
            foreach (var host in targets.Where(_hosts.Contains))
                await host.SendSystemInformationAsync(info);
        }
        catch (Exception ex) { DiagnosticLog.Error("Could not publish system information to a wallpaper.", ex); }
        finally { _telemetryBusy = false; }
    }

    private async Task UpdateWallpaperVisibilityAsync()
    {
        if (_visibilityBusy || _hosts.Count == 0) return;
        _visibilityBusy = true;
        try
        {
            var foreground = GetForegroundWindow();
            var desktop = IsShellWindow(foreground);
            RECT foregroundBounds = default;
            var hasBounds = !desktop && foreground != IntPtr.Zero && GetWindowRect(foreground, out foregroundBounds);
            foreach (var host in _hosts)
            {
                var covered = false;
                if (hasBounds)
                {
                    var window = Rectangle.FromLTRB(foregroundBounds.Left, foregroundBounds.Top, foregroundBounds.Right, foregroundBounds.Bottom);
                    var intersection = Rectangle.Intersect(host.ScreenBounds, window);
                    var coveredArea = (long)intersection.Width * intersection.Height;
                    var totalArea = (long)host.ScreenBounds.Width * host.ScreenBounds.Height;
                    covered = totalArea > 0 && coveredArea >= totalArea * 0.97;
                }
                await host.SetPausedAsync(covered);
            }
        }
        catch (Exception ex) { DiagnosticLog.Error("Could not update wallpaper playback visibility.", ex); }
        finally { _visibilityBusy = false; }
    }

    private static bool IsDesktopForeground()
    {
        var foreground = GetForegroundWindow();
        return IsShellWindow(foreground);
    }

    private static bool IsShellWindow(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero) return false;
        var name = new StringBuilder(128);
        GetClassName(foreground, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW";
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Settings", null, (_, _) => ShowSettings());
        var startupItem = new Forms.ToolStripMenuItem("Start with Windows")
        {
            Checked = IsStartupEnabled(),
            CheckOnClick = false
        };
        startupItem.Click += (_, _) =>
        {
            try
            {
                var enabled = !startupItem.Checked;
                SetStartupEnabled(enabled);
                startupItem.Checked = enabled;
                DiagnosticLog.Info($"Start with Windows was {(enabled ? "enabled" : "disabled")}.");
            }
            catch (Exception ex)
            {
                DiagnosticLog.Error("Could not update the Start with Windows setting.", ex);
                Forms.MessageBox.Show($"DeskScape could not update its startup setting.\n\n{ex.Message}",
                    "Startup setting failed", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Error);
            }
        };
        menu.Items.Add(startupItem);
        menu.Items.Add("Open log", null, (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(DiagnosticLog.PathOnDisk) { UseShellExecute = true }); }
            catch (Exception ex) { DiagnosticLog.Error("Could not open the DeskScape log.", ex); }
        });
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        using var iconStream = GetResourceStream(new Uri("/assets/DeskScape.ico", UriKind.Relative))?.Stream
            ?? throw new InvalidOperationException("The DeskScape icon resource was not found.");
        using var resourceIcon = new Icon(iconStream, Forms.SystemInformation.SmallIconSize);
        _trayIcon = (Icon)resourceIcon.Clone();
        _tray = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "DeskScape",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowSettings();
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, writable: false);
        var value = key?.GetValue(StartupValueName) as string;
        return value?.EndsWith($" {StartupArgument}", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static void SetStartupEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRunKey, writable: true)
            ?? throw new InvalidOperationException("The Windows startup registry key could not be opened.");
        if (!enabled)
        {
            key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new InvalidOperationException("Windows did not report the DeskScape executable path.");
        key.SetValue(StartupValueName, $"\"{executablePath}\" {StartupArgument}", RegistryValueKind.String);
    }

    public async void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _telemetryTimer?.Stop();
        _telemetryTimer = null;
        _activityTimer?.Stop();
        _activityTimer = null;
        if (_telemetryTask is not null)
        {
            try { await _telemetryTask; }
            catch (Exception ex) { DiagnosticLog.Error("Telemetry shutdown encountered an error.", ex); }
        }
        _telemetry.Dispose();
        await _layoutGate.WaitAsync();
        try { await CloseHostsAsync(); }
        finally { _layoutGate.Release(); }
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
        _trayIcon?.Dispose();
        _trayIcon = null;
        if (_window is not null) _window.AllowClose = true;
        DiagnosticLog.Info("DeskScape exited cleanly.");
        Shutdown();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
