using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace DeskScape;

public sealed class WallpaperHostWindow : Window
{
    private readonly WallpaperItem _item;
    private readonly Dictionary<string, JsonNode?> _values;
    private WebView2? _web;
    private MediaElement? _media;
    private bool _paused;
    private readonly System.Drawing.Rectangle _screenBounds;
    public string ScreenId { get; }
    public WallpaperItem Item => _item;
    public System.Drawing.Rectangle ScreenBounds => _screenBounds;
    public IntPtr InputHandle { get; private set; }
    public bool UsesSystemInformation => _item.UseSystemInformation;
    public bool IsPaused => _paused;

    public WallpaperHostWindow(WallpaperItem item, string screenId, System.Drawing.Rectangle screenBounds, Dictionary<string, JsonNode?>? values)
    {
        _item = item;
        ScreenId = screenId;
        _screenBounds = screenBounds;
        _values = values ?? new(StringComparer.OrdinalIgnoreCase);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Background = System.Windows.Media.Brushes.Black;
        Left = screenBounds.X;
        Top = screenBounds.Y;
        Width = screenBounds.Width;
        Height = screenBounds.Height;
        Content = new Grid { Background = System.Windows.Media.Brushes.Black };
        SourceInitialized += (_, _) => AttachToDesktop();
    }

    public async Task StartAsync()
    {
        var extension = Path.GetExtension(_item.Path);
        if (_item.Kind == WallpaperKind.Image && !extension.Equals(".gif", StringComparison.OrdinalIgnoreCase))
        {
            var image = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill };
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(_item.Path);
            bitmap.EndInit();
            image.Source = bitmap;
            Content = image;
            return;
        }

        if (_item.Kind == WallpaperKind.Image && extension.Equals(".gif", StringComparison.OrdinalIgnoreCase))
        {
            await StartWebViewAsync(CreateImagePage(_item.Path));
            return;
        }
        if (_item.Kind == WallpaperKind.Video && extension.Equals(".webm", StringComparison.OrdinalIgnoreCase))
        {
            await StartWebViewAsync(CreateVideoPage(_item.Path));
            return;
        }
        if (_item.Kind == WallpaperKind.Video)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var media = new MediaElement
            {
                Source = new Uri(_item.Path),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.UniformToFill,
                IsMuted = true,
                ScrubbingEnabled = false,
                Volume = 0
            };
            media.MediaOpened += (_, _) =>
            {
                media.Play();
                ready.TrySetResult();
            };
            media.MediaFailed += (_, e) =>
            {
                var error = e.ErrorException ?? new InvalidOperationException("The media decoder rejected the selected video.");
                DiagnosticLog.Error($"Could not play video wallpaper '{_item.Path}'.", error);
                ready.TrySetException(new InvalidOperationException($"Windows could not decode '{Path.GetFileName(_item.Path)}'.", error));
            };
            media.MediaEnded += (_, _) => { media.Position = TimeSpan.Zero; media.Play(); };
            _media = media;
            Content = media;
            var completed = await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            if (completed != ready.Task) throw new TimeoutException($"Video did not open within 20 seconds: {_item.Path}");
            await ready.Task;
            return;
        }

        await StartWebViewAsync(_item.Path);
    }

    private async Task StartWebViewAsync(string page)
    {
        var web = new WebView2();
        _web = web;
        var navigation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Content = web;
        web.NavigationCompleted += async (_, args) =>
        {
            try
            {
                if (!args.IsSuccess)
                    throw new InvalidOperationException($"WebView navigation failed ({args.WebErrorStatus}) for '{page}'.");
                InputHandle = FindInputHandle();
                if (InputHandle == IntPtr.Zero) DiagnosticLog.Error($"WebView input window was not found for '{_item.Title}'.");
                await PushAllPropertiesAsync();
                navigation.TrySetResult();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Error($"Could not initialize wallpaper page '{page}'.", ex);
                navigation.TrySetException(ex);
            }
        };
        try
        {
            var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskScape", "BrowserData");
            Directory.CreateDirectory(userData);
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var environment = await CoreWebView2Environment.CreateAsync(null, userData, options);
            await web.EnsureCoreWebView2Async(environment);
            web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            web.CoreWebView2.Settings.IsZoomControlEnabled = false;
            web.CoreWebView2.ProcessFailed += (_, args) =>
            {
                InputHandle = IntPtr.Zero;
                DiagnosticLog.Error($"WebView process for '{_item.Title}' failed ({args.ProcessFailedKind}).");
            };
            web.Source = Uri.TryCreate(page, UriKind.Absolute, out var uri) ? uri : new Uri(page);
            var completed = await Task.WhenAny(navigation.Task, Task.Delay(TimeSpan.FromSeconds(30)));
            if (completed != navigation.Task) throw new TimeoutException($"Wallpaper page did not finish loading within 30 seconds: {page}");
            await navigation.Task;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error($"Could not start wallpaper '{_item.Title}'.", ex);
            throw;
        }
    }

    private static string CreateVideoPage(string videoPath)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskScape", "MediaPages");
        Directory.CreateDirectory(folder);
        var page = Path.Combine(folder, "video-wallpaper.html");
        var source = System.Net.WebUtility.HtmlEncode(new Uri(videoPath).AbsoluteUri);
        File.WriteAllText(page, $"<!doctype html><html><head><meta charset='utf-8'><style>*{{margin:0;width:100%;height:100%;overflow:hidden;background:#000}}video{{object-fit:cover}}</style></head><body><video src='{source}' autoplay loop muted playsinline></video></body></html>");
        return page;
    }

    private static string CreateImagePage(string imagePath)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskScape", "MediaPages");
        Directory.CreateDirectory(folder);
        var page = Path.Combine(folder, "image-wallpaper.html");
        var source = System.Net.WebUtility.HtmlEncode(new Uri(imagePath).AbsoluteUri);
        File.WriteAllText(page, $"<!doctype html><html><head><meta charset='utf-8'><style>*{{margin:0;width:100%;height:100%;overflow:hidden;background:#000}}img{{object-fit:cover}}</style></head><body><img src='{source}'></body></html>");
        return page;
    }

    private async Task PushAllPropertiesAsync()
    {
        foreach (var pair in _values) await SetPropertyAsync(pair.Key, pair.Value);
    }

    private IntPtr FindInputHandle()
    {
        var host = new WindowInteropHelper(this).Handle;
        var exact = IntPtr.Zero;
        var fallback = IntPtr.Zero;
        EnumChildWindows(host, (child, _) =>
        {
            var className = new StringBuilder(128);
            GetClassName(child, className, className.Capacity);
            var name = className.ToString();
            if (name == "Chrome_WidgetWin_1")
            {
                exact = child;
                return false;
            }
            if (fallback == IntPtr.Zero && name is "Chrome_RenderWidgetHostHWND" or "Chrome_WidgetWin_0") fallback = child;
            return true;
        }, IntPtr.Zero);
        return exact != IntPtr.Zero ? exact : fallback;
    }

    public async Task SendSystemInformationAsync(SystemInformationSnapshot info)
    {
        if (_web?.CoreWebView2 is null) return;
        var argument = JsonSerializer.Serialize(info);
        await _web.ExecuteScriptAsync($"if(typeof window.livelySystemInformation==='function') window.livelySystemInformation({argument});");
    }

    public async Task SetPausedAsync(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (_media is not null)
        {
            if (paused) _media.Pause();
            else _media.Play();
        }
        if (_web is null) return;

        _web.Visibility = paused ? Visibility.Hidden : Visibility.Visible;
        if (_web.CoreWebView2 is null) return;
        try
        {
            if (paused) await _web.CoreWebView2.TrySuspendAsync();
            else _web.CoreWebView2.Resume();
        }
        catch (Exception ex) { DiagnosticLog.Error($"Could not {(paused ? "pause" : "resume")} wallpaper '{_item.Title}'.", ex); }
    }

    public async Task SetPropertyAsync(string key, JsonNode? value)
    {
        if (_web?.CoreWebView2 is null) return;
        var jsKey = JsonSerializer.Serialize(key);
        var jsValue = value?.ToJsonString() ?? "null";
        await _web.ExecuteScriptAsync($"if(typeof window.livelyPropertyListener==='function') window.livelyPropertyListener({jsKey},{jsValue});");
    }

    public Task StopAsync()
    {
        _media?.Stop();
        if (_web is not null)
        {
            _web.Dispose();
            _web = null;
        }
        return Task.CompletedTask;
    }

    private void AttachToDesktop()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) throw new InvalidOperationException("Desktop window (Progman) was not found.");
        SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out _);

        var shellView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        var progmanStyle = GetWindowLong(progman, GWL_EXSTYLE);
        var raisedDesktop = (progmanStyle & WS_EX_NOREDIRECTIONBITMAP) != 0;
        var parent = progman;
        if (!raisedDesktop)
        {
            var worker = IntPtr.Zero;
            EnumWindows((top, _) =>
            {
                if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    worker = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                return true;
            }, IntPtr.Zero);
            if (worker != IntPtr.Zero) parent = worker;
        }

        // On current Windows builds, the raised desktop uses a layered ShellView and
        // a WorkerW child. The wallpaper must be a layered Progman child inserted just
        // behind ShellView; placing it at HWND_BOTTOM leaves it hidden under WorkerW.
        SetParent(handle, parent);
        var style = GetWindowLong(handle, GWL_STYLE);
        SetWindowLong(handle, GWL_STYLE, (style | WS_CHILD | WS_VISIBLE) & ~WS_POPUP);
        var exStyle = GetWindowLong(handle, GWL_EXSTYLE);
        exStyle &= ~(WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
        if (raisedDesktop) exStyle |= WS_EX_LAYERED;
        SetWindowLong(handle, GWL_EXSTYLE, exStyle);
        if (raisedDesktop) SetLayeredWindowAttributes(handle, 0, 255, LWA_ALPHA);

        var origin = new POINT();
        ClientToScreen(parent, ref origin);
        var x = _screenBounds.Left - origin.X;
        var y = _screenBounds.Top - origin.Y;
        var insertAfter = raisedDesktop && shellView != IntPtr.Zero ? shellView : HWND_BOTTOM;
        SetWindowPos(handle, insertAfter, x, y, _screenBounds.Width, _screenBounds.Height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
    }

    private static IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Preserve click delivery to the WebView while leaving focus with the desktop.
        if (message == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint LWA_ALPHA = 0x00000002;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    private delegate bool EnumChildWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr extraData);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumChildWindows(IntPtr parent, EnumChildWindowsProc callback, IntPtr extraData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ClientToScreen(IntPtr window, ref POINT point);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
