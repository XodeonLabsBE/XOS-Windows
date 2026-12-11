using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using XOS.Core.Storage;
using XOS.Core.Updates;

namespace XOS.App.Updates;

public partial class UpdateManagerDialog : Window
{
    private readonly StorageSession _storage;
    private readonly UpdateService _service = new();
    private StagedUpdate? _staged;

    public UpdateManagerDialog(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        StatusText.Text = $"Installed version: {version}\nChoose an XOS update ZIP. Packages are integrity-checked against the manifest they contain; publisher signatures are not yet implemented.";
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose an XOS update package", Filter = "XOS update packages (*.zip)|*.zip|All files (*.*)|*.*", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        PackagePathBox.Text = picker.FileName;
        InstallButton.IsEnabled = false;
        _staged = null;
    }

    private async void Stage_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PackagePathBox.Text)) { StatusText.Text = "Choose an update package first."; return; }
        try
        {
            SetBusy(true, "Checking package manifest, protected paths, and file hashes...");
            var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
            _staged = await _service.StageAsync(_storage, PackagePathBox.Text, version);
            StatusText.Text = $"Verified and staged version {_staged.Version}. {_staged.FileCount} system files, {FormatSize(_staged.Size)}.\nUserData, Apps, PersonalFiles, settings, and logs were excluded from the update package.";
            InstallButton.IsEnabled = true;
        }
        catch (Exception ex) { _staged = null; InstallButton.IsEnabled = false; StatusText.Text = "Update was not staged: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_staged is null) return;
        var helper = _storage.Layout.GetSystemPath("Core", "Updater", "XOS.Updater.exe");
        if (!File.Exists(helper)) { StatusText.Text = "The rollback updater helper is missing. Rebuild or restore the complete XOS release package first."; return; }
        if (MessageBox.Show(this, $"Install version {_staged.Version} and restart XOS? A rollback copy will be saved in Backups/updates.", "Install update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--root"); start.ArgumentList.Add(_storage.Layout.Root);
            start.ArgumentList.Add("--stage"); start.ArgumentList.Add(_staged.StagePath);
            start.ArgumentList.Add("--wait-pid"); start.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(start);
            Application.Current.Shutdown();
        }
        catch (Exception ex) { StatusText.Text = "Could not start the updater: " + ex.Message; }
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
}
