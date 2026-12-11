using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XOS.App.Backup;
using XOS.App.Updates;
using XOS.Core.Configuration;
using XOS.Core.Storage;

namespace XOS.App.Settings;

public partial class SettingsView : UserControl
{
    private readonly StorageSession _storage;
    public event EventHandler? SettingsSaved;

    public SettingsView(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        var settings = storage.GeneralSettings;
        ProfileNameBox.Text = settings.ProfileName;
        AccentBox.Text = settings.AccentColor;
        WallpaperText.Text = string.IsNullOrEmpty(settings.WallpaperPath) ? "XOS default" : settings.WallpaperPath;
        SelectTag(ThemeBox, settings.Theme.ToString());
        SelectTag(TaskbarPositionBox, settings.TaskbarPosition.ToString());
        SelectTag(TaskbarAlignmentBox, settings.TaskbarAlignment.ToString());
        TaskbarIconSizeSlider.Value = settings.TaskbarIconSize;
        TaskbarOpacitySlider.Value = settings.TaskbarOpacity;
        DesktopIconSizeSlider.Value = storage.DesktopSettings.IconSize;
        AutoHideCheck.IsChecked = settings.TaskbarAutoHide;
        AnimationsCheck.IsChecked = settings.AnimationsEnabled;
        HiddenFilesCheck.IsChecked = settings.ShowHiddenFiles;
        ConfirmDeleteCheck.IsChecked = settings.ConfirmDelete;
    }

    private void ChooseWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose an XOS wallpaper", Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var extension = Path.GetExtension(picker.FileName);
            var fileName = $"wallpaper-{DateTime.UtcNow:yyyyMMddHHmmss}{extension}";
            var destination = _storage.Layout.GetProfileLocation(_storage.Profile.Id, "pictures");
            Directory.CreateDirectory(destination);
            File.Copy(picker.FileName, Path.Combine(destination, fileName), overwrite: false);
            WallpaperText.Text = "Pictures/" + fileName;
        }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "XOS settings", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var current = _storage.GeneralSettings;
            var general = current with
            {
                ProfileName = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? current.ProfileName : ProfileNameBox.Text.Trim(),
                Theme = ParseTag<XosTheme>(ThemeBox),
                AccentColor = AccentBox.Text.Trim(),
                WallpaperPath = WallpaperText.Text == "XOS default" ? string.Empty : WallpaperText.Text.Replace('\\', '/'),
                TaskbarPosition = ParseTag<TaskbarPosition>(TaskbarPositionBox),
                TaskbarAlignment = ParseTag<TaskbarAlignment>(TaskbarAlignmentBox),
                TaskbarIconSize = (int)TaskbarIconSizeSlider.Value,
                TaskbarOpacity = TaskbarOpacitySlider.Value,
                TaskbarAutoHide = AutoHideCheck.IsChecked == true,
                AnimationsEnabled = AnimationsCheck.IsChecked == true,
                ShowHiddenFiles = HiddenFilesCheck.IsChecked == true,
                ConfirmDelete = ConfirmDeleteCheck.IsChecked == true
            };
            if (!System.Text.RegularExpressions.Regex.IsMatch(general.AccentColor, "^#[0-9A-Fa-f]{6}$")) throw new InvalidDataException("Accent color must be a six-digit hex value such as #35C6F4.");
            await _storage.SaveGeneralSettingsAsync(general);
            await _storage.SaveDesktopSettingsAsync(_storage.DesktopSettings with { IconSize = (int)DesktopIconSizeSlider.Value });
            if (!string.Equals(_storage.Profile.DisplayName, general.ProfileName, StringComparison.Ordinal))
                await _storage.Profiles.UpdateDisplayNameAsync(_storage.Profile.Id, general.ProfileName);
            SettingsSaved?.Invoke(this, EventArgs.Empty);
            MessageBox.Show(Window.GetWindow(this), "Your settings are saved on this drive.", "XOS settings", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "Could not save settings", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void OpenBackups_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_storage.Layout.GetRootPath("Backups")}\"") { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "XOS settings", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void BackupManager_Click(object sender, RoutedEventArgs e)
    {
        new BackupManagerDialog(_storage) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void UpdateManager_Click(object sender, RoutedEventArgs e)
    {
        new UpdateManagerDialog(_storage) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void Profiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ProfileManagerDialog(_storage) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

    private static void SelectTag(ComboBox box, string tag) => box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(item => string.Equals(Convert.ToString(item.Tag), tag, StringComparison.OrdinalIgnoreCase));
    private static T ParseTag<T>(ComboBox box) where T : struct, Enum => Enum.Parse<T>(Convert.ToString(((ComboBoxItem)box.SelectedItem).Tag)!);
}
