using System.Text.Json;
using System.Text.Json.Serialization;

namespace XOS.Core.Configuration;

public sealed class JsonConfigStore
{
    private readonly JsonSerializerOptions _options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public async Task<T> LoadAsync<T>(string path, T defaults, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            await SaveAsync(path, defaults, cancellationToken);
            return defaults;
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            return await JsonSerializer.DeserializeAsync<T>(stream, _options, cancellationToken)
                ?? throw new InvalidDataException($"The settings file '{Path.GetFileName(path)}' contains no data.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The settings file '{Path.GetFileName(path)}' is corrupted. The original file was left untouched.", ex);
        }
    }

    public async Task SaveAsync<T>(string path, T value, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("A settings file must have a parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var backup = path + ".bak";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, value, _options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
                File.Copy(path, backup, overwrite: true);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            throw;
        }
    }
}

public enum XosTheme { Dark, Light, Ocean, Forest, Rose }
public enum TaskbarAlignment { Center, Left }
public enum TaskbarPosition { Bottom, Top, Left, Right }
public enum WallpaperStyle { Fill, Fit, Stretch, Center, Tile }

public sealed record GeneralSettings
{
    public string ProfileName { get; init; } = "Default";
    public XosTheme Theme { get; init; } = XosTheme.Dark;
    public string AccentColor { get; init; } = "#35C6F4";
    public string WallpaperPath { get; init; } = string.Empty;
    public WallpaperStyle WallpaperStyle { get; init; } = WallpaperStyle.Fill;
    public string FontFamily { get; init; } = "Segoe UI";
    public int FontSize { get; init; } = 13;
    public bool ShowDesktopIcons { get; init; } = true;
    public bool Use24HourClock { get; init; } = true;
    public bool ShowDate { get; init; } = true;
    public bool ShowHostStatus { get; init; } = true;
    public bool StartInFullscreen { get; init; }
    public bool DockMagnification { get; init; }
    public bool ShowDockLabels { get; init; }
    public bool AnimationsEnabled { get; init; } = true;
    public bool ShowHiddenFiles { get; init; }
    public bool ConfirmDelete { get; init; } = true;
    public TaskbarPosition TaskbarPosition { get; init; } = TaskbarPosition.Bottom;
    public TaskbarAlignment TaskbarAlignment { get; init; } = TaskbarAlignment.Center;
    public int TaskbarIconSize { get; init; } = 36;
    public bool TaskbarAutoHide { get; init; }
    public double TaskbarOpacity { get; init; } = 0.88;
    public List<string> PinnedApplicationIds { get; init; } = [];
}

public sealed record DesktopSettings
{
    public int IconSize { get; init; } = 72;
    public string SortBy { get; init; } = "Name";
    public bool AutoArrangeIcons { get; init; }
    public List<DesktopShortcutSetting> Shortcuts { get; init; } = [];
    public Dictionary<string, WindowGeometry> WindowGeometry { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record WindowGeometry(double X, double Y, double Width, double Height);

public sealed record DesktopShortcutSetting
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; init; } = string.Empty;
    public string Target { get; init; } = string.Empty;
    public double X { get; init; }
    public double Y { get; init; }
    public string Kind { get; init; } = "file";
}
