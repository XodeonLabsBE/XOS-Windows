using System.Diagnostics;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XOS.App.Settings;
using XOS.Core.Backup;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.App.Backup;

public partial class BackupManagerDialog : Window
{
    private readonly StorageSession _storage;
    private readonly BackupService _service = new();
    private string? _selectedArchive;
    private IReadOnlyList<XosProfile> _backupProfiles = [];

    public BackupManagerDialog(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        RefreshBackups();
    }

    private void RefreshBackups()
    {
        var backups = Directory.Exists(_storage.Layout.GetRootPath("Backups"))
            ? Directory.GetFiles(_storage.Layout.GetRootPath("Backups"), "xos-backup-*.zip").OrderByDescending(File.GetLastWriteTimeUtc).ToArray()
            : [];
        BackupListBox.ItemsSource = backups.Select(path => new BackupChoice(Path.GetFileName(path), path)).ToArray();
        if (_selectedArchive is not null) BackupListBox.SelectedItem = BackupListBox.Items.Cast<BackupChoice>().FirstOrDefault(choice => choice.Path == _selectedArchive);
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetBusy(true, "Creating backup and calculating SHA-256 checksums...");
            var result = await _service.CreateAsync(_storage);
            _selectedArchive = result.ArchivePath;
            ArchivePathBox.Text = result.ArchivePath;
            RefreshBackups();
            StatusText.Text = $"Created {result.FileCount} checked files from {FormatSize(result.SourceBytes)}.\n{result.ArchivePath}";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose an XOS backup", Filter = "XOS backups (*.zip)|*.zip|All files (*.*)|*.*", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        _selectedArchive = picker.FileName;
        ArchivePathBox.Text = picker.FileName;
        _ = ValidateAndLoadProfilesAsync();
    }

    private void BackupListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BackupListBox.SelectedItem is not BackupChoice choice) return;
        _selectedArchive = choice.Path;
        ArchivePathBox.Text = choice.Path;
    }

    private async void Verify_Click(object sender, RoutedEventArgs e) => await ValidateAndLoadProfilesAsync();

    private async Task ValidateAndLoadProfilesAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedArchive)) return;
        try
        {
            SetBusy(true, "Verifying each backup file...");
            var result = await _service.ValidateAsync(_selectedArchive);
            StatusText.Text = result.Summary;
            if (!result.IsValid) return;
            await using var stream = File.OpenRead(_selectedArchive);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var metadataEntry = zip.GetEntry("backup-metadata.json");
            if (metadataEntry is null) { StatusText.Text = "Backup metadata is missing."; return; }
            await using var metadataStream = metadataEntry.Open();
            var metadata = await System.Text.Json.JsonSerializer.DeserializeAsync<BackupMetadata>(metadataStream, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            _backupProfiles = metadata?.Profiles.Select(item => item.Profile).ToArray() ?? [];
            StatusText.Text += Environment.NewLine + "Profiles: " + string.Join(", ", _backupProfiles.Select(profile => profile.DisplayName));
        }
        catch (Exception ex) { StatusText.Text = "Backup could not be opened: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedArchive)) { StatusText.Text = "Choose a verified XOS backup first."; return; }
        if (_backupProfiles.Count == 0) { await ValidateAndLoadProfilesAsync(); if (_backupProfiles.Count == 0) return; }
        var choose = new ProfileChoiceDialog(_backupProfiles) { Owner = this };
        if (choose.ShowDialog() != true || choose.SelectedProfile is null) return;
        if (MessageBox.Show(this, "Restore this data into a new profile? Existing profiles and shared files will not be overwritten.", "Restore as new profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            SetBusy(true, "Restoring data into a new profile on this drive...");
            var result = await _service.RestoreAsNewProfileAsync(_storage, _selectedArchive, choose.SelectedProfile.Id, NewProfileNameBox.Text.Trim());
            StatusText.Text = $"Restored profile '{result.Profile.DisplayName}'. Imported {result.RestoredFiles} files, registered {result.RestoredApplications} applications, skipped {result.SkippedApplications} applications that were unavailable.";
        }
        catch (Exception ex) { StatusText.Text = "Restore did not complete: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_storage.Layout.GetRootPath("Backups")}\"") { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        IsEnabled = !busy;
        if (message is not null) StatusText.Text = message;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"]; double value = bytes; var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }

    private sealed record BackupChoice(string Name, string Path);
}
