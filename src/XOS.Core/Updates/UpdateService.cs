using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using XOS.Core.Storage;

namespace XOS.Core.Updates;

public sealed record UpdateFileRecord(string Path, long Size, string Sha256);
public sealed record UpdateManifest(string Product, int FormatVersion, string Version, DateTime CreatedUtc, IReadOnlyList<UpdateFileRecord> Files);
public sealed record StagedUpdate(string StagePath, string Version, int FileCount, long Size);
public sealed record UpdateInstallResult(string BackupPath, string Version, int UpdatedFiles);

public sealed class UpdateService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<StagedUpdate> StageAsync(StorageSession storage, string packagePath, string currentVersion, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath)) throw new FileNotFoundException("Choose an XOS update package (.zip).", packagePath);
        await using var packageStream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Read);
        var manifestEntry = archive.GetEntry("xos-update.json") ?? throw new InvalidDataException("The update package has no xos-update.json manifest.");
        UpdateManifest? manifest;
        await using (var stream = manifestEntry.Open()) manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(stream, JsonOptions, cancellationToken);
        ValidateManifest(manifest);
        if (!Version.TryParse(manifest!.Version, out var incoming) || !Version.TryParse(currentVersion, out var current) || incoming <= current)
            throw new InvalidDataException($"Update version '{manifest.Version}' is invalid or not newer than the installed version {currentVersion}.");

        var entries = archive.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
        if (entries.Count != manifest.Files.Count + 1) throw new InvalidDataException("The update package contains files that are not listed in its manifest.");
        var xosExe = false;
        long totalSize = 0;
        foreach (var file in manifest.Files)
        {
            if (!IsSafeSystemPath(file.Path) || !entries.TryGetValue(file.Path, out var entry)) throw new InvalidDataException($"An update file is missing or targets a protected path: {file.Path}");
            if (entry.Length != file.Size) throw new InvalidDataException($"Update file size does not match the manifest: {file.Path}");
            await using var source = entry.Open();
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken));
            if (!actualHash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Update file failed its SHA-256 check: {file.Path}");
            totalSize = checked(totalSize + file.Size);
            if (file.Path.Equals("XOS.exe", StringComparison.OrdinalIgnoreCase)) xosExe = true;
        }
        if (!xosExe || !entries.ContainsKey("xos-root.json")) throw new InvalidDataException("Update package is missing XOS.exe or its portable root marker.");
        var rootMarker = await ReadEntryAsync(entries["xos-root.json"], cancellationToken);
        using (var marker = JsonDocument.Parse(rootMarker))
        {
            if (!marker.RootElement.TryGetProperty("product", out var product) || product.GetString() != "XOS")
                throw new InvalidDataException("The update package root marker is invalid.");
        }

        var driveRoot = Path.GetPathRoot(storage.Layout.Root);
        if (driveRoot is not null)
        {
            var drive = new DriveInfo(driveRoot);
            if (drive.IsReady && drive.AvailableFreeSpace < totalSize + 16L * 1024 * 1024)
                throw new IOException($"Not enough free space to stage this update. It needs about {FormatSize(totalSize)} and the drive has {FormatSize(drive.AvailableFreeSpace)} free.");
        }

        var stage = storage.Layout.GetSystemPath("Updates", "staging", Guid.NewGuid().ToString("N"));
        EnsureNoReparsePoints(storage.Layout.Root, Path.GetRelativePath(storage.Layout.Root, stage));
        Directory.CreateDirectory(stage);
        EnsureNoReparsePoints(storage.Layout.Root, Path.GetRelativePath(storage.Layout.Root, stage));
        try
        {
            foreach (var file in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = GetStagePath(stage, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var source = entries[file.Path].Open();
                await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
                await source.CopyToAsync(target, cancellationToken);
            }
            var manifestPath = Path.Combine(stage, "xos-update.json");
            await File.WriteAllBytesAsync(manifestPath, await ReadEntryAsync(manifestEntry, cancellationToken), cancellationToken);
            return new StagedUpdate(stage, manifest.Version, manifest.Files.Count, totalSize);
        }
        catch
        {
            try { Directory.Delete(stage, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    public async Task<UpdateInstallResult> InstallStagedAsync(string portableRoot, string stagePath, CancellationToken cancellationToken = default)
    {
        var root = PortableRootLocator.Resolve(portableRoot, portableRoot);
        var layout = new PortableLayout(root);
        var safeStage = Path.GetFullPath(stagePath);
        var expectedStageRoot = layout.GetSystemPath("Updates", "staging");
        EnsureUnder(safeStage, expectedStageRoot);
        if (!Directory.Exists(safeStage)) throw new DirectoryNotFoundException("The staged XOS update folder is missing.");
        EnsureNoReparsePoints(root, Path.GetRelativePath(root, safeStage));
        var manifestPath = Path.Combine(safeStage, "xos-update.json");
        if (!File.Exists(manifestPath)) throw new InvalidDataException("The staged update manifest is missing.");
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken), JsonOptions);
        ValidateManifest(manifest);

        long required = 8L * 1024 * 1024;
        foreach (var file in manifest!.Files)
        {
            if (!IsSafeSystemPath(file.Path)) throw new InvalidDataException($"Update targets a protected path: {file.Path}");
            var source = GetStagePath(safeStage, file.Path);
            if (!File.Exists(source)) throw new FileNotFoundException($"Staged update file is missing: {file.Path}", source);
            EnsureNoReparsePoints(root, Path.GetRelativePath(root, source));
            var info = new FileInfo(source);
            if (info.Length != file.Size || !(await HashFileAsync(source, cancellationToken)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Staged update file failed its integrity check: {file.Path}");
            var target = GetStagePath(root, file.Path);
            EnsureNoReparsePoints(root, Path.GetRelativePath(root, target));
            if (File.Exists(target)) required += new FileInfo(target).Length;
        }
        var driveRoot = Path.GetPathRoot(root);
        if (driveRoot is not null)
        {
            var drive = new DriveInfo(driveRoot);
            if (drive.IsReady && drive.AvailableFreeSpace < required)
                throw new IOException("There is not enough free space to make a rollback copy of the current XOS files.");
        }

        var backupPath = layout.GetRootPath("Backups", "updates", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        EnsureNoReparsePoints(root, Path.GetRelativePath(root, backupPath));
        Directory.CreateDirectory(backupPath);
        var previousFiles = new List<(string Target, string? Backup)>();
        try
        {
            foreach (var file in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = GetStagePath(safeStage, file.Path);
                var target = GetStagePath(root, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string? previous = null;
                if (File.Exists(target))
                {
                    previous = GetStagePath(backupPath, file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                    File.Copy(target, previous, overwrite: false);
                }
                previousFiles.Add((target, previous));
                var temporary = target + ".xos-update-" + Guid.NewGuid().ToString("N");
                try
                {
                    await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true))
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                        await input.CopyToAsync(output, cancellationToken);
                    File.Move(temporary, target, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                if (!(await HashFileAsync(target, cancellationToken)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Installed file failed its integrity check: {file.Path}");
            }
            _ = PortableRootLocator.Resolve(root, root);
            return new UpdateInstallResult(backupPath, manifest.Version, manifest.Files.Count);
        }
        catch (Exception installError)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var previous in previousFiles.AsEnumerable().Reverse())
            {
                try
                {
                    if (previous.Backup is not null) File.Copy(previous.Backup, previous.Target, overwrite: true);
                    else if (File.Exists(previous.Target)) File.Delete(previous.Target);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            }
            if (rollbackErrors.Count > 0) throw new AggregateException("XOS update failed and rollback was incomplete. Keep the rollback files in Backups/updates and inspect Logs.", [installError, .. rollbackErrors]);
            throw new IOException("XOS update failed. The previous system files were restored from a rollback copy.", installError);
        }
    }

    public static bool IsSafeSystemPath(string path)
    {
        if (!IsSafeRelativePath(path)) return false;
        var normalized = path.Replace('\\', '/');
        var first = normalized.Split('/')[0];
        if (first.Equals("UserData", StringComparison.OrdinalIgnoreCase) || first.Equals("PersonalFiles", StringComparison.OrdinalIgnoreCase) ||
            first.Equals("Apps", StringComparison.OrdinalIgnoreCase) || first.Equals("Backups", StringComparison.OrdinalIgnoreCase) ||
            first.Equals("Logs", StringComparison.OrdinalIgnoreCase)) return false;
        if (normalized.StartsWith("XOS-System/Data/", StringComparison.OrdinalIgnoreCase) || normalized.StartsWith("XOS-System/Config/", StringComparison.OrdinalIgnoreCase)) return false;
        if (normalized.StartsWith("XOS-System/Core/Updater/", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static void ValidateManifest(UpdateManifest? manifest)
    {
        if (manifest is null || manifest.Product != "XOS" || manifest.FormatVersion != 1 || string.IsNullOrWhiteSpace(manifest.Version) || manifest.Files is null || manifest.Files.Count is 0 or > 100_000)
            throw new InvalidDataException("The XOS update manifest is invalid or unsupported.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!IsSafeSystemPath(file.Path) || file.Size < 0 || string.IsNullOrWhiteSpace(file.Sha256) || !paths.Add(file.Path))
                throw new InvalidDataException($"The update manifest contains an invalid or duplicate path: {file.Path}");
        }
    }

    private static string GetStagePath(string basePath, string relativePath)
    {
        var path = Path.GetFullPath(Path.Combine(basePath, relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
        EnsureUnder(path, basePath);
        return path;
    }

    private static bool IsSafeRelativePath(string path) =>
        !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) && !path.Contains(':') &&
        !path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(part => part is "." or "..");

    private static void EnsureUnder(string path, string parent)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!full.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The update path resolves outside its staging or XOS root folder.");
    }

    private static void EnsureNoReparsePoints(string root, string relativePath)
    {
        var current = Path.GetFullPath(root);
        foreach (var part in relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo? info = Directory.Exists(current) ? new DirectoryInfo(current) : File.Exists(current) ? new FileInfo(current) : null;
            if (info?.Attributes.HasFlag(FileAttributes.ReparsePoint) == true)
                throw new UnauthorizedAccessException("XOS cannot follow a symbolic link or junction while staging or installing an update.");
        }
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        return memory.ToArray();
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"]; double value = bytes; var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }
}
