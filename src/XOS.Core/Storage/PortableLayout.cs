using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XOS.Core.Storage;

public sealed class PortableLayout
{
    private static readonly string[] SystemFolders =
    [
        "XOS-System/Core", "XOS-System/Desktop", "XOS-System/Explorer",
        "XOS-System/StartMenu", "XOS-System/Taskbar", "XOS-System/Settings",
        "XOS-System/Browser", "XOS-System/Themes", "XOS-System/Resources",
        "XOS-System/Libraries", "XOS-System/Data", "XOS-System/Config",
        "Apps/Installed", "Apps/Portable", "Apps/Shortcuts", "Backups", "Logs"
    ];

    private static readonly string[] ProfileFolders =
    [
        "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos",
        "PersonalFiles", "AppData", "BrowserData", "Accounts", "Settings"
    ];

    public PortableLayout(string root)
    {
        Root = Path.GetFullPath(root);
        DatabasePath = GetSystemPath("Data", "xos.db");
    }

    public string Root { get; }
    public string DatabasePath { get; }

    public string GetSystemPath(params string[] parts) => CombineUnderRoot("XOS-System", parts);
    public string GetRootPath(params string[] parts) => CombineUnderRoot(string.Empty, parts);

    public string GetProfilePath(string profileId, params string[] parts)
    {
        ValidateProfileId(profileId);
        var relative = Path.Combine("UserData", profileId);
        return CombineUnderRoot(relative, parts);
    }

    public void EnsureSystemDirectories()
    {
        foreach (var folder in SystemFolders)
            Directory.CreateDirectory(GetRootPath(folder));
    }

    public void EnsureProfileDirectories(string profileId)
    {
        ValidateProfileId(profileId);
        foreach (var folder in ProfileFolders)
            Directory.CreateDirectory(GetProfilePath(profileId, folder));
    }

    public string GetProfileLocation(string profileId, string location)
    {
        var normalized = location.Trim().ToLowerInvariant() switch
        {
            "desktop" => "Desktop",
            "documents" => "Documents",
            "downloads" => "Downloads",
            "pictures" => "Pictures",
            "music" => "Music",
            "videos" => "Videos",
            "personalfiles" => "PersonalFiles",
            "appdata" => "AppData",
            "browserdata" => "BrowserData",
            "accounts" => "Accounts",
            "settings" => "Settings",
            _ => throw new ArgumentOutOfRangeException(nameof(location), "Unknown XOS profile location.")
        };
        return GetProfilePath(profileId, normalized);
    }

    public static void ValidateProfileId(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || !Regex.IsMatch(profileId, "^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant))
            throw new ArgumentException("Profile IDs must contain only letters, numbers, underscores, and hyphens.", nameof(profileId));
    }

    private string CombineUnderRoot(string first, IEnumerable<string> rest)
    {
        var parts = string.IsNullOrEmpty(first) ? rest : new[] { first }.Concat(rest);
        var candidate = Path.GetFullPath(parts.Aggregate(Root, (current, part) => Path.Combine(current, part)));
        var prefix = Root.EndsWith(Path.DirectorySeparatorChar) ? Root : Root + Path.DirectorySeparatorChar;
        if (!candidate.Equals(Root, StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The requested path resolves outside the XOS portable root.");
        return candidate;
    }
}

public sealed record RootMarker(string Product, string FormatVersion);

public static class PortableRootLocator
{
    public const string MarkerFileName = "xos-root.json";

    public static string Resolve(string? commandLineRoot, string applicationDirectory)
    {
        var appRoot = Path.GetFullPath(applicationDirectory);
        var requested = string.IsNullOrWhiteSpace(commandLineRoot) ? appRoot : Path.GetFullPath(commandLineRoot);
        if (!SamePath(requested, appRoot))
            throw new InvalidOperationException("The portable root must be the same folder that contains the running XOS executable.");

        var markerPath = Path.Combine(requested, MarkerFileName);
        var executablePath = Path.Combine(requested, "XOS.exe");
        var systemPath = Path.Combine(requested, "XOS-System");
        if (!File.Exists(markerPath) || !File.Exists(executablePath) || !Directory.Exists(systemPath))
            throw new InvalidOperationException("This folder is not a complete XOS portable root. Check xos-root.json, XOS.exe, and XOS-System.");

        try
        {
            var marker = JsonSerializer.Deserialize<RootMarker>(File.ReadAllText(markerPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (marker is null || marker.Product != "XOS" || marker.FormatVersion != "1")
                throw new InvalidOperationException("The XOS root marker is invalid or uses an unsupported format.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The XOS root marker is unreadable. Restore it from the release package.", ex);
        }

        return requested;
    }

    private static bool SamePath(string first, string second) =>
        first.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Equals(second.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
}

public sealed class InstanceGate : IDisposable
{
    private readonly Mutex _mutex;
    private bool _ownsMutex;

    private InstanceGate(Mutex mutex, bool ownsMutex)
    {
        _mutex = mutex;
        _ownsMutex = ownsMutex;
    }

    public bool IsPrimaryInstance => _ownsMutex;

    public static InstanceGate TryAcquire(string portableRoot)
    {
        var normalized = Path.GetFullPath(portableRoot).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..20];
        var mutex = new Mutex(initiallyOwned: true, $"Local\\XOS_{hash}", out var createdNew);
        return new InstanceGate(mutex, createdNew);
    }

    public void Dispose()
    {
        if (_ownsMutex)
        {
            _ownsMutex = false;
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _mutex.Dispose();
    }
}
