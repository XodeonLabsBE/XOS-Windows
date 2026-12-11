using System.Diagnostics;
using XOS.Core.Storage;

namespace XOS.Core.Explorer;

public sealed record FileEntry(string Name, string FullPath, bool IsDirectory, long Size, DateTime ModifiedUtc, string Extension, bool IsHidden)
{
    public string Type => IsDirectory ? "Folder" : string.IsNullOrEmpty(Extension) ? "File" : $"{Extension.TrimStart('.').ToUpperInvariant()} file";
    public string SizeText => IsDirectory ? string.Empty : FormatSize(Size);

    private static string FormatSize(long size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = size;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }
}

public sealed class PortableFileService(PortableLayout layout, string? protectedProfileId = null)
{
    public string Root => layout.Root;

    public bool IsWithinRoot(string path)
    {
        var full = Path.GetFullPath(path);
        return IsSameOrChild(full, layout.Root);
    }

    public Task<IReadOnlyList<FileEntry>> ListDirectoryAsync(string directory, bool showHidden, string sortBy = "Name", bool descending = false, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<FileEntry>>(() =>
        {
            var safeDirectory = EnsureSafePath(directory);
            if (!Directory.Exists(safeDirectory)) throw new DirectoryNotFoundException($"Folder not found: {safeDirectory}");
            var results = new List<FileEntry>();
            foreach (var path in Directory.EnumerateFileSystemEntries(safeDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                var hidden = (attributes & FileAttributes.Hidden) != 0;
                if (!showHidden && hidden) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    var directoryInfo = new DirectoryInfo(path);
                    results.Add(new FileEntry(directoryInfo.Name, directoryInfo.FullName, true, 0, directoryInfo.LastWriteTimeUtc, string.Empty, hidden));
                }
                else
                {
                    var fileInfo = new FileInfo(path);
                    results.Add(new FileEntry(fileInfo.Name, fileInfo.FullName, false, fileInfo.Length, fileInfo.LastWriteTimeUtc, fileInfo.Extension, hidden));
                }
            }
            IOrderedEnumerable<FileEntry> ordered = sortBy.ToLowerInvariant() switch
            {
                "size" => results.OrderBy(item => item.IsDirectory ? -1 : item.Size),
                "type" => results.OrderBy(item => item.Type, StringComparer.CurrentCultureIgnoreCase),
                "modified" => results.OrderBy(item => item.ModifiedUtc),
                _ => results.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            };
            if (descending) ordered = ordered.Reverse().OrderBy(item => item.IsDirectory ? 0 : 1);
            return ordered.ToArray();
        }, cancellationToken);

    public Task<IReadOnlyList<FileEntry>> SearchProfileAsync(string profileId, string query, bool showHidden, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<FileEntry>>(() =>
        {
            var roots = new[]
            {
                layout.GetProfileLocation(profileId, "documents"),
                layout.GetProfileLocation(profileId, "desktop"),
                layout.GetProfileLocation(profileId, "downloads"),
                layout.GetProfileLocation(profileId, "pictures"),
                layout.GetProfileLocation(profileId, "personalfiles"),
                layout.GetRootPath("PersonalFiles")
            };
            var results = new List<FileEntry>();
            var needle = query.Trim();
            if (needle.Length < 1) return results;
            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.TryPop(out var folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IEnumerable<string> entries;
                    try { entries = Directory.EnumerateFileSystemEntries(folder); }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    foreach (var path in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        FileAttributes attributes;
                        try { attributes = File.GetAttributes(path); }
                        catch (IOException) { continue; }
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (!showHidden && (attributes & FileAttributes.Hidden) != 0) continue;
                        var isDirectory = (attributes & FileAttributes.Directory) != 0;
                        if (isDirectory) pending.Push(path);
                        if (!Path.GetFileName(path).Contains(needle, StringComparison.CurrentCultureIgnoreCase)) continue;
                        if (isDirectory)
                        {
                            var info = new DirectoryInfo(path);
                            results.Add(new FileEntry(info.Name, info.FullName, true, 0, info.LastWriteTimeUtc, string.Empty, (attributes & FileAttributes.Hidden) != 0));
                        }
                        else
                        {
                            var info = new FileInfo(path);
                            results.Add(new FileEntry(info.Name, info.FullName, false, info.Length, info.LastWriteTimeUtc, info.Extension, (attributes & FileAttributes.Hidden) != 0));
                        }
                        if (results.Count == 250) return results;
                    }
                }
            }
            return results;
        }, cancellationToken);

    public string CreateFolder(string parent, string name)
    {
        var destination = MakeChildPath(parent, name);
        EnsureEditable(destination);
        Directory.CreateDirectory(destination);
        return destination;
    }

    public string CreateTextFile(string parent, string name)
    {
        var fileName = Path.HasExtension(name) ? name : name + ".txt";
        var destination = MakeChildPath(parent, fileName);
        EnsureEditable(destination);
        using (new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        return destination;
    }

    public string Rename(string path, string newName)
    {
        var source = EnsureSafePath(path);
        EnsureEditable(source);
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName is "." or "..")
            throw new ArgumentException("Enter a valid file or folder name.", nameof(newName));
        var destination = Path.Combine(Path.GetDirectoryName(source)!, newName.Trim());
        EnsureSafePath(destination);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("An item with that name already exists.");
        if (Directory.Exists(source)) Directory.Move(source, destination); else File.Move(source, destination);
        return destination;
    }

    public async Task CopyAsync(string sourcePath, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        var source = EnsureSafePath(sourcePath);
        var destinationRoot = EnsureSafePath(destinationDirectory);
        EnsureEditable(destinationRoot);
        if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("The selected item no longer exists.", source);
        if (Directory.Exists(source) && IsSameOrChild(destinationRoot, source)) throw new IOException("A folder cannot be copied into itself or one of its subfolders.");
        var destination = Path.Combine(destinationRoot, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)));
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("An item with that name already exists in the destination folder.");
        if (File.Exists(source))
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await input.CopyToAsync(output, cancellationToken);
            return;
        }
        await CopyDirectoryAsync(source, destination, cancellationToken);
    }

    public void Move(string sourcePath, string destinationDirectory)
    {
        var source = EnsureSafePath(sourcePath);
        var destinationRoot = EnsureSafePath(destinationDirectory);
        EnsureEditable(source);
        EnsureEditable(destinationRoot);
        if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("The selected item no longer exists.", source);
        if (Directory.Exists(source) && IsSameOrChild(destinationRoot, source)) throw new IOException("A folder cannot be moved into itself or one of its subfolders.");
        var destination = Path.Combine(destinationRoot, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)));
        EnsureSafePath(destination);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("An item with that name already exists in the destination folder.");
        if (Directory.Exists(source)) Directory.Move(source, destination); else File.Move(source, destination);
    }

    public void Delete(string path)
    {
        var safe = EnsureSafePath(path);
        EnsureEditable(safe);
        if (Directory.Exists(safe)) Directory.Delete(safe, recursive: true);
        else if (File.Exists(safe)) File.Delete(safe);
        else throw new FileNotFoundException("The selected item no longer exists.", safe);
    }

    public void Open(string path)
    {
        var safe = EnsureSafePath(path);
        if (!File.Exists(safe) && !Directory.Exists(safe)) throw new FileNotFoundException("The selected item no longer exists.", safe);
        if (Directory.Exists(safe)) throw new InvalidOperationException("Open folders inside XOS Explorer.");
        Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true });
    }

    public string EnsureSafePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = layout.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!IsSameOrChild(fullPath, root)) throw new UnauthorizedAccessException("This path is outside the XOS portable drive.");

        // Check every existing path component so a junction inside the USB cannot redirect operations onto the host PC.
        var relative = Path.GetRelativePath(root, fullPath);
        var current = root;
        foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo? info = Directory.Exists(current) ? new DirectoryInfo(current) : File.Exists(current) ? new FileInfo(current) : null;
            if (info?.Attributes.HasFlag(FileAttributes.ReparsePoint) == true)
                throw new UnauthorizedAccessException("XOS does not follow symbolic links or junctions on a portable drive.");
        }
        return fullPath;
    }

    public bool IsEditable(string path)
    {
        var safe = EnsureSafePath(path);
        var userData = layout.GetRootPath("UserData");
        var personal = layout.GetRootPath("PersonalFiles");
        var apps = layout.GetRootPath("Apps");
        return IsSameOrChild(safe, userData) || IsSameOrChild(safe, personal) || IsSameOrChild(safe, apps);
    }

    private string MakeChildPath(string parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new ArgumentException("Enter a valid name.", nameof(name));
        var destination = EnsureSafePath(Path.Combine(parent, name.Trim()));
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("An item with that name already exists.");
        return destination;
    }

    private void EnsureEditable(string path)
    {
        if (!IsEditable(path)) throw new UnauthorizedAccessException("This XOS folder is read-only. Personal files and profile folders can be changed here.");
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.Equals(layout.GetRootPath("UserData"), StringComparison.OrdinalIgnoreCase) ||
            protectedProfileId is not null && full.Equals(layout.GetProfilePath(protectedProfileId), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("This folder contains XOS profile data and cannot be removed as one item. Manage its contents instead.");
    }

    private static bool IsSameOrChild(string path, string parent)
    {
        var candidate = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var basePath = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return candidate.Equals(basePath, StringComparison.OrdinalIgnoreCase) || candidate.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task CopyDirectoryAsync(string source, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var target = Path.Combine(destination, Path.GetFileName(file));
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await input.CopyToAsync(output, cancellationToken);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            await CopyDirectoryAsync(directory, Path.Combine(destination, Path.GetFileName(directory)), cancellationToken);
        }
    }
}
