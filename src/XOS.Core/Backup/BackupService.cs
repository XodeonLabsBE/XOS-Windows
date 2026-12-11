using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using XOS.Core.Applications;
using XOS.Core.Configuration;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.Core.Backup;

public sealed record BackupFileRecord(string Path, long Size, string Sha256);
public sealed record BackupManifest(string Product, int FormatVersion, string XosVersion, DateTime CreatedUtc, IReadOnlyList<BackupFileRecord> Files);
public sealed record BackupProfileMetadata(XosProfile Profile, IReadOnlyList<PortableApplication> Applications, IReadOnlyList<BrowserBookmark> Bookmarks);
public sealed record BackupMetadata(IReadOnlyList<BackupProfileMetadata> Profiles);
public sealed record BackupResult(string ArchivePath, int FileCount, long SourceBytes);
public sealed record BackupValidation(bool IsValid, string Summary, BackupManifest? Manifest = null);
public sealed record RestoreResult(XosProfile Profile, int RestoredApplications, int SkippedApplications, int RestoredFiles);

public sealed class BackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<BackupResult> CreateAsync(StorageSession storage, CancellationToken cancellationToken = default)
    {
        var layout = storage.Layout;
        var backupDirectory = layout.GetRootPath("Backups");
        Directory.CreateDirectory(backupDirectory);
        var stagingDatabase = Path.Combine(backupDirectory, ".snapshot-" + Guid.NewGuid().ToString("N") + ".db");
        var archivePath = Path.Combine(backupDirectory, $"xos-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip");
        if (File.Exists(archivePath)) archivePath = Path.Combine(backupDirectory, $"xos-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
        var temporaryArchive = archivePath + ".tmp";
        try
        {
            await CreateDatabaseSnapshotAsync(storage, stagingDatabase, cancellationToken);
            var inputs = EnumerateBackupFiles(layout).ToList();
            inputs.Add(new BackupFileInput("XOS-System/Data/xos.db", stagingDatabase, null));
            var profiles = new List<BackupProfileMetadata>();
            foreach (var profile in await storage.Profiles.GetAllAsync(cancellationToken))
            {
                profiles.Add(new BackupProfileMetadata(
                    profile,
                    await storage.Profiles.GetApplicationsAsync(profile.Id, cancellationToken),
                    await storage.Profiles.GetBookmarksAsync(profile.Id, cancellationToken)));
            }
            var metadataBytes = JsonSerializer.SerializeToUtf8Bytes(new BackupMetadata(profiles), JsonOptions);
            inputs.Add(new BackupFileInput("backup-metadata.json", null, metadataBytes));

            long totalBytes = inputs.Sum(input => input.Bytes?.LongLength ?? new FileInfo(input.SourcePath!).Length);
            var driveRoot = Path.GetPathRoot(layout.Root);
            if (driveRoot is not null)
            {
                var drive = new DriveInfo(driveRoot);
                if (drive.IsReady && drive.AvailableFreeSpace < totalBytes + 8L * 1024 * 1024)
                    throw new IOException($"Not enough free space for a complete XOS backup. The source data is about {FormatSize(totalBytes)} and this drive has {FormatSize(drive.AvailableFreeSpace)} free.");
            }

            var records = new List<BackupFileRecord>(inputs.Count);
            await using (var output = new FileStream(temporaryArchive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, useAsync: true))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var input in inputs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var hash = input.Bytes is not null ? Convert.ToHexString(SHA256.HashData(input.Bytes)) : await HashFileAsync(input.SourcePath!, cancellationToken);
                    var size = input.Bytes?.LongLength ?? new FileInfo(input.SourcePath!).Length;
                    records.Add(new BackupFileRecord(input.ArchivePath, size, hash));
                    var entry = archive.CreateEntry(input.ArchivePath, CompressionLevel.Optimal);
                    await using var target = entry.Open();
                    if (input.Bytes is not null) await target.WriteAsync(input.Bytes, cancellationToken);
                    else
                    {
                        await using var source = new FileStream(input.SourcePath!, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
                        await source.CopyToAsync(target, cancellationToken);
                    }
                }
                var version = typeof(BackupService).Assembly.GetName().Version?.ToString(3) ?? "0.1.1";
                var manifest = new BackupManifest("XOS", 1, version, DateTime.UtcNow, records);
                var manifestEntry = archive.CreateEntry("xos-backup.json", CompressionLevel.Optimal);
                await using var manifestStream = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions, cancellationToken);
            }
            File.Move(temporaryArchive, archivePath, overwrite: false);
            return new BackupResult(archivePath, inputs.Count, totalBytes);
        }
        catch
        {
            if (File.Exists(temporaryArchive)) File.Delete(temporaryArchive);
            throw;
        }
        finally
        {
            if (File.Exists(stagingDatabase)) File.Delete(stagingDatabase);
        }
    }

    public async Task<BackupValidation> ValidateAsync(string archivePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(archivePath)) return new BackupValidation(false, "Backup file not found.");
        try
        {
            await using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
            using var archive = new ZipArchive(input, ZipArchiveMode.Read);
            var manifestEntries = archive.Entries.Where(entry => entry.FullName == "xos-backup.json").ToArray();
            if (manifestEntries.Length != 1) return new BackupValidation(false, "Backup manifest is missing or duplicated.");
            BackupManifest? manifest;
            await using (var stream = manifestEntries[0].Open())
                manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(stream, JsonOptions, cancellationToken);
            if (manifest is null || manifest.Product != "XOS" || manifest.FormatVersion != 1)
                return new BackupValidation(false, "This file is not a supported XOS backup.");
            if (manifest.Files.Count is 0 or > 100_000) return new BackupValidation(false, "Backup file list is empty or outside the supported size.");

            var archiveEntries = archive.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            foreach (var record in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsSafeArchivePath(record.Path) || !archiveEntries.TryGetValue(record.Path, out var entry))
                    return new BackupValidation(false, $"A backup entry is missing or unsafe: {record.Path}");
                if (entry.Length != record.Size) return new BackupValidation(false, $"A backup file has the wrong size: {record.Path}");
                await using var stream = entry.Open();
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
                if (!hash.Equals(record.Sha256, StringComparison.OrdinalIgnoreCase))
                    return new BackupValidation(false, $"A backup file failed its SHA-256 check: {record.Path}");
            }
            return new BackupValidation(true, $"Backup verified: {manifest.Files.Count} files, created {manifest.CreatedUtc.ToLocalTime():g}.", manifest);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return new BackupValidation(false, "Backup could not be verified: " + ex.Message);
        }
    }

    public async Task<RestoreResult> RestoreAsNewProfileAsync(StorageSession storage, string archivePath, string sourceProfileId, string newProfileName, CancellationToken cancellationToken = default)
    {
        var validation = await ValidateAsync(archivePath, cancellationToken);
        if (!validation.IsValid || validation.Manifest is null) throw new InvalidDataException(validation.Summary);
        await using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var metadataEntry = archive.GetEntry("backup-metadata.json") ?? throw new InvalidDataException("Backup profile metadata is missing.");
        BackupMetadata? metadata;
        await using (var stream = metadataEntry.Open()) metadata = await JsonSerializer.DeserializeAsync<BackupMetadata>(stream, JsonOptions, cancellationToken);
        var sourceProfile = metadata?.Profiles.FirstOrDefault(profile => profile.Profile.Id == sourceProfileId)
            ?? throw new InvalidDataException("The selected profile is not present in the backup.");
        PortableLayout.ValidateProfileId(sourceProfileId);

        var selectedProfilePrefix = $"UserData/{sourceProfileId}/";
        var sourceFiles = validation.Manifest.Files.Where(file =>
            file.Path.StartsWith(selectedProfilePrefix, StringComparison.OrdinalIgnoreCase) ||
            file.Path.StartsWith("Apps/", StringComparison.OrdinalIgnoreCase) ||
            file.Path.StartsWith("PersonalFiles/", StringComparison.OrdinalIgnoreCase)).ToArray();
        var neededBytes = sourceFiles.Sum(file => file.Size);
        var driveRoot = Path.GetPathRoot(storage.Layout.Root);
        if (driveRoot is not null)
        {
            var drive = new DriveInfo(driveRoot);
            if (drive.IsReady && drive.AvailableFreeSpace < neededBytes + 4L * 1024 * 1024)
                throw new IOException($"Not enough free space to restore this profile safely. About {FormatSize(neededBytes)} is required.");
        }

        var profile = await storage.Profiles.CreateProfileAsync(newProfileName, cancellationToken);
        var restoredFiles = 0;
        var appDestinationRoot = storage.Layout.GetRootPath("Apps", "Portable", $"Restored-{profile.Id}", "SourceApps");
        foreach (var file in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = archive.GetEntry(file.Path) ?? throw new InvalidDataException($"Backup entry is missing: {file.Path}");
            string destination;
            if (file.Path.StartsWith(selectedProfilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var relative = file.Path[selectedProfilePrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                destination = storage.Layout.GetProfilePath(profile.Id, relative.Split([Path.DirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries));
            }
            else if (file.Path.StartsWith("Apps/", StringComparison.OrdinalIgnoreCase))
            {
                var relative = file.Path["Apps/".Length..].Replace('/', Path.DirectorySeparatorChar);
                destination = Path.GetFullPath(Path.Combine(appDestinationRoot, relative));
                EnsureUnder(destination, appDestinationRoot);
            }
            else
            {
                var relative = file.Path["PersonalFiles/".Length..].Replace('/', Path.DirectorySeparatorChar);
                destination = storage.Layout.GetProfilePath(profile.Id, "PersonalFiles", "ImportedFromBackup", relative);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
            await using var source = entry.Open();
            await source.CopyToAsync(output, cancellationToken);
            restoredFiles++;
        }

        var config = new JsonConfigStore();
        var generalPath = storage.Layout.GetProfilePath(profile.Id, "Settings", "general.json");
        var general = await config.LoadAsync(generalPath, new GeneralSettings { ProfileName = newProfileName }, cancellationToken);
        var idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var restoredApps = 0;
        var skippedApps = 0;
        foreach (var application in sourceProfile.Applications)
        {
            var id = Guid.NewGuid().ToString("N");
            var executable = RemapAppReference(application.ExecutablePath, profile.Id);
            var workingDirectory = RemapAppReference(application.WorkingDirectory, profile.Id);
            var icon = RemapAppReference(application.IconPath, profile.Id);
            try
            {
                var resolved = PortablePathReference.Resolve(storage.Layout, executable);
                if (!File.Exists(resolved)) { skippedApps++; continue; }
                var mode = Enum.TryParse<PortableMode>(application.PortableMode, true, out var parsed) ? parsed : PortableMode.StandardWindows;
                var report = new CompatibilityAnalyzer(storage.Layout).Analyze(executable, mode);
                await storage.Profiles.SaveApplicationAsync(profile.Id, application with { Id = id, ExecutablePath = executable, WorkingDirectory = workingDirectory, IconPath = icon, CompatibilityJson = JsonSerializer.Serialize(report) }, cancellationToken);
                idMap[application.Id] = id;
                restoredApps++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                skippedApps++;
            }
        }
        foreach (var bookmark in sourceProfile.Bookmarks)
            await storage.Profiles.AddBookmarkAsync(profile.Id, bookmark.Title, bookmark.Url, cancellationToken);

        var updatedGeneral = general with
        {
            ProfileName = profile.DisplayName,
            PinnedApplicationIds = general.PinnedApplicationIds.Where(idMap.ContainsKey).Select(id => idMap[id]).ToList()
        };
        await config.SaveAsync(generalPath, updatedGeneral, cancellationToken);
        var desktopPath = storage.Layout.GetProfilePath(profile.Id, "Settings", "desktop.json");
        var desktop = await config.LoadAsync(desktopPath, new DesktopSettings(), cancellationToken);
        await config.SaveAsync(desktopPath, desktop with { Shortcuts = desktop.Shortcuts.Where(shortcut => shortcut.Kind != "app" || idMap.ContainsKey(shortcut.Target)).Select(shortcut => shortcut.Kind == "app" ? shortcut with { Target = idMap[shortcut.Target] } : shortcut).ToList() }, cancellationToken);
        return new RestoreResult(profile, restoredApps, skippedApps, restoredFiles);
    }

    private static IEnumerable<BackupFileInput> EnumerateBackupFiles(PortableLayout layout)
    {
        foreach (var folderName in new[] { "UserData", "Apps", "PersonalFiles" })
        {
            var directory = layout.GetRootPath(folderName);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                var relative = Path.GetRelativePath(layout.Root, file).Replace('\\', '/');
                yield return new BackupFileInput(relative, file, null);
            }
        }
    }

    private static async Task CreateDatabaseSnapshotAsync(StorageSession storage, string destination, CancellationToken cancellationToken)
    {
        await using var source = await storage.Database.OpenAsync(cancellationToken);
        await using (var checkpoint = source.CreateCommand())
        {
            checkpoint.CommandText = "PRAGMA wal_checkpoint(FULL);";
            await checkpoint.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var target = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString());
        await target.OpenAsync(cancellationToken);
        source.BackupDatabase(target);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static bool IsSafeArchivePath(string path) =>
        !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) && !path.Contains(':') &&
        !path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(part => part is "." or "..");

    private static void EnsureUnder(string path, string parent)
    {
        var full = Path.GetFullPath(path);
        var prefix = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A backup entry resolves outside its restore folder.");
    }

    private static string RemapAppReference(string? reference, string profileId)
    {
        if (string.IsNullOrWhiteSpace(reference)) return string.Empty;
        const string prefix = "$XOS$/Apps/";
        if (!reference.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return reference;
        return "$XOS$/Apps/Portable/Restored-" + profileId + "/SourceApps/" + reference[prefix.Length..].Replace('\\', '/');
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes; var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }

    private sealed record BackupFileInput(string ArchivePath, string? SourcePath, byte[]? Bytes);
}
