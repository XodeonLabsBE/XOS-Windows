namespace XOS.Core.Storage;

public static class PortablePathReference
{
    private const string Prefix = "$XOS$/";

    public static string Store(PortableLayout layout, string path)
    {
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(layout.Root, full);
        if (relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative))
        {
            var safe = new PortableFilePathGuard(layout).Validate(full);
            return Prefix + Path.GetRelativePath(layout.Root, safe).Replace('\\', '/');
        }
        return full;
    }

    public static string Resolve(PortableLayout layout, string reference)
    {
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal)) return Path.GetFullPath(reference);
        var parts = reference[Prefix.Length..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var path = layout.GetRootPath(parts);
        return new PortableFilePathGuard(layout).Validate(path);
    }

    public static bool IsPortableReference(string reference) => reference.StartsWith(Prefix, StringComparison.Ordinal);

    private sealed class PortableFilePathGuard(PortableLayout layout)
    {
        public string Validate(string path)
        {
            var safe = Path.GetFullPath(path);
            var prefix = layout.Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!safe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !safe.Equals(layout.Root, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("The portable path resolves outside the XOS root.");
            var relative = Path.GetRelativePath(layout.Root, safe);
            var current = layout.Root;
            foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                FileSystemInfo? info = Directory.Exists(current) ? new DirectoryInfo(current) : File.Exists(current) ? new FileInfo(current) : null;
                if (info?.Attributes.HasFlag(FileAttributes.ReparsePoint) == true)
                    throw new UnauthorizedAccessException("XOS cannot follow a symbolic link or junction in a portable path.");
            }
            return safe;
        }
    }
}
