using Microsoft.Win32;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Interop;
using System.IO;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfButton = System.Windows.Controls.Button;
using WpfRadioButton = System.Windows.Controls.RadioButton;
using WpfMessageBox = System.Windows.MessageBox;
using FilePicker = Microsoft.Win32.OpenFileDialog;
using Forms = System.Windows.Forms;

namespace DeskScape;

public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly SavedState _state;
    private readonly List<WallpaperItem> _items;
    private readonly List<DisplayAssignment> _displays;
    private ICollectionView _libraryView = null!;
    private WallpaperItem? _selected;
    private DisplayAssignment? _selectedDisplay;
    private string _appliedLayoutMode;
    private bool _loading;
    public bool AllowClose { get; set; }

    public MainWindow(App app)
    {
        InitializeComponent();
        _app = app;
        _state = StateStore.Load();
        _appliedLayoutMode = _state.LayoutMode;
        _items = WallpaperCatalog.LoadLibrary(_state.LibraryPath);
        _displays = [];
        RefreshDisplays();
        _selectedDisplay = _displays.FirstOrDefault(x => x.IsPrimary) ?? _displays.FirstOrDefault();
        _libraryView = CollectionViewSource.GetDefaultView(_items);
        _libraryView.Filter = FilterWallpaper;
        WallpapersList.ItemsSource = _libraryView;
        UpdateLibraryCount();
        _loading = true;
        LayoutCombo.SelectedIndex = _state.LayoutMode.ToLowerInvariant() switch { "span" => 1, "per" => 2, _ => 0 };
        _loading = false;
        BuildDisplayCards();
        var saved = _items.FirstOrDefault(x => string.Equals(x.Path, _state.ActivePath, StringComparison.OrdinalIgnoreCase));
        if (saved is not null) WallpapersList.SelectedItem = saved;
        SourceInitialized += (_, _) => ApplyDarkTitleBar();
        Closing += OnWindowClosing;
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            var enabled = 1;
            var hwnd = new WindowInteropHelper(this).Handle;
            var result = DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
            if (result != 0) _ = DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
        }
        catch (Exception ex) { DiagnosticLog.Error("Could not set the dark title bar.", ex); }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    public IReadOnlyList<DisplayAssignment> Displays => _displays;
    public SavedState GetAppliedState() => new()
    {
        LibraryPath = _state.LibraryPath,
        ActivePath = _state.ActivePath,
        LayoutMode = _appliedLayoutMode,
        MonitorWallpapers = _state.MonitorWallpapers,
        Values = _state.Values
    };

    public bool RefreshDisplays()
    {
        var screens = Forms.Screen.AllScreens.OrderByDescending(x => x.Primary).ToList();
        var changed = screens.Count != _displays.Count || screens.Any(screen =>
        {
            var existing = _displays.FirstOrDefault(x => x.Id.Equals(screen.DeviceName, StringComparison.OrdinalIgnoreCase));
            return existing is null || existing.Bounds != screen.Bounds || existing.IsPrimary != screen.Primary;
        });
        if (!changed) return false;

        var selectedId = _selectedDisplay?.Id;
        _displays.Clear();
        _displays.AddRange(screens.Select(x => new DisplayAssignment
        {
            Id = x.DeviceName,
            Name = x.DeviceName.Replace("\\\\.\\", ""),
            Bounds = x.Bounds,
            BoundsText = $"{x.Bounds.Width} × {x.Bounds.Height}  ·  ({x.Bounds.X}, {x.Bounds.Y})",
            IsPrimary = x.Primary,
            WallpaperPath = _state.MonitorWallpapers.GetValueOrDefault(x.DeviceName) ?? _state.ActivePath
        }));
        _selectedDisplay = _displays.FirstOrDefault(x => x.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase))
            ?? _displays.FirstOrDefault(x => x.IsPrimary)
            ?? _displays.FirstOrDefault();
        BuildDisplayCards();
        DiagnosticLog.Info($"Display topology changed: {_displays.Count} display(s) detected.");
        return true;
    }

    public Dictionary<string, JsonNode?> GetValues(WallpaperItem item)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in item.Properties)
            if (pair.Value is JsonObject property && property.TryGetPropertyValue("value", out var value))
                values[pair.Key] = value?.DeepClone();
        if (_state.Values.TryGetValue(item.Id, out var saved))
            foreach (var pair in saved) values[pair.Key] = pair.Value?.DeepClone();
        return values;
    }

    public Dictionary<string, JsonNode?> GetOverrides(WallpaperItem item)
        => _state.Values.TryGetValue(item.Id, out var saved)
            ? saved.ToDictionary(x => x.Key, x => x.Value?.DeepClone(), StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);

    public async Task RestoreWallpaperAsync()
    {
        if (string.IsNullOrWhiteSpace(_state.ActivePath))
            _state.ActivePath = _state.MonitorWallpapers.Values.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(_state.ActivePath) || !File.Exists(_state.ActivePath)) return;
        var item = _items.FirstOrDefault(x => string.Equals(x.Path, _state.ActivePath, StringComparison.OrdinalIgnoreCase))
            ?? WallpaperCatalog.FromFile(_state.ActivePath);
        if (item is null) return;
        if (!_items.Any(x => string.Equals(x.Path, item.Path, StringComparison.OrdinalIgnoreCase))) _items.Add(item);
        _libraryView.Refresh();
        UpdateLibraryCount();
        WallpapersList.SelectedItem = item;
        foreach (var display in _displays)
            display.WallpaperPath = _state.MonitorWallpapers.GetValueOrDefault(display.Id) ?? _state.ActivePath;
        BuildDisplayCards();
        await _app.ApplyLayoutAsync(_state, _displays);
    }

    private void WallpapersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = WallpapersList.SelectedItem as WallpaperItem;
        SettingsPanel.Children.Clear();
        if (_selected is null)
        {
            SelectedTitle.Text = "Select a wallpaper";
            SelectedPath.Text = "Choose an item from your library to see its options.";
            SelectedPreviewImage.Source = null;
            return;
        }
        SelectedTitle.Text = _selected.Title;
        SelectedPath.Text = _selected.Kind switch
        {
            WallpaperKind.Html => "Interactive web wallpaper",
            WallpaperKind.Image => "Image wallpaper",
            WallpaperKind.Video => "Video wallpaper",
            _ => "Wallpaper"
        };
        SelectedPath.ToolTip = _selected.Path;
        try
        {
            if (_selected.ThumbnailPath is not null && File.Exists(_selected.ThumbnailPath))
            {
                var preview = new System.Windows.Media.Imaging.BitmapImage();
                preview.BeginInit();
                preview.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                preview.UriSource = new Uri(_selected.ThumbnailPath);
                preview.EndInit();
                SelectedPreviewImage.Source = preview;
            }
            else SelectedPreviewImage.Source = null;
        }
        catch (Exception ex)
        {
            SelectedPreviewImage.Source = null;
            DiagnosticLog.Error($"Could not load preview for '{_selected.Title}'.", ex);
        }
        var values = GetValues(_selected);
        foreach (var pair in _selected.Properties)
        {
            if (pair.Value is not JsonObject prop) continue;
            var type = prop["type"]?.GetValue<string>() ?? "";
            var title = prop["text"]?.GetValue<string>() ?? pair.Key;
            var value = values.TryGetValue(pair.Key, out var current) ? current : prop["value"];
            switch (type)
            {
                case "label":
                    SettingsPanel.Children.Add(new TextBlock { Text = prop["value"]?.ToString() ?? title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 13, 2, 3), Foreground = Brush("#8FB6FF") });
                    break;
                case "checkbox":
                    var check = new WpfCheckBox { Content = title, IsChecked = ReadBool(value), Margin = new Thickness(3, 7, 3, 7), Foreground = Foreground };
                    check.Checked += (_, _) => Commit(pair.Key, JsonValue.Create(true));
                    check.Unchecked += (_, _) => Commit(pair.Key, JsonValue.Create(false));
                    SettingsPanel.Children.Add(check);
                    break;
                case "slider":
                    AddSettingLabel(title);
                    var min = ReadDouble(prop["min"], 0);
                    var max = ReadDouble(prop["max"], 100);
                    var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(ReadDouble(value, min), min, max), TickFrequency = ReadDouble(prop["step"], 1), Margin = new Thickness(2, 0, 2, 0) };
                    var number = new TextBlock { Text = slider.Value.ToString(CultureInfo.InvariantCulture), Foreground = Brush("#AAB6C5"), FontSize = 11 };
                    slider.ValueChanged += (_, _) => { number.Text = slider.Value.ToString(CultureInfo.InvariantCulture); Commit(pair.Key, JsonValue.Create(slider.Value)); };
                    SettingsPanel.Children.Add(slider);
                    SettingsPanel.Children.Add(number);
                    break;
                case "dropdown":
                    AddSettingLabel(title);
                    var combo = new WpfComboBox { Margin = new Thickness(2, 1, 2, 6), Padding = new Thickness(6) };
                    if (prop["items"] is JsonArray entries) foreach (var entry in entries) combo.Items.Add(entry?.ToString() ?? "");
                    combo.SelectedIndex = Math.Clamp((int)ReadDouble(value, 0), 0, Math.Max(0, combo.Items.Count - 1));
                    combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) Commit(pair.Key, JsonValue.Create(combo.SelectedIndex)); };
                    SettingsPanel.Children.Add(combo);
                    break;
                case "folderDropdown":
                    AddSettingLabel(title);
                    var files = GetFolderItems(_selected, prop);
                    var fileCombo = new WpfComboBox { Margin = new Thickness(2, 1, 2, 6), Padding = new Thickness(6), ItemsSource = files };
                    fileCombo.SelectedItem = files.FirstOrDefault(x => string.Equals(x, value?.ToString(), StringComparison.OrdinalIgnoreCase)) ?? files.FirstOrDefault();
                    fileCombo.SelectionChanged += (_, _) => { if (fileCombo.SelectedItem is string file) Commit(pair.Key, JsonValue.Create(file)); };
                    SettingsPanel.Children.Add(fileCombo);
                    break;
                case "textbox":
                    AddSettingLabel(title);
                    var text = new WpfTextBox { Text = value?.ToString() ?? "", Margin = new Thickness(2, 1, 2, 6), Padding = new Thickness(7) };
                    text.TextChanged += (_, _) => Commit(pair.Key, JsonValue.Create(text.Text));
                    SettingsPanel.Children.Add(text);
                    break;
                case "color":
                    AddSettingLabel(title);
                    var colorRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(2, 1, 2, 6) };
                    var colorText = new WpfTextBox { Text = value?.ToString() ?? "#FFFFFF", Padding = new Thickness(7), MinWidth = 135 };
                    colorText.TextChanged += (_, _) => Commit(pair.Key, JsonValue.Create(colorText.Text));
                    var colorButton = new WpfButton { Content = "Choose color", Padding = new Thickness(10, 6, 10, 6), Background = Brush("#26313D"), Foreground = Brush("#E8EDF4") };
                    colorButton.Click += (_, _) =>
                    {
                        using var picker = new System.Windows.Forms.ColorDialog();
                        try { picker.Color = System.Drawing.ColorTranslator.FromHtml(colorText.Text); } catch { }
                        if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK) colorText.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
                    };
                    colorRow.Children.Add(colorText); colorRow.Children.Add(colorButton); SettingsPanel.Children.Add(colorRow);
                    break;
                case "button":
                    var button = new WpfButton { Content = title, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Background = Brush("#26313D"), Foreground = Brush("#E8EDF4") };
                    button.Click += (_, _) => Commit(pair.Key, JsonValue.Create(true));
                    SettingsPanel.Children.Add(button);
                    if (prop["help"] is JsonValue help) SettingsPanel.Children.Add(new TextBlock { Text = help.ToString(), Foreground = Brush("#9AA7B8"), TextWrapping = TextWrapping.Wrap, FontSize = 11 });
                    break;
            }
        }
    }

    private bool FilterWallpaper(object value)
    {
        if (value is not WallpaperItem item) return false;
        var query = SearchBox?.Text?.Trim();
        return string.IsNullOrEmpty(query)
            || item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Kind.ToString().Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Path.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint is not null) SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _libraryView?.Refresh();
        UpdateLibraryCount();
    }

    private void UpdateLibraryCount()
    {
        if (LibraryCount is null || _libraryView is null) return;
        var visible = _libraryView.Cast<object>().Count();
        LibraryCount.Text = visible == _items.Count ? $"{_items.Count} wallpapers" : $"{visible} of {_items.Count} wallpapers";
    }

    private void BuildDisplayCards()
    {
        DisplayPanel.Children.Clear();
        var isPer = _state.LayoutMode.Equals("per", StringComparison.OrdinalIgnoreCase);
        ApplyToDisplayButton.Visibility = isPer ? Visibility.Visible : Visibility.Collapsed;
        foreach (var display in _displays)
        {
            var card = new Border { Background = Brush("#202833"), BorderBrush = Brush("#323E4D"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(11), Margin = new Thickness(0, 3, 0, 5) };
            var stack = new StackPanel();
            var head = new DockPanel();
            var primary = new TextBlock { Text = display.IsPrimary ? "PRIMARY" : "", Foreground = Brush("#7AA9FF"), FontSize = 9, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(primary, Dock.Right); head.Children.Add(primary);
            var choose = new WpfRadioButton { Content = display.Name, GroupName = "TargetDisplay", IsChecked = ReferenceEquals(display, _selectedDisplay), FontWeight = FontWeights.SemiBold, Foreground = Foreground, Tag = display };
            choose.Checked += (_, _) => _selectedDisplay = display;
            head.Children.Add(choose);
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock { Text = display.BoundsText, Foreground = Brush("#9AA7B8"), FontSize = 10, Margin = new Thickness(23, 2, 0, 0) });
            if (isPer)
            {
                var assignment = new WpfComboBox { Margin = new Thickness(20, 7, 0, 0), Padding = new Thickness(5), ItemsSource = _items, DisplayMemberPath = nameof(WallpaperItem.Title), Tag = display };
                assignment.SelectedItem = _items.FirstOrDefault(x => x.Path.Equals(display.WallpaperPath, StringComparison.OrdinalIgnoreCase));
                assignment.SelectionChanged += (_, _) =>
                {
                    if (assignment.SelectedItem is WallpaperItem item)
                    {
                        display.WallpaperPath = item.Path;
                        _state.MonitorWallpapers[display.Id] = item.Path;
                        TrySaveState();
                    }
                };
                stack.Children.Add(assignment);
            }
            else
            {
                var caption = _state.LayoutMode.Equals("span", StringComparison.OrdinalIgnoreCase) ? "Part of spanning wallpaper" : "Duplicate wallpaper";
                stack.Children.Add(new TextBlock { Text = caption, Foreground = Brush("#9AA7B8"), FontSize = 10, Margin = new Thickness(23, 5, 0, 0) });
            }
            card.Child = stack;
            DisplayPanel.Children.Add(card);
        }
    }

    private void AddSettingLabel(string text) => SettingsPanel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(2, 9, 2, 3), Foreground = Brush("#AAB6C5"), FontSize = 12 });
    private static System.Windows.Media.Brush Brush(string color) => (System.Windows.Media.Brush)new BrushConverter().ConvertFromString(color)!;
    private static double ReadDouble(JsonNode? value, double fallback) => double.TryParse(value?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    private static bool ReadBool(JsonNode? value) => bool.TryParse(value?.ToString(), out var b) && b;

    private static List<string> GetFolderItems(WallpaperItem item, JsonObject prop)
    {
        try
        {
            var directory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(item.Path)!, prop["folder"]?.ToString() ?? ""));
            if (!Directory.Exists(directory)) return [];
            var filters = (prop["filter"]?.ToString() ?? "*.*").Split('|', StringSplitOptions.RemoveEmptyEntries);
            return Directory.EnumerateFiles(directory).Where(file => filters.Length == 0 || filters.Any(filter => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(filter, Path.GetFileName(file), true)))
                .Select(Path.GetFileName).Where(x => x is not null).Cast<string>().OrderBy(x => x).ToList();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error($"Could not load folder setting options for '{item.Title}'.", ex);
            return [];
        }
    }

    private void Commit(string key, JsonNode? value)
    {
        if (_selected is null) return;
        if (!_state.Values.TryGetValue(_selected.Id, out var saved)) _state.Values[_selected.Id] = saved = new(StringComparer.OrdinalIgnoreCase);
        saved[key] = value?.DeepClone();
        TrySaveState();
        _ = PublishPropertyAsync(key, value, _selected);
    }

    private async Task PublishPropertyAsync(string key, JsonNode? value, WallpaperItem item)
    {
        try { await _app.SetPropertyAsync(key, value, item); }
        catch (Exception ex) { DiagnosticLog.Error($"Could not send setting '{key}' to '{item.Title}'.", ex); }
    }

    private void LayoutCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LayoutCombo.SelectedItem is not ComboBoxItem selected) return;
        _state.LayoutMode = selected.Tag?.ToString() ?? "duplicate";
        BuildDisplayCards();
    }

    private void TrySaveState()
    {
        var selectedMode = _state.LayoutMode;
        try
        {
            _state.LayoutMode = _appliedLayoutMode;
            StateStore.Save(_state);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error("Could not save DeskScape settings.", ex);
            WpfMessageBox.Show(this, $"Settings are active for this session but could not be saved.\n\n{ex.Message}\n\nLog: {DiagnosticLog.PathOnDisk}",
                "Settings not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _state.LayoutMode = selectedMode; }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var previousMode = _appliedLayoutMode;
        var previousActivePath = _state.ActivePath;
        if (LayoutCombo.SelectedItem is ComboBoxItem layout) _state.LayoutMode = layout.Tag?.ToString() ?? "duplicate";
        if (_selected is not null && !_state.LayoutMode.Equals("per", StringComparison.OrdinalIgnoreCase)) _state.ActivePath = _selected.Path;
        try
        {
            await _app.ApplyLayoutAsync(_state, _displays);
            _appliedLayoutMode = _state.LayoutMode;
            TrySaveState();
            BuildDisplayCards();
        }
        catch (Exception ex)
        {
            _state.LayoutMode = previousMode;
            _state.ActivePath = previousActivePath;
            _loading = true;
            LayoutCombo.SelectedIndex = previousMode.ToLowerInvariant() switch { "span" => 1, "per" => 2, _ => 0 };
            _loading = false;
            WpfMessageBox.Show(this, $"{ex.Message}\n\nLog: {DiagnosticLog.PathOnDisk}", "Failed to apply layout", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ApplyToDisplay_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _selectedDisplay is null) return;
        var targetDisplay = _selectedDisplay;
        var selectedItem = _selected;
        var previousPath = _state.MonitorWallpapers.GetValueOrDefault(targetDisplay.Id);
        var hadPrevious = _state.MonitorWallpapers.ContainsKey(targetDisplay.Id);
        var previousActivePath = _state.ActivePath;
        _state.MonitorWallpapers[targetDisplay.Id] = selectedItem.Path;
        targetDisplay.WallpaperPath = selectedItem.Path;
        if (string.IsNullOrWhiteSpace(_state.ActivePath)) _state.ActivePath = selectedItem.Path;
        try
        {
            await _app.ApplyLayoutAsync(_state, _displays);
            _appliedLayoutMode = _state.LayoutMode;
            TrySaveState();
            BuildDisplayCards();
        }
        catch (Exception ex)
        {
            if (hadPrevious) _state.MonitorWallpapers[targetDisplay.Id] = previousPath!;
            else _state.MonitorWallpapers.Remove(targetDisplay.Id);
            targetDisplay.WallpaperPath = previousPath ?? previousActivePath;
            _state.ActivePath = previousActivePath;
            WpfMessageBox.Show(this, $"{ex.Message}\n\nLog: {DiagnosticLog.PathOnDisk}", "Failed to apply layout", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void AddMedia_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FilePicker { Title = "Select an image or video", Filter = "Images and videos|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.mp4;*.webm;*.wmv;*.avi;*.mov;*.m4v|All files|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        var item = WallpaperCatalog.FromFile(dialog.FileName);
        if (item is null) return;
        var targetDisplay = _selectedDisplay;
        var previousActivePath = _state.ActivePath;
        var previousMonitorPath = targetDisplay is null ? null : _state.MonitorWallpapers.GetValueOrDefault(targetDisplay.Id);
        var hadPreviousMonitorPath = targetDisplay is not null && _state.MonitorWallpapers.ContainsKey(targetDisplay.Id);
        _items.Add(item);
        SearchBox.Clear();
        _libraryView.Refresh();
        UpdateLibraryCount();
        WallpapersList.SelectedItem = item;
        if (_state.LayoutMode.Equals("per", StringComparison.OrdinalIgnoreCase) && targetDisplay is not null)
        {
            _state.MonitorWallpapers[targetDisplay.Id] = item.Path;
            targetDisplay.WallpaperPath = item.Path;
        }
        else _state.ActivePath = item.Path;
        try
        {
            await _app.ApplyLayoutAsync(_state, _displays);
            _appliedLayoutMode = _state.LayoutMode;
            TrySaveState();
            BuildDisplayCards();
        }
        catch (Exception ex)
        {
            _state.ActivePath = previousActivePath;
            if (targetDisplay is not null)
            {
                if (hadPreviousMonitorPath) _state.MonitorWallpapers[targetDisplay.Id] = previousMonitorPath!;
                else _state.MonitorWallpapers.Remove(targetDisplay.Id);
                targetDisplay.WallpaperPath = previousMonitorPath ?? previousActivePath;
            }
            WpfMessageBox.Show(this, $"{ex.Message}\n\nLog: {DiagnosticLog.PathOnDisk}", "Failed to apply layout", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (AllowClose) return;
        e.Cancel = true;
        Hide();
    }

}
