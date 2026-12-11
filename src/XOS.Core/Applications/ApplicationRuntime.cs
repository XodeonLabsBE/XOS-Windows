using System.Diagnostics;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.Core.Applications;

public enum PortableMode { NativePortable, Managed, StandardWindows }
public enum CompatibilityStatus { FullyPortable, MostlyPortable, PartiallyPortable, NotPortable }

public sealed record CompatibilityReport(CompatibilityStatus Status, string Summary, IReadOnlyList<string> Notes)
{
    public bool IsPortable => Status is CompatibilityStatus.FullyPortable or CompatibilityStatus.MostlyPortable;
    public override string ToString() => $"Status: {Status}\n{Summary}" + (Notes.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, Notes.Select(note => "- " + note)));
}

public sealed class CompatibilityAnalyzer(PortableLayout layout)
{
    public CompatibilityReport Analyze(string executablePath, PortableMode mode)
    {
        string executable;
        try { executable = PortablePathReference.Resolve(layout, executablePath); }
        catch (UnauthorizedAccessException ex) { return new CompatibilityReport(CompatibilityStatus.NotPortable, "Portable executable path is invalid", [ex.Message]); }
        if (!File.Exists(executable))
            return new CompatibilityReport(CompatibilityStatus.NotPortable, "Executable not found", ["Select an existing .exe file before registering this application."]);

        var insidePortableApps = executable.StartsWith(Path.Combine(layout.Root, "Apps", "Portable") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return mode switch
        {
            PortableMode.NativePortable when insidePortableApps => new CompatibilityReport(CompatibilityStatus.PartiallyPortable,
                "Portable candidate - vendor support is not verified",
                ["XOS found the executable under Apps/Portable.", "The application must be documented to store its own data alongside its files before it can be called portable.", "Some programs still write to Windows or require installation, services, drivers, or administrator access."]),
            PortableMode.NativePortable => new CompatibilityReport(CompatibilityStatus.NotPortable,
                "Portable mode needs an executable under Apps/Portable",
                ["Copy only applications that their publisher permits you to use portably."]),
            PortableMode.Managed => new CompatibilityReport(CompatibilityStatus.PartiallyPortable,
                "Managed mode redirects common app-data variables",
                ["XOS supplies portable APPDATA and LOCALAPPDATA paths when launching.", "Applications that use Windows Known Folders, services, drivers, registry data, or licensing services may ignore those variables or still write to the host."]),
            _ => new CompatibilityReport(CompatibilityStatus.NotPortable,
                "Standard Windows launch",
                ["The application runs with the current Windows user's permissions.", "Windows may write application data or logs to the host computer."])
        };
    }
}

public sealed class ApplicationLauncher(PortableLayout layout)
{
    public Process Start(PortableApplication application, string profileId)
    {
        var executable = PortablePathReference.Resolve(layout, application.ExecutablePath);
        if (!File.Exists(executable)) throw new FileNotFoundException($"Application '{application.DisplayName}' is no longer available at its saved path.", executable);
        if (new FileInfo(executable).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException("XOS cannot launch an executable that is a symbolic link.");

        PortableLayout.ValidateProfileId(profileId);
        var managed = Enum.TryParse<PortableMode>(application.PortableMode, ignoreCase: true, out var mode) && mode == PortableMode.Managed;
        var savedWorkingDirectory = string.IsNullOrWhiteSpace(application.WorkingDirectory)
            ? Path.GetDirectoryName(executable)!
            : PortablePathReference.Resolve(layout, application.WorkingDirectory);
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = application.Arguments,
            WorkingDirectory = Directory.Exists(savedWorkingDirectory) ? savedWorkingDirectory : Path.GetDirectoryName(executable)!,
            UseShellExecute = !managed
        };

        if (managed)
        {
            var appProfile = layout.GetProfilePath(profileId, "AppData", "Applications", application.Id);
            var roaming = Path.Combine(appProfile, "Roaming");
            var local = Path.Combine(appProfile, "Local");
            Directory.CreateDirectory(roaming);
            Directory.CreateDirectory(local);
            startInfo.Environment["APPDATA"] = roaming;
            startInfo.Environment["LOCALAPPDATA"] = local;
        }

        // UseShellExecute launches with the caller's existing Windows token; XOS never elevates silently.
        return Process.Start(startInfo) ?? throw new InvalidOperationException($"Windows did not start '{application.DisplayName}'.");
    }
}
