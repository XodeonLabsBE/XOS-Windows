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
        SelectTag(WallpaperStyleBox, settings.WallpaperStyle.ToString());
        SelectTag(FontFamilyBox, settings.FontFamily);
        SelectTag(TaskbarPositionBox, settings.TaskbarPosition.ToString());
        SelectTag(TaskbarAlignmentBox, settings.TaskbarAlignment.ToString());
        SelectTag(IconSortBox, storage.DesktopSettings.SortBy);
        TaskbarIconSizeSlider.Value = settings.TaskbarIconSize;
        TaskbarOpacitySlider.Value = settings.TaskbarOpacity;
        DesktopIconSizeSlider.Value = storage.DesktopSettings.IconSize;
        AutoArrangeCheck.IsChecked = storage.DesktopSettings.AutoArrangeIcons;
        FontSizeSlider.Value = settings.FontSize;
        ShowDesktopIconsCheck.IsChecked = settings.ShowDesktopIcons;
        AutoHideCheck.IsChecked = settings.TaskbarAutoHide;
        DockMagnificationCheck.IsChecked = settings.DockMagnification;
        DockLabelsCheck.IsChecked = settings.ShowDockLabels;
        FullscreenCheck.IsChecked = settings.StartInFullscreen;
        AnimationsCheck.IsChecked = settings.AnimationsEnabled;
        Use24HourClockCheck.IsChecked = settings.Use24HourClock;
        ShowDateCheck.IsChecked = settings.ShowDate;
        ShowHostStatusCheck.IsChecked = settings.ShowHostStatus;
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

    private void ClearWallpaper_Click(object sender, RoutedEventArgs e) => WallpaperText.Text = "XOS default";

    private void ResetOptions_Click(object sender, RoutedEventArgs e)
    {
        AccentBox.Text = "#35C6F4";
        WallpaperText.Text = "XOS default";
        SelectTag(ThemeBox, nameof(XosTheme.Dark));
        SelectTag(WallpaperStyleBox, nameof(WallpaperStyle.Fill));
        SelectTag(FontFamilyBox, "Segoe UI");
        SelectTag(TaskbarPositionBox, nameof(TaskbarPosition.Bottom));
        SelectTag(TaskbarAlignmentBox, nameof(TaskbarAlignment.Center));
        SelectTag(IconSortBox, "Name");
        FontSizeSlider.Value = 13;
        TaskbarIconSizeSlider.Value = 36;
        TaskbarOpacitySlider.Value = 0.88;
        DesktopIconSizeSlider.Value = 72;
        ShowDesktopIconsCheck.IsChecked = true;
        AutoArrangeCheck.IsChecked = false;
        AutoHideCheck.IsChecked = false;
        DockMagnificationCheck.IsChecked = false;
        DockLabelsCheck.IsChecked = false;
        FullscreenCheck.IsChecked = false;
        AnimationsCheck.IsChecked = true;
        Use24HourClockCheck.IsChecked = true;
        ShowDateCheck.IsChecked = true;
        ShowHostStatusCheck.IsChecked = true;
        HiddenFilesCheck.IsChecked = false;
        ConfirmDeleteCheck.IsChecked = true;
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
                WallpaperStyle = ParseTag<WallpaperStyle>(WallpaperStyleBox),
                FontFamily = ParseStringTag(FontFamilyBox),
                FontSize = (int)FontSizeSlider.Value,
                ShowDesktopIcons = ShowDesktopIconsCheck.IsChecked == true,
                TaskbarPosition = ParseTag<TaskbarPosition>(TaskbarPositionBox),
                TaskbarAlignment = ParseTag<TaskbarAlignment>(TaskbarAlignmentBox),
                TaskbarIconSize = (int)TaskbarIconSizeSlider.Value,
                TaskbarOpacity = TaskbarOpacitySlider.Value,
                TaskbarAutoHide = AutoHideCheck.IsChecked == true,
                DockMagnification = DockMagnificationCheck.IsChecked == true,
                ShowDockLabels = DockLabelsCheck.IsChecked == true,
                StartInFullscreen = FullscreenCheck.IsChecked == true,
                AnimationsEnabled = AnimationsCheck.IsChecked == true,
                Use24HourClock = Use24HourClockCheck.IsChecked == true,
                ShowDate = ShowDateCheck.IsChecked == true,
                ShowHostStatus = ShowHostStatusCheck.IsChecked == true,
                ShowHiddenFiles = HiddenFilesCheck.IsChecked == true,
                ConfirmDelete = ConfirmDeleteCheck.IsChecked == true
            };
            if (!System.Text.RegularExpressions.Regex.IsMatch(general.AccentColor, "^#[0-9A-Fa-f]{6}$")) throw new InvalidDataException("Accent color must be a six-digit hex value such as #35C6F4.");
            await _storage.SaveGeneralSettingsAsync(general);
            await _storage.SaveDesktopSettingsAsync(_storage.DesktopSettings with
            {
                IconSize = (int)DesktopIconSizeSlider.Value,
                SortBy = ParseStringTag(IconSortBox),
                AutoArrangeIcons = AutoArrangeCheck.IsChecked == true
            });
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

    private static void SelectTag(ComboBox box, string tag) => box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(item => string.Equals(Convert.ToString(item.Tag), tag, StringComparison.OrdinalIgnoreCase)) ?? box.Items[0];
    private static T ParseTag<T>(ComboBox box) where T : struct, Enum => Enum.Parse<T>(Convert.ToString(((ComboBoxItem)box.SelectedItem).Tag)!);
    private static string ParseStringTag(ComboBox box) => Convert.ToString(((ComboBoxItem)box.SelectedItem).Tag)!;
}
