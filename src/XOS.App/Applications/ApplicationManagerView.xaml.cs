using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XOS.Core.Applications;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.App.Applications;

public partial class ApplicationManagerView : UserControl
{
    private readonly StorageSession _storage;
    private readonly CompatibilityAnalyzer _analyzer;
    private readonly ApplicationLauncher _launcher;
    private readonly List<PortableApplication> _applications = [];
    private PortableApplication? _selected;
    public event EventHandler? ApplicationsChanged;

    public ApplicationManagerView(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        _analyzer = new CompatibilityAnalyzer(storage.Layout);
        _launcher = new ApplicationLauncher(storage.Layout);
        ApplicationsGrid.ItemsSource = _applications;
        ModeBox.SelectedIndex = 0;
        Loaded += async (_, _) => await LoadAsync();
        ExecutableBox.TextChanged += (_, _) => UpdateCompatibility();
        ModeBox.SelectionChanged += (_, _) => UpdateCompatibility();
    }

    private async Task LoadAsync()
    {
        try
        {
            var items = await _storage.Profiles.GetApplicationsAsync(_storage.Profile.Id);
            _applications.Clear();
            _applications.AddRange(items);
            ApplicationsGrid.Items.Refresh();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Windows applications (*.exe)|*.exe|All files (*.*)|*.*", CheckFileExists = true };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        ExecutableBox.Text = picker.FileName;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = Path.GetFileNameWithoutExtension(picker.FileName);
        if (string.IsNullOrWhiteSpace(WorkingDirectoryBox.Text)) WorkingDirectoryBox.Text = Path.GetDirectoryName(picker.FileName);
        UpdateCompatibility();
    }

    private void BrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Icon and image files|*.ico;*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*", CheckFileExists = true };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) IconBox.Text = picker.FileName;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var executable = ExecutableBox.Text.Trim();
            if (!File.Exists(executable)) throw new FileNotFoundException("Choose a valid application executable.", executable);
            var mode = Convert.ToString(((ComboBoxItem)ModeBox.SelectedItem).Tag)!;
            var app = new PortableApplication(
                _selected?.Id ?? Guid.NewGuid().ToString("N"),
                string.IsNullOrWhiteSpace(NameBox.Text) ? Path.GetFileNameWithoutExtension(executable) : NameBox.Text.Trim(),
                executable,
                ArgumentsBox.Text.Trim(),
                WorkingDirectoryBox.Text.Trim(),
                IconBox.Text.Trim(),
                mode,
                System.Text.Json.JsonSerializer.Serialize(_analyzer.Analyze(executable, Enum.Parse<PortableMode>(mode))),
                PinnedCheck.IsChecked == true,
                string.IsNullOrWhiteSpace(CategoryBox.Text) ? "General" : CategoryBox.Text.Trim());
            await _storage.Profiles.SaveApplicationAsync(_storage.Profile.Id, app);
            _selected = app;
            await LoadAsync();
            ApplicationsChanged?.Invoke(this, EventArgs.Empty);
            MessageBox.Show(Window.GetWindow(this), "Application registration saved on this drive.", "XOS applications", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (MessageBox.Show(Window.GetWindow(this), $"Remove the shortcut for '{_selected.DisplayName}'? The executable file will not be deleted.", "Remove application", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            await _storage.Profiles.RemoveApplicationAsync(_storage.Profile.Id, _selected.Id);
            _selected = null;
            ClearFields();
            await LoadAsync();
            ApplicationsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Launch_Click(object sender, RoutedEventArgs e) => LaunchSelected();
    private void ApplicationsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => LaunchSelected();

    private void ApplicationsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ApplicationsGrid.SelectedItem is not PortableApplication app) return;
        _selected = app;
        NameBox.Text = app.DisplayName;
        ExecutableBox.Text = PortablePathReference.Resolve(_storage.Layout, app.ExecutablePath);
        ArgumentsBox.Text = app.Arguments;
        WorkingDirectoryBox.Text = string.IsNullOrWhiteSpace(app.WorkingDirectory) ? string.Empty : PortablePathReference.Resolve(_storage.Layout, app.WorkingDirectory);
        IconBox.Text = string.IsNullOrWhiteSpace(app.IconPath) ? string.Empty : PortablePathReference.Resolve(_storage.Layout, app.IconPath);
        CategoryBox.Text = app.Category;
        PinnedCheck.IsChecked = app.IsPinned;
        ModeBox.SelectedItem = ModeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(item => string.Equals(Convert.ToString(item.Tag), app.PortableMode, StringComparison.OrdinalIgnoreCase));
        UpdateCompatibility();
    }

    private void LaunchSelected()
    {
        var app = _selected;
        if (app is null) return;
        try
        {
            var report = _analyzer.Analyze(app.ExecutablePath, Enum.TryParse<PortableMode>(app.PortableMode, out var mode) ? mode : PortableMode.StandardWindows);
            if (MessageBox.Show(Window.GetWindow(this), report.ToString() + Environment.NewLine + Environment.NewLine + "Continue launching this executable?", "Application compatibility", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            using var process = _launcher.Start(app, _storage.Profile.Id);
            _ = _storage.Profiles.RecordApplicationLaunchAsync(_storage.Profile.Id, app.Id);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void UpdateCompatibility()
    {
        if (string.IsNullOrWhiteSpace(ExecutableBox.Text) || !File.Exists(ExecutableBox.Text))
        {
            CompatibilityText.Text = "Choose an executable to see the compatibility notes.";
            return;
        }
        var mode = ModeBox.SelectedItem is ComboBoxItem item && Enum.TryParse<PortableMode>(Convert.ToString(item.Tag), out var parsed) ? parsed : PortableMode.StandardWindows;
        CompatibilityText.Text = _analyzer.Analyze(ExecutableBox.Text, mode).ToString();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        ApplicationsGrid.SelectedItem = null;
        ClearFields();
        ModeBox.SelectedIndex = 0;
    }

    private void ClearFields()
    {
        NameBox.Clear(); ExecutableBox.Clear(); ArgumentsBox.Clear(); WorkingDirectoryBox.Clear(); IconBox.Clear();
        CategoryBox.Text = "General"; PinnedCheck.IsChecked = false;
    }

    private static void ShowError(Exception ex) => MessageBox.Show(ex.Message, "XOS applications", MessageBoxButton.OK, MessageBoxImage.Error);
}
