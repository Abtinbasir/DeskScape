using System.Text.Json.Nodes;
using System.IO;

namespace DeskScape;

public enum WallpaperKind { Html, Image, Video }

public sealed class WallpaperItem
{
    public required string Path { get; init; }
    public required string Title { get; init; }
    public required WallpaperKind Kind { get; init; }
    public string? PropertiesPath { get; init; }
    public string? ThumbnailPath { get; init; }
    public bool UseSystemInformation { get; init; }
    public JsonObject Properties { get; init; } = new();
    public string Id => Path;
}

public static class WallpaperCatalog
{
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".webm", ".wmv", ".avi", ".mov", ".m4v" };

    public static WallpaperItem? FromFile(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        var kind = Images.Contains(ext) ? WallpaperKind.Image
            : Videos.Contains(ext) ? WallpaperKind.Video
            : ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ? WallpaperKind.Html
            : (WallpaperKind?)null;
        if (kind is null || !File.Exists(path)) return null;

        var folder = System.IO.Path.GetDirectoryName(path)!;
        var infoPath = System.IO.Path.Combine(folder, "LivelyInfo.json");
        var propsPath = System.IO.Path.Combine(folder, "LivelyProperties.json");
        string title = System.IO.Path.GetFileNameWithoutExtension(path);
        string? thumbnailPath = null;
        var useSystemInformation = false;
        if (File.Exists(infoPath))
        {
            try
            {
                var info = JsonNode.Parse(File.ReadAllText(infoPath));
                title = info?["Title"]?.GetValue<string>() ?? title;
                var thumbnail = info?["Thumbnail"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(thumbnail)) thumbnailPath = System.IO.Path.Combine(folder, thumbnail);
                var arguments = info?["Arguments"]?.ToString() ?? "";
                useSystemInformation = arguments.Contains("--system-information", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
        }
        if (thumbnailPath is null || !File.Exists(thumbnailPath))
        {
            var candidate = System.IO.Path.Combine(folder, "thumbnail.jpg");
            if (!File.Exists(candidate)) candidate = System.IO.Path.Combine(folder, "lively_t.jpg");
            if (File.Exists(candidate)) thumbnailPath = candidate;
        }
        JsonObject properties = new();
        if (kind == WallpaperKind.Html && File.Exists(propsPath))
        {
            try { properties = JsonNode.Parse(File.ReadAllText(propsPath)) as JsonObject ?? new JsonObject(); }
            catch { }
        }
        return new WallpaperItem { Path = System.IO.Path.GetFullPath(path), Title = title, Kind = kind.Value,
            PropertiesPath = kind == WallpaperKind.Html && File.Exists(propsPath) ? propsPath : null,
            ThumbnailPath = thumbnailPath, Properties = properties, UseSystemInformation = useSystemInformation };
    }

    public static List<WallpaperItem> LoadLibrary(string root)
    {
        if (!Directory.Exists(root)) return [];
        var result = new List<WallpaperItem>();
        foreach (var metadata in Directory.EnumerateFiles(root, "LivelyInfo.json", SearchOption.AllDirectories))
        {
            try
            {
                var info = JsonNode.Parse(File.ReadAllText(metadata));
                var folder = System.IO.Path.GetDirectoryName(metadata)!;
                var fileName = info?["FileName"]?.GetValue<string>();
                var path = !string.IsNullOrWhiteSpace(fileName)
                    ? System.IO.Path.Combine(folder, fileName)
                    : System.IO.Path.Combine(folder, "index.html");
                if (!File.Exists(path)) path = Directory.EnumerateFiles(folder, "*.html").FirstOrDefault() ?? "";
                var item = path.Length > 0 ? FromFile(path) : null;
                if (item is not null) result.Add(item);
            }
            catch { }
        }
        return result.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

public sealed class SavedState
{
    public string LibraryPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Packages", "12030rocksdanister.LivelyWallpaper_97hta09mmv6hy", "LocalCache", "Local", "Lively Wallpaper", "Library", "wallpapers");
    public string? ActivePath { get; set; }
    public string LayoutMode { get; set; } = "duplicate";
    public Dictionary<string, string> MonitorWallpapers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Dictionary<string, JsonNode?>> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class DisplayAssignment
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BoundsText { get; init; }
    public required System.Drawing.Rectangle Bounds { get; init; }
    public required bool IsPrimary { get; init; }
    public string? WallpaperPath { get; set; }
}

public static class StateStore
{
    private static readonly string FilePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskScape", "state.json");

    public static SavedState Load()
    {
        try { if (File.Exists(FilePath)) return System.Text.Json.JsonSerializer.Deserialize<SavedState>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    public static void Save(SavedState state)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(state, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
