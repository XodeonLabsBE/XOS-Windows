using System.Diagnostics;
using System.IO.Compression;
using XOS.Core.Applications;
using XOS.Core.Backup;
using XOS.Core.Configuration;
using XOS.Core.Explorer;
using XOS.Core.Profiles;
using XOS.Core.Storage;
using XOS.Core.Updates;

namespace XOS.Core.Tests;

public sealed class PortableStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xos-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void RootDetection_UsesPortableFolderAndRejectsAnotherRoot()
    {
        CreateRoot(_root);
        var resolved = PortableRootLocator.Resolve(_root, _root);
        Assert.Equal(Path.GetFullPath(_root), resolved);

        var other = Path.Combine(Path.GetTempPath(), "xos-other-" + Guid.NewGuid().ToString("N"));
        CreateRoot(other);
        Assert.Throws<InvalidOperationException>(() => PortableRootLocator.Resolve(other, _root));
        Directory.Delete(other, recursive: true);
    }

    [Fact]
    public void PortablePaths_StayInsideRootAndRejectTraversal()
    {
        var layout = new PortableLayout(_root);
        Assert.StartsWith(Path.GetFullPath(_root), layout.GetProfilePath("default", "Documents"), StringComparison.OrdinalIgnoreCase);
        Assert.Throws<ArgumentException>(() => layout.GetProfilePath("..", "outside.txt"));
        Assert.Throws<InvalidOperationException>(() => layout.GetRootPath("..", "outside.txt"));
    }

    [Fact]
    public async Task ProfileAndSettings_SurviveClosingAndReopeningStorage()
    {
        var firstStart = await StorageSession.OpenAsync(_root);
        {
            Assert.Equal("default", firstStart.Profile.Id);
            Directory.CreateDirectory(firstStart.Layout.GetProfileLocation(firstStart.Profile.Id, "documents"));
            await File.WriteAllTextAsync(Path.Combine(firstStart.Layout.GetProfileLocation(firstStart.Profile.Id, "documents"), "carryover.txt"), "Saved on this drive");
            await firstStart.SaveGeneralSettingsAsync(firstStart.GeneralSettings with { Theme = XosTheme.Light, AccentColor = "#2388FF" });
            await firstStart.SaveDesktopSettingsAsync(firstStart.DesktopSettings with { IconSize = 88 });
            Assert.True(await firstStart.Database.IsHealthyAsync());
        }

        var restarted = await StorageSession.OpenAsync(_root);
        {
            Assert.Equal(XosTheme.Light, restarted.GeneralSettings.Theme);
            Assert.Equal("#2388FF", restarted.GeneralSettings.AccentColor);
            Assert.Equal(88, restarted.DesktopSettings.IconSize);
            var document = Path.Combine(restarted.Layout.GetProfileLocation(restarted.Profile.Id, "documents"), "carryover.txt");
            Assert.Equal("Saved on this drive", await File.ReadAllTextAsync(document));
            Assert.Equal(1, await restarted.Database.GetSchemaVersionAsync());
        }
    }

    [Fact]
    public async Task MissingExistingProfile_IsNotRecreatedSilently()
    {
        var first = await StorageSession.OpenAsync(_root);
            Directory.Delete(first.Layout.GetProfilePath(first.Profile.Id), recursive: true);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => StorageSession.OpenAsync(_root));
    }

    [Fact]
    public async Task InvalidJson_IsReportedAndLeftUntouched()
    {
        var path = Path.Combine(_root, "settings.json");
        Directory.CreateDirectory(_root);
        const string broken = "{ definitely not json";
        await File.WriteAllTextAsync(path, broken);

        await Assert.ThrowsAsync<InvalidDataException>(() => new JsonConfigStore().LoadAsync(path, new GeneralSettings()));
        Assert.Equal(broken, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task JsonReplacement_LeavesPriorSettingsBackup()
    {
        var path = Path.Combine(_root, "settings", "general.json");
        var store = new JsonConfigStore();
        await store.SaveAsync(path, new GeneralSettings { Theme = XosTheme.Dark });
        await store.SaveAsync(path, new GeneralSettings { Theme = XosTheme.Light });

        var prior = await File.ReadAllTextAsync(path + ".bak");
        Assert.Contains("\"theme\": \"dark\"", prior, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(XosTheme.Light, (await store.LoadAsync(path, new GeneralSettings())).Theme);
    }

    [Fact]
    public async Task FileOperations_AreConfinedToEditableProfileFolders()
    {
        var storage = await StorageSession.OpenAsync(_root);
        var files = new PortableFileService(storage.Layout, storage.Profile.Id);
        var documents = storage.Layout.GetProfileLocation(storage.Profile.Id, "documents");
        var created = files.CreateTextFile(documents, "first.txt");
        await File.WriteAllTextAsync(created, "portable");
        files.Rename(created, "renamed.txt");
        var renamed = Path.Combine(documents, "renamed.txt");
        var downloads = storage.Layout.GetProfileLocation(storage.Profile.Id, "downloads");
        await files.CopyAsync(renamed, downloads);
        var entries = await files.ListDirectoryAsync(downloads, showHidden: false);

        Assert.Contains(entries, item => item.Name == "renamed.txt" && item.Size == 8);
        Assert.Throws<UnauthorizedAccessException>(() => files.Delete(storage.Layout.GetProfilePath(storage.Profile.Id)));
        Assert.Throws<UnauthorizedAccessException>(() => files.Delete(Path.GetTempPath()));
    }

    [Fact]
    public async Task RegisteredUsbApplication_UsesRelativePathAfterRootMoves()
    {
        var storage = await StorageSession.OpenAsync(_root);
        var portableFolder = storage.Layout.GetRootPath("Apps", "Portable");
        Directory.CreateDirectory(portableFolder);
        var executable = Path.Combine(portableFolder, "Demo.exe");
        await File.WriteAllTextAsync(executable, "test payload");
        var application = new PortableApplication("demo", "Demo", executable, "--sample", portableFolder, IsPinned: true, Category: "Tools");
        await storage.Profiles.SaveApplicationAsync(storage.Profile.Id, application);
        var saved = Assert.Single(await storage.Profiles.GetApplicationsAsync(storage.Profile.Id));
        Assert.StartsWith("$XOS$/Apps/Portable/", saved.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Tools", saved.Category);

        var movedRoot = _root + "-moved";
        CopyTree(_root, movedRoot);
        var movedPath = PortablePathReference.Resolve(new PortableLayout(movedRoot), saved.ExecutablePath);
        Assert.Equal(Path.Combine(movedRoot, "Apps", "Portable", "Demo.exe"), movedPath);
        Directory.Delete(movedRoot, recursive: true);
    }

    [Fact]
    public void RuntimeReport_DoesNotClaimPortableWithoutEvidence()
    {
        var portableFolder = Path.Combine(_root, "Apps", "Portable");
        Directory.CreateDirectory(portableFolder);
        var exe = Path.Combine(portableFolder, "Demo.exe");
        File.WriteAllText(exe, "test payload");
        var report = new CompatibilityAnalyzer(new PortableLayout(_root)).Analyze(exe, PortableMode.NativePortable);
        Assert.False(report.IsPortable);
        Assert.Equal(CompatibilityStatus.PartiallyPortable, report.Status);
        Assert.Contains("not verified", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PartiallyPortable", report.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplicationRegistration_StoresMetadataAndReportsMissingExecutables()
    {
        var storage = await StorageSession.OpenAsync(_root);
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        Assert.True(File.Exists(executable));
        var app = new PortableApplication("cmd-test", "Command prompt", executable, "/c exit 0", Category: "Utilities");
        await storage.Profiles.SaveApplicationAsync(storage.Profile.Id, app);
        var saved = Assert.Single(await storage.Profiles.GetApplicationsAsync(storage.Profile.Id));
        Assert.Equal("Utilities", saved.Category);
        Assert.Equal("/c exit 0", saved.Arguments);
        Assert.Throws<FileNotFoundException>(() => new ApplicationLauncher(storage.Layout).Start(saved with { ExecutablePath = Path.Combine(_root, "missing.exe") }, storage.Profile.Id));
    }

    [Fact]
    public async Task RegisteredWindowsExecutable_LaunchesWithoutElevation()
    {
        var storage = await StorageSession.OpenAsync(_root);
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var app = new PortableApplication("cmd-run", "Command prompt", executable, "/c exit 0", Path.GetDirectoryName(executable)!);
        var process = new ApplicationLauncher(storage.Layout).Start(app, storage.Profile.Id);
        using (process)
        {
            Assert.True(process.WaitForExit(10_000), "Command prompt process did not exit within 10 seconds.");
            Assert.Equal(0, process.ExitCode);
        }
    }

    [Fact]
    public async Task Backup_VerifiesAndRestoresIntoANewProfileWithoutOverwriting()
    {
        var storage = await StorageSession.OpenAsync(_root);
        var documents = storage.Layout.GetProfileLocation(storage.Profile.Id, "documents");
        var sourceDocument = Path.Combine(documents, "important.txt");
        await File.WriteAllTextAsync(sourceDocument, "keep this data");
        var portableFolder = storage.Layout.GetRootPath("Apps", "Portable");
        Directory.CreateDirectory(portableFolder);
        var portableExe = Path.Combine(portableFolder, "Demo.exe");
        await File.WriteAllTextAsync(portableExe, "fake app file");
        await storage.Profiles.SaveApplicationAsync(storage.Profile.Id, new PortableApplication("demo", "Demo", portableExe, Category: "Tools"));
        await storage.Profiles.AddBookmarkAsync(storage.Profile.Id, "Example", "https://example.com/");

        var backups = new BackupService();
        var created = await backups.CreateAsync(storage);
        var validation = await backups.ValidateAsync(created.ArchivePath);
        Assert.True(validation.IsValid, validation.Summary);
        var restored = await backups.RestoreAsNewProfileAsync(storage, created.ArchivePath, storage.Profile.Id, "Recovered");

        Assert.NotEqual(storage.Profile.Id, restored.Profile.Id);
        Assert.Equal("keep this data", await File.ReadAllTextAsync(Path.Combine(storage.Layout.GetProfileLocation(restored.Profile.Id, "documents"), "important.txt")));
        Assert.Equal("keep this data", await File.ReadAllTextAsync(sourceDocument));
        Assert.Equal(storage.Profile.Id, (await storage.Profiles.GetActiveAsync())!.Id);
        Assert.Single(await storage.Profiles.GetApplicationsAsync(restored.Profile.Id));
        Assert.Equal("Demo", Assert.Single(await storage.Profiles.GetApplicationsAsync(restored.Profile.Id)).DisplayName);
        Assert.Single(await storage.Profiles.GetBookmarksAsync(restored.Profile.Id));
        Assert.True(File.Exists(Path.Combine(storage.Layout.GetRootPath("Apps", "Portable", $"Restored-{restored.Profile.Id}", "SourceApps", "Portable", "Demo.exe"))));
    }

    [Fact]
    public async Task BackupValidation_DetectsChangedData()
    {
        var storage = await StorageSession.OpenAsync(_root);
        var source = Path.Combine(storage.Layout.GetProfileLocation(storage.Profile.Id, "documents"), "hash.txt");
        await File.WriteAllTextAsync(source, "before");
        var service = new BackupService();
        var backup = await service.CreateAsync(storage);
        using (var zip = ZipFile.Open(backup.ArchivePath, ZipArchiveMode.Update))
        {
            var old = zip.GetEntry("UserData/default/Documents/hash.txt")!;
            old.Delete();
            var changed = zip.CreateEntry("UserData/default/Documents/hash.txt");
            await using var stream = changed.Open();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync("tampered");
        }
        var result = await service.ValidateAsync(backup.ArchivePath);
        Assert.False(result.IsValid);
        Assert.True(result.Summary.Contains("size", StringComparison.OrdinalIgnoreCase) || result.Summary.Contains("SHA-256", StringComparison.OrdinalIgnoreCase), result.Summary);
    }

    [Fact]
    public async Task UpdatePackage_IsValidatedStagedAndInstalledWithRollbackCopy()
    {
        CreateRoot(_root);
        var storage = await StorageSession.OpenAsync(_root);
        var personalFile = Path.Combine(storage.Layout.GetProfileLocation(storage.Profile.Id, "documents"), "keep.txt");
        await File.WriteAllTextAsync(personalFile, "user data survives updates");
        var oldExe = await File.ReadAllTextAsync(Path.Combine(_root, "XOS.exe"));
        var marker = await File.ReadAllBytesAsync(Path.Combine(_root, PortableRootLocator.MarkerFileName));
        var newExe = "updated XOS executable placeholder"u8.ToArray();
        var updateZip = Path.Combine(_root, "update.zip");
        await CreateUpdatePackageAsync(updateZip, newExe, marker);

        var service = new UpdateService();
        var staged = await service.StageAsync(storage, updateZip, "0.1.0");
        Assert.Equal(2, staged.FileCount);
        var installed = await service.InstallStagedAsync(_root, staged.StagePath);

        Assert.Equal("0.2.0", installed.Version);
        Assert.Equal(newExe, await File.ReadAllBytesAsync(Path.Combine(_root, "XOS.exe")));
        Assert.Equal(oldExe, await File.ReadAllTextAsync(Path.Combine(installed.BackupPath, "XOS.exe")));
        Assert.Equal("user data survives updates", await File.ReadAllTextAsync(personalFile));
    }

    [Fact]
    public async Task UpdatePackage_RejectsTheInstalledVersion()
    {
        CreateRoot(_root);
        var storage = await StorageSession.OpenAsync(_root);
        var packagePath = Path.Combine(_root, "same-version-update.zip");
        await CreateUpdatePackageAsync(packagePath, "unchanged version"u8.ToArray(), await File.ReadAllBytesAsync(Path.Combine(_root, PortableRootLocator.MarkerFileName)));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateService().StageAsync(storage, packagePath, "0.2.0"));

        Assert.Contains("not newer", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdatePackage_RejectsPersonalDataTargets()
    {
        CreateRoot(_root);
        var storage = await StorageSession.OpenAsync(_root);
        var packagePath = Path.Combine(_root, "unsafe-update.zip");
        await CreateUpdatePackageAsync(packagePath, "bad"u8.ToArray(), await File.ReadAllBytesAsync(Path.Combine(_root, PortableRootLocator.MarkerFileName)), extraPath: "UserData/default/Documents/keep.txt");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateService().StageAsync(storage, packagePath, "0.1.0"));
        Assert.Contains("invalid or duplicate path", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateInstallFailure_RestoresPreviouslyReplacedFiles()
    {
        CreateRoot(_root);
        var storage = await StorageSession.OpenAsync(_root);
        var markerPath = Path.Combine(_root, PortableRootLocator.MarkerFileName);
        var originalMarker = await File.ReadAllBytesAsync(markerPath);
        var executablePath = Path.Combine(_root, "XOS.exe");
        var originalExecutable = await File.ReadAllBytesAsync(executablePath);
        var packagePath = Path.Combine(_root, "rollback-update.zip");
        await CreateUpdatePackageAsync(packagePath, "new executable"u8.ToArray(), originalMarker, extraPath: "XOS-System/Blocked/file.bin", markerFirst: true);
        var staged = await new UpdateService().StageAsync(storage, packagePath, "0.1.0");

        await File.WriteAllTextAsync(Path.Combine(_root, "XOS-System", "Blocked"), "blocks directory creation");
        var failure = await Assert.ThrowsAsync<IOException>(() => new UpdateService().InstallStagedAsync(_root, staged.StagePath));

        Assert.Contains("previous system files were restored", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalMarker, await File.ReadAllBytesAsync(markerPath));
        Assert.Equal(originalExecutable, await File.ReadAllBytesAsync(executablePath));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.xos-update-*", SearchOption.TopDirectoryOnly));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static void CreateRoot(string path)
    {
        Directory.CreateDirectory(path);
        Directory.CreateDirectory(Path.Combine(path, "XOS-System"));
        File.WriteAllText(Path.Combine(path, "XOS.exe"), "test executable placeholder");
        File.WriteAllText(Path.Combine(path, PortableRootLocator.MarkerFileName), "{\"product\":\"XOS\",\"formatVersion\":\"1\"}");
    }

    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static async Task CreateUpdatePackageAsync(string path, byte[] executable, byte[] marker, string? extraPath = null, bool markerFirst = false)
    {
        var files = markerFirst
            ? new List<(string Path, byte[] Bytes)> { ("xos-root.json", marker), ("XOS.exe", executable) }
            : new List<(string Path, byte[] Bytes)> { ("XOS.exe", executable), ("xos-root.json", marker) };
        if (extraPath is not null) files.Add((extraPath, "unsafe"u8.ToArray()));
        var manifest = new UpdateManifest("XOS", 1, "0.2.0", DateTime.UtcNow,
            files.Select(file => new UpdateFileRecord(file.Path, file.Bytes.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file.Bytes)))).ToArray());
        await using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var manifestEntry = archive.CreateEntry("xos-update.json");
        await using (var entryStream = manifestEntry.Open())
            await System.Text.Json.JsonSerializer.SerializeAsync(entryStream, manifest, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        foreach (var file in files)
        {
            var entry = archive.CreateEntry(file.Path);
            await using var entryStream = entry.Open();
            await entryStream.WriteAsync(file.Bytes);
        }
    }
}
