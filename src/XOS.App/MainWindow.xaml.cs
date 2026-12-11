using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Net.NetworkInformation;
using XOS.App.Applications;
using XOS.App.Browser;
using XOS.App.Dialogs;
using XOS.App.Explorer;
using XOS.App.Presentation;
using XOS.App.Settings;
using XOS.App.Windows;
using XOS.Core.Applications;
using XOS.Core.Configuration;
using XOS.Core.Explorer;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.App;

public partial class MainWindow : Window
{
    private readonly StorageSession _storage;
    private readonly PortableFileService _files;
    private readonly ApplicationLauncher _launcher;
    private readonly CompatibilityAnalyzer _compatibility;
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, XosInternalWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _windowButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PortableApplication> _appsCache = [];
    private readonly List<UIElement> _taskbarItems;
    private CancellationTokenSource? _startSearchCancellation;
    private bool _startLoaded;
    private int _windowZ;
    private int _explorerNumber;
    private Point _iconPointer;
    private Point _iconOrigin;
    private bool _iconMoved;
    private bool _ignoreIconClick;
    private Button? _draggedIcon;
    private bool _verticalTaskbar;
    private bool _centerTaskbarLayout;
    private bool _isFullScreen;
    private Rect _windowedBounds;
    private WindowState _windowedState;
    private ResizeMode _windowedResizeMode;
    private string? _activeWindowKey;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public MainWindow(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        _files = new PortableFileService(storage.Layout, storage.Profile.Id);
        _launcher = new ApplicationLauncher(storage.Layout);
        _compatibility = new CompatibilityAnalyzer(storage.Layout);
        _taskbarItems = ((DockPanel)TaskbarBorder.Child).Children.Cast<UIElement>().ToList();
        ProfileNameText.Text = storage.GeneralSettings.ProfileName;
        ActiveWindowText.Text = "XOS Desktop";
        _clockTimer.Tick += (_, _) => UpdateSystemStatus();
        _clockTimer.Start();
        Loaded += async (_, _) =>
        {
            await LoadApplicationsAsync();
            RefreshDesktopIcons();
            ApplyAppearance();
            UpdateSystemStatus();
        };
        Closing += (_, _) => _startSearchCancellation?.Cancel();
        SizeChanged += (_, _) =>
        {
            ClampOpenWindows();
            if (IsLoaded && !_isFullScreen) ApplyTaskbarPosition(_storage.GeneralSettings.TaskbarAutoHide && !TaskbarBorder.IsMouseOver);
        };
        StateChanged += (_, _) =>
        {
            WindowRestoreButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
            WindowRestoreButton.ToolTip = WindowState == WindowState.Maximized ? "Restore XOS window" : "Maximize XOS window";
        };
    }

    private async Task LoadApplicationsAsync()
    {
        try
        {
            var apps = await _storage.Profiles.GetApplicationsAsync(_storage.Profile.Id);
            _appsCache.Clear();
            _appsCache.AddRange(apps);
            if (_startLoaded) await PopulateStartMenuAsync(StartSearchBox.Text);
            RefreshPinnedTaskbar();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void RefreshDesktopIcons()
    {
        IconsCanvas.Children.Clear();
        if (!_storage.GeneralSettings.ShowDesktopIcons)
        {
            IconsCanvas.Visibility = Visibility.Collapsed;
            return;
        }
        IconsCanvas.Visibility = Visibility.Visible;
        var shortcuts = _storage.DesktopSettings.Shortcuts.Count > 0
            ? _storage.DesktopSettings.Shortcuts.ToList()
            : DefaultShortcuts();
        var desktop = _storage.Layout.GetProfileLocation(_storage.Profile.Id, "desktop");
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(desktop))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                var id = FileShortcutId(path);
                if (shortcuts.Any(item => item.Id == id)) continue;
                var name = Path.GetFileName(path);
                var relative = Path.GetRelativePath(_storage.Layout.GetProfilePath(_storage.Profile.Id), path).Replace('\\', '/');
                shortcuts.Add(new DesktopShortcutSetting
                {
                    Id = id, DisplayName = name, Target = relative, Kind = "file",
                    X = 24 + Math.Floor(shortcuts.Count / 6d) * 112,
                    Y = 20 + shortcuts.Count % 6 * 104
                });
            }
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "XOS desktop", MessageBoxButton.OK, MessageBoxImage.Warning); }

        shortcuts = _storage.DesktopSettings.SortBy switch
        {
            "Type" => shortcuts.OrderBy(item => Path.GetExtension(item.DisplayName), StringComparer.OrdinalIgnoreCase).ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "RecentlyModified" => shortcuts.OrderByDescending(GetShortcutWriteTime).ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList(),
            _ => shortcuts.OrderBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList()
        };
        if (_storage.DesktopSettings.AutoArrangeIcons)
            shortcuts = shortcuts.Select((item, index) => item with { X = 22 + Math.Floor(index / 6d) * 120, Y = 20 + index % 6 * 110 }).ToList();

        var iconSize = _storage.DesktopSettings.IconSize;
        foreach (var shortcut in shortcuts)
        {
            var button = new Button
            {
                Width = Math.Max(72, iconSize + 14), Height = iconSize + 36, Padding = new Thickness(5),
                Margin = new Thickness(0), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
                ToolTip = shortcut.Target, Tag = shortcut
            };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = IconGlyph(shortcut), FontSize = Math.Clamp(iconSize * 0.48, 20, 54),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5),
                Foreground = GetAccentBrush()
            });
            stack.Children.Add(new TextBlock
            {
                Text = shortcut.DisplayName, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center, MaxWidth = Math.Max(68, iconSize + 4),
                Foreground = Brushes.White,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.75 }
            });
            button.Content = stack;
            Canvas.SetLeft(button, shortcut.X);
            Canvas.SetTop(button, shortcut.Y);
            button.Click += DesktopIcon_Click;
            button.PreviewMouseLeftButtonDown += Icon_PreviewMouseLeftButtonDown;
            button.PreviewMouseMove += Icon_PreviewMouseMove;
            button.PreviewMouseLeftButtonUp += Icon_PreviewMouseLeftButtonUp;
            button.ContextMenu = CreateIconContextMenu(shortcut);
            IconsCanvas.Children.Add(button);
        }
    }

    private List<DesktopShortcutSetting> DefaultShortcuts() =>
    [
        new() { Id = "settings", DisplayName = "Settings", Target = "settings", Kind = "settings", X = 22, Y = 20 },
        new() { Id = "explorer", DisplayName = "Documents", Target = "documents", Kind = "location", X = 22, Y = 124 },
        new() { Id = "downloads", DisplayName = "Downloads", Target = "downloads", Kind = "location", X = 22, Y = 228 },
        new() { Id = "personal", DisplayName = "Personal files", Target = "personalfiles", Kind = "location", X = 22, Y = 332 },
        new() { Id = "apps", DisplayName = "Applications", Target = "applications", Kind = "applications", X = 124, Y = 20 },
        new() { Id = "browser", DisplayName = "Browser", Target = "browser", Kind = "browser", X = 124, Y = 124 }
    ];

    private string IconGlyph(DesktopShortcutSetting item)
    {
        if (item.Kind == "location" || item.Kind == "file")
        {
            if (item.Kind == "file")
            {
                var path = Path.GetFullPath(Path.Combine(_storage.Layout.GetProfilePath(_storage.Profile.Id), item.Target.Replace('/', Path.DirectorySeparatorChar)));
                return Directory.Exists(path) ? "📁" : "📄";
            }
            return "📁";
        }
        return item.Kind switch { "browser" => "🌐", "applications" or "app" => "▦", "settings" => "⚙", _ => "▧" };
    }

    private DateTime GetShortcutWriteTime(DesktopShortcutSetting item)
    {
        if (item.Kind != "file") return DateTime.MinValue;
        var path = Path.GetFullPath(Path.Combine(_storage.Layout.GetProfilePath(_storage.Profile.Id), item.Target.Replace('/', Path.DirectorySeparatorChar)));
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    private ContextMenu CreateIconContextMenu(DesktopShortcutSetting shortcut)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open" };
        open.Click += (_, _) => OpenShortcut(shortcut);
        menu.Items.Add(open);
        var rename = new MenuItem { Header = "Rename" };
        rename.Click += async (_, _) => await RenameShortcutAsync(shortcut);
        menu.Items.Add(rename);
        var remove = new MenuItem { Header = shortcut.Kind == "file" ? "Delete file" : "Remove shortcut" };
        remove.Click += async (_, _) => await RemoveShortcutAsync(shortcut);
        menu.Items.Add(remove);
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("New folder", CreateDesktopFolderAsync));
        menu.Items.Add(MakeMenuItem("New text document", CreateDesktopTextFileAsync));
        menu.Items.Add(new MenuItem { Header = "Refresh desktop", Command = new RelayCommand(RefreshDesktopIcons) });
        menu.Items.Add(new MenuItem { Header = "Personalize", Command = new RelayCommand(OpenSettings) });
        return menu;
    }

    private static MenuItem MakeMenuItem(string title, Func<Task> action)
    {
        var item = new MenuItem { Header = title };
        item.Click += async (_, _) => await action();
        return item;
    }

    private void Icon_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button) return;
        _draggedIcon = button;
        _iconPointer = e.GetPosition(IconsCanvas);
        _iconOrigin = new Point(Canvas.GetLeft(button), Canvas.GetTop(button));
        _iconMoved = false;
        button.CaptureMouse();
    }

    private void Icon_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_draggedIcon is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(IconsCanvas);
        if (!_iconMoved && Math.Abs(point.X - _iconPointer.X) + Math.Abs(point.Y - _iconPointer.Y) < 6) return;
        _iconMoved = true;
        Canvas.SetLeft(_draggedIcon, Math.Max(0, _iconOrigin.X + point.X - _iconPointer.X));
        Canvas.SetTop(_draggedIcon, Math.Max(0, _iconOrigin.Y + point.Y - _iconPointer.Y));
    }

    private async void Icon_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedIcon is null) return;
        var button = _draggedIcon;
        button.ReleaseMouseCapture();
        if (_iconMoved)
        {
            _ignoreIconClick = true;
            var shortcut = (DesktopShortcutSetting)button.Tag;
            var updated = _storage.DesktopSettings.Shortcuts.Count > 0 ? _storage.DesktopSettings.Shortcuts.ToList() : DefaultShortcuts();
            var index = updated.FindIndex(item => item.Id == shortcut.Id);
            if (index >= 0) updated[index] = shortcut with { X = Canvas.GetLeft(button), Y = Canvas.GetTop(button) };
            else updated.Add(shortcut with { X = Canvas.GetLeft(button), Y = Canvas.GetTop(button) });
            await _storage.SaveDesktopSettingsAsync(_storage.DesktopSettings with { Shortcuts = updated });
        }
        _draggedIcon = null;
    }

    private void DesktopIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_ignoreIconClick) { _ignoreIconClick = false; return; }
        if (sender is Button { Tag: DesktopShortcutSetting shortcut }) OpenShortcut(shortcut);
    }

    private void OpenShortcut(DesktopShortcutSetting shortcut)
    {
        try
        {
            switch (shortcut.Kind)
            {
                case "location": OpenExplorer(_storage.Layout.GetProfileLocation(_storage.Profile.Id, shortcut.Target)); break;
                case "file":
                    var path = Path.GetFullPath(Path.Combine(_storage.Layout.GetProfilePath(_storage.Profile.Id), shortcut.Target.Replace('/', Path.DirectorySeparatorChar)));
                    if (Directory.Exists(path)) OpenExplorer(path); else _files.Open(path);
                    break;
                case "settings": OpenSettings(); break;
                case "applications": OpenApplications(); break;
                case "browser": OpenBrowser(); break;
                case "app":
                    var app = _appsCache.FirstOrDefault(item => item.Id == shortcut.Target);
                    if (app is not null) LaunchApplication(app);
                    break;
                case "explorer": OpenExplorer(_storage.Layout.GetProfilePath(_storage.Profile.Id)); break;
            }
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task RenameShortcutAsync(DesktopShortcutSetting shortcut)
    {
        var name = InputDialog.Show(this, "Rename desktop item", "New name", shortcut.DisplayName);
        if (name is null) return;
        try
        {
            var list = _storage.DesktopSettings.Shortcuts.Count > 0 ? _storage.DesktopSettings.Shortcuts.ToList() : DefaultShortcuts();
            var index = list.FindIndex(item => item.Id == shortcut.Id);
            if (shortcut.Kind == "file")
            {
                var path = Path.GetFullPath(Path.Combine(_storage.Layout.GetProfilePath(_storage.Profile.Id), shortcut.Target.Replace('/', Path.DirectorySeparatorChar)));
                _files.Rename(path, name);
                RefreshDesktopIcons();
                return;
            }
            if (index < 0) list.Add(shortcut with { DisplayName = name });
            else list[index] = list[index] with { DisplayName = name };
            await _storage.SaveDesktopSettingsAsync(_storage.DesktopSettings with { Shortcuts = list });
            RefreshDesktopIcons();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task RemoveShortcutAsync(DesktopShortcutSetting shortcut)
    {
        if (shortcut.Kind == "file")
        {
            if (MessageBox.Show(this, $"Delete '{shortcut.DisplayName}' from the XOS Desktop?", "Confirm delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try
            {
                var path = Path.GetFullPath(Path.Combine(_storage.Layout.GetProfilePath(_storage.Profile.Id), shortcut.Target.Replace('/', Path.DirectorySeparatorChar)));
                _files.Delete(path);
                RefreshDesktopIcons();
            }
            catch (Exception ex) { ShowError(ex); }
            return;
        }
        if (MessageBox.Show(this, $"Remove the '{shortcut.DisplayName}' shortcut from the desktop?", "Remove shortcut", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var list = _storage.DesktopSettings.Shortcuts.Count > 0 ? _storage.DesktopSettings.Shortcuts.ToList() : DefaultShortcuts();
        list.RemoveAll(item => item.Id == shortcut.Id);
        await _storage.SaveDesktopSettingsAsync(_storage.DesktopSettings with { Shortcuts = list });
        RefreshDesktopIcons();
    }

    private async Task CreateDesktopFolderAsync()
    {
        var name = InputDialog.Show(this, "New desktop folder", "Folder name", "New folder");
        if (name is null) return;
        try { _files.CreateFolder(_storage.Layout.GetProfileLocation(_storage.Profile.Id, "desktop"), name); RefreshDesktopIcons(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task CreateDesktopTextFileAsync()
    {
        var name = InputDialog.Show(this, "New text document", "File name", "New document.txt");
        if (name is null) return;
        try { _files.CreateTextFile(_storage.Layout.GetProfileLocation(_storage.Profile.Id, "desktop"), name); RefreshDesktopIcons(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Desktop_DragOver(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void Desktop_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var target = _storage.Layout.GetProfileLocation(_storage.Profile.Id, "desktop");
        try
        {
            foreach (var path in (string[])e.Data.GetData(DataFormats.FileDrop)!)
            {
                if (!File.Exists(path)) continue;
                var name = Path.GetFileName(path);
                var destination = Path.Combine(target, name);
                if (File.Exists(destination) || Directory.Exists(destination))
                    destination = Path.Combine(target, $"{Path.GetFileNameWithoutExtension(name)} - imported {DateTime.Now:HHmmss}{Path.GetExtension(name)}");
                await Task.Run(() => File.Copy(path, destination, overwrite: false));
            }
            RefreshDesktopIcons();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void OpenExplorer(string? path = null)
    {
        _explorerNumber++;
        var view = new ExplorerView(_storage, path);
        OpenInternalWindow("explorer-" + _explorerNumber, "File Explorer", view, 900, 590, allowMultiple: true, geometryKey: "explorer");
    }

    private void OpenSettings()
    {
        var view = new SettingsView(_storage);
        view.SettingsSaved += (_, _) => { ApplyAppearance(); RefreshDesktopIcons(); };
        OpenInternalWindow("settings", "Settings", view, 780, 650, geometryKey: "settings");
    }

    private void OpenApplications()
    {
        var view = new ApplicationManagerView(_storage);
        view.ApplicationsChanged += async (_, _) => { await LoadApplicationsAsync(); RefreshDesktopIcons(); };
        OpenInternalWindow("applications", "Application Manager", view, 1020, 650, geometryKey: "applications");
    }

    private void OpenBrowser() => OpenInternalWindow("browser", "XOS Browser", new BrowserView(_storage), 1000, 650, geometryKey: "browser");

    private void OpenInternalWindow(string key, string title, UserControl content, double width, double height, bool allowMultiple = false, string? geometryKey = null)
    {
        if (!allowMultiple && _windows.TryGetValue(key, out var existing)) { existing.Restore(); return; }
        if (allowMultiple) key += "-" + Guid.NewGuid().ToString("N")[..6];
        var preferenceKey = geometryKey ?? key;
        _storage.DesktopSettings.WindowGeometry.TryGetValue(preferenceKey, out var geometry);
        var maxWidth = Math.Max(480, WindowCanvas.ActualWidth);
        var maxHeight = Math.Max(320, WindowCanvas.ActualHeight);
        width = Math.Clamp(geometry?.Width ?? width, 420, maxWidth);
        height = Math.Clamp(geometry?.Height ?? height, 260, maxHeight);
        var window = new XosInternalWindow(key, title, content, width, height)
        {
            MaximizeBoundsProvider = () => new Rect(0, 0, Math.Max(420, WindowCanvas.ActualWidth), Math.Max(260, WindowCanvas.ActualHeight)),
            Opacity = _storage.GeneralSettings.AnimationsEnabled ? 0 : 1
        };
        if (_storage.GeneralSettings.AnimationsEnabled)
            window.Loaded += (_, _) => window.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        var defaultX = Math.Max(40, (WindowCanvas.ActualWidth - width) / 2 + (_windows.Count % 4) * 24);
        var defaultY = Math.Max(28, (WindowCanvas.ActualHeight - height) / 2 + (_windows.Count % 4) * 20);
        Canvas.SetLeft(window, Math.Clamp(geometry?.X ?? defaultX, 0, Math.Max(0, WindowCanvas.ActualWidth - width)));
        Canvas.SetTop(window, Math.Clamp(geometry?.Y ?? defaultY, 0, Math.Max(0, WindowCanvas.ActualHeight - height)));
        window.PreviewMouseDown += (_, _) => ActivateWindow(window);
        window.Activated += (_, _) => ActivateWindow(window);
        window.Minimized += (_, _) => UpdateWindowButton(window);
        window.Closed += async (_, _) => await CloseWindowAsync(window, preferenceKey);
        WindowCanvas.Children.Add(window);
        _windows[key] = window;
        var button = new Button { Content = title, Tag = key, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(3, 2, 3, 2), MinWidth = 72, ToolTip = title };
        button.Click += (_, _) => ToggleWindow(window);
        _windowButtons[key] = button;
        RunningPanel.Children.Add(button);
        ActivateWindow(window);
    }

    private void ActivateWindow(XosInternalWindow window)
    {
        if (window.IsMinimized) window.Restore();
        Canvas.SetZIndex(window, ++_windowZ);
        _activeWindowKey = window.Key;
        ActiveWindowText.Text = window.Title;
        UpdateWindowButton(window);
    }

    private void ToggleWindow(XosInternalWindow window)
    {
        if (window.IsMinimized) { window.Restore(); return; }
        if (window.Visibility == Visibility.Visible) { window.MinimizeFromOwner(); return; }
        window.Restore();
    }

    private async Task CloseWindowAsync(XosInternalWindow window, string preferenceKey)
    {
        if (!window.IsMaximized && !window.IsMinimized)
        {
            var map = new Dictionary<string, WindowGeometry>(_storage.DesktopSettings.WindowGeometry, StringComparer.OrdinalIgnoreCase)
            {
                [preferenceKey] = new WindowGeometry(Canvas.GetLeft(window), Canvas.GetTop(window), window.Width, window.Height)
            };
            await _storage.SaveDesktopSettingsAsync(_storage.DesktopSettings with { WindowGeometry = map });
        }
        WindowCanvas.Children.Remove(window);
        _windows.Remove(window.Key);
        _windowButtons.Remove(window.Key);
        var button = RunningPanel.Children.OfType<Button>().FirstOrDefault(item => Equals(item.Tag, window.Key));
        if (button is not null) RunningPanel.Children.Remove(button);
        if (_activeWindowKey == window.Key)
        {
            var next = _windows.Values.Where(item => !item.IsMinimized && item.Visibility == Visibility.Visible)
                .OrderByDescending(Canvas.GetZIndex).FirstOrDefault();
            if (next is null)
            {
                _activeWindowKey = null;
                ActiveWindowText.Text = "XOS Desktop";
            }
            else ActivateWindow(next);
        }
    }

    private void UpdateWindowButton(XosInternalWindow window)
    {
        if (!_windowButtons.TryGetValue(window.Key, out var button)) return;
        button.Content = window.IsMinimized ? window.Title : "• " + window.Title;
        button.Background = window.IsMinimized ? new SolidColorBrush(Color.FromRgb(38, 58, 73)) : new SolidColorBrush(Color.FromRgb(8, 126, 170));
    }

    private void RefreshPinnedTaskbar()
    {
        var pinned = _appsCache.Where(app => app.IsPinned).ToArray();
        foreach (var app in pinned)
        {
            if (_windowButtons.ContainsKey("pinned:" + app.Id)) continue;
            var button = new Button { Content = app.DisplayName, Tag = "pinned:" + app.Id, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(3, 2, 3, 2), ToolTip = app.DisplayName };
            button.Click += (_, _) => LaunchApplication(app);
            RunningPanel.Children.Insert(Math.Max(0, RunningPanel.Children.Count - _windows.Count), button);
            _windowButtons["pinned:" + app.Id] = button;
        }
        foreach (var key in _windowButtons.Keys.Where(key => key.StartsWith("pinned:", StringComparison.Ordinal) && pinned.All(app => key != "pinned:" + app.Id)).ToArray())
        {
            RunningPanel.Children.Remove(_windowButtons[key]);
            _windowButtons.Remove(key);
        }
    }

    private void ClampOpenWindows()
    {
        var bounds = new Rect(0, 0, Math.Max(420, WindowCanvas.ActualWidth), Math.Max(260, WindowCanvas.ActualHeight));
        foreach (var window in _windows.Values.Where(window => !window.IsMinimized))
        {
            if (window.IsMaximized)
            {
                window.UpdateMaximizeBounds(bounds);
                continue;
            }
            Canvas.SetLeft(window, Math.Clamp(Canvas.GetLeft(window), 0, Math.Max(0, WindowCanvas.ActualWidth - 80)));
            Canvas.SetTop(window, Math.Clamp(Canvas.GetTop(window), 0, Math.Max(0, WindowCanvas.ActualHeight - 60)));
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 || (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Alt))
        {
            SetFullScreen(!_isFullScreen);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isFullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && StartPanel.Visibility == Visibility.Visible)
        {
            StartPanel.Visibility = Visibility.Collapsed;
            Focus();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            OpenSettings();
            e.Handled = true;
            return;
        }

        var launcherChord = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt);
        if (!launcherChord) return;
        switch (e.Key)
        {
            case Key.S: Start_Click(this, new RoutedEventArgs()); break;
            case Key.E: Explorer_Click(this, new RoutedEventArgs()); break;
            case Key.B: Browser_Click(this, new RoutedEventArgs()); break;
            default: return;
        }
        e.Handled = true;
    }

    private void WindowMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void WindowRestore_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        WindowRestoreButton.ToolTip = WindowState == WindowState.Maximized ? "Restore XOS window" : "Maximize XOS window";
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        StartPanel.Visibility = StartPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (StartPanel.Visibility != Visibility.Visible) return;
        _startLoaded = true;
        _ = PopulateStartMenuAsync(StartSearchBox.Text);
        StartSearchBox.Focus();
        StartSearchBox.SelectAll();
    }

    private void CloseStart_Click(object sender, RoutedEventArgs e) => StartPanel.Visibility = Visibility.Collapsed;
    private void Settings_Click(object sender, RoutedEventArgs e) { StartPanel.Visibility = Visibility.Collapsed; OpenSettings(); }
    private void ToggleFullScreen_Click(object sender, RoutedEventArgs e)
    {
        StartPanel.Visibility = Visibility.Collapsed;
        SetFullScreen(!_isFullScreen);
    }
    private void Explorer_Click(object sender, RoutedEventArgs e) => OpenExplorer(_storage.Layout.GetProfileLocation(_storage.Profile.Id, "documents"));
    private void Applications_Click(object sender, RoutedEventArgs e) => OpenApplications();
    private void Browser_Click(object sender, RoutedEventArgs e) => OpenBrowser();
    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        try { XosRestart.Start(_storage.Layout.Root); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void StartSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_startLoaded || StartPanel.Visibility != Visibility.Visible) return;
        _startSearchCancellation?.Cancel();
        _startSearchCancellation?.Dispose();
        _startSearchCancellation = new CancellationTokenSource();
        var token = _startSearchCancellation.Token;
        try { await Task.Delay(250, token); await PopulateStartMenuAsync(StartSearchBox.Text, token); }
        catch (OperationCanceledException) { }
    }

    private async Task PopulateStartMenuAsync(string query, CancellationToken token = default)
    {
        try
        {
            var apps = await _storage.Profiles.GetApplicationsAsync(_storage.Profile.Id, token);
            _appsCache.Clear(); _appsCache.AddRange(apps);
            PinnedAppsPanel.Children.Clear();
            foreach (var app in apps.Where(app => app.IsPinned).Take(12))
            {
                var pinned = new Button { Content = app.DisplayName, Width = 90, Height = 62, Tag = app.Id, ToolTip = app.Category };
                pinned.Click += (_, _) => { StartPanel.Visibility = Visibility.Collapsed; LaunchApplication(app); };
                PinnedAppsPanel.Children.Add(pinned);
            }

            StartResultsPanel.Children.Clear();
            if (string.IsNullOrWhiteSpace(query))
            {
                var recentApps = await _storage.Profiles.GetRecentApplicationsAsync(_storage.Profile.Id, 6, token);
                if (recentApps.Count > 0)
                {
                    AddStartHeader("Recently opened apps");
                    foreach (var app in recentApps) AddStartResult(app.DisplayName, app.Category, () => { StartPanel.Visibility = Visibility.Collapsed; LaunchApplication(app); });
                }
                var recentFiles = await _storage.Profiles.GetRecentFilesAsync(_storage.Profile.Id, 6, token);
                if (recentFiles.Count > 0)
                {
                    AddStartHeader("Recently opened files");
                    foreach (var file in recentFiles.Where(file => File.Exists(file.Path)))
                        AddStartResult(Path.GetFileName(file.Path), file.Path, () => OpenRecentFile(file.Path));
                }
                foreach (var group in apps.GroupBy(app => app.Category).OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    AddStartHeader(group.Key);
                    foreach (var app in group) AddStartResult(app.DisplayName, app.ExecutablePath, () => { StartPanel.Visibility = Visibility.Collapsed; LaunchApplication(app); });
                }
                if (apps.Count == 0) AddStartResult("No registered applications", "Open Application Manager to add an EXE", OpenApplications);
                return;
            }

            var matches = apps.Where(app => app.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) || app.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            foreach (var app in matches) AddStartResult(app.DisplayName, "Application - " + app.Category, () => { StartPanel.Visibility = Visibility.Collapsed; LaunchApplication(app); });
            var files = await _files.SearchProfileAsync(_storage.Profile.Id, query, _storage.GeneralSettings.ShowHiddenFiles, token);
            foreach (var file in files) AddStartResult(file.Name, file.FullPath, () => OpenRecentFile(file.FullPath));
            if (matches.Length == 0 && files.Count == 0) AddStartResult("No matches", "Searches real XOS apps and profile folders on this USB", () => { });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AddStartResult("Search error", ex.Message, () => ShowError(ex)); }
    }

    private void AddStartHeader(string text) => StartResultsPanel.Children.Add(new TextBlock
    {
        Text = text.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(Color.FromRgb(128, 154, 170)), Margin = new Thickness(4, 8, 4, 3)
    });

    private void AddStartResult(string title, string detail, Action action)
    {
        var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(1, 2, 1, 2), Background = new SolidColorBrush(Color.FromRgb(34, 52, 65)) };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = detail, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(155, 176, 190)), TextTrimming = TextTrimming.CharacterEllipsis });
        button.Content = panel;
        button.Click += (_, _) => action();
        StartResultsPanel.Children.Add(button);
    }

    private void OpenRecentFile(string path)
    {
        try { _files.Open(path); _ = _storage.Profiles.RecordFileOpenAsync(_storage.Profile.Id, path); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void LaunchApplication(PortableApplication app)
    {
        try
        {
            var mode = Enum.TryParse<PortableMode>(app.PortableMode, true, out var parsed) ? parsed : PortableMode.StandardWindows;
            var report = _compatibility.Analyze(app.ExecutablePath, mode);
            if (MessageBox.Show(this, report.ToString() + Environment.NewLine + Environment.NewLine + "Continue launching this executable?", "Application compatibility", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            using var process = _launcher.Start(app, _storage.Profile.Id);
            _ = _storage.Profiles.RecordApplicationLaunchAsync(_storage.Profile.Id, app.Id);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ApplyAppearance()
    {
        ProfileNameText.Text = _storage.GeneralSettings.ProfileName;
        var settings = _storage.GeneralSettings;
        var (desktopColor, surfaceColor, borderColor, buttonColor, hoverColor, textColor, headerColor) = settings.Theme switch
        {
            XosTheme.Light => (Color.FromRgb(226, 237, 245), Color.FromRgb(243, 248, 251), Color.FromRgb(135, 160, 177), Color.FromRgb(220, 232, 241), Color.FromRgb(199, 218, 231), Color.FromRgb(24, 48, 62), Color.FromRgb(224, 235, 242)),
            XosTheme.Ocean => (Color.FromRgb(8, 34, 48), Color.FromRgb(13, 53, 68), Color.FromRgb(43, 112, 132), Color.FromRgb(20, 67, 83), Color.FromRgb(31, 92, 111), Color.FromRgb(235, 247, 250), Color.FromRgb(9, 48, 62)),
            XosTheme.Forest => (Color.FromRgb(17, 39, 31), Color.FromRgb(30, 59, 45), Color.FromRgb(74, 128, 91), Color.FromRgb(40, 76, 55), Color.FromRgb(53, 99, 70), Color.FromRgb(239, 248, 240), Color.FromRgb(24, 54, 38)),
            XosTheme.Rose => (Color.FromRgb(48, 27, 40), Color.FromRgb(73, 42, 59), Color.FromRgb(145, 83, 111), Color.FromRgb(87, 47, 68), Color.FromRgb(112, 61, 86), Color.FromRgb(255, 241, 248), Color.FromRgb(59, 32, 48)),
            _ => (Color.FromRgb(15, 27, 37), Color.FromRgb(26, 42, 54), Color.FromRgb(66, 96, 119), Color.FromRgb(38, 58, 73), Color.FromRgb(53, 84, 106), Color.FromRgb(243, 248, 252), Color.FromRgb(23, 39, 52))
        };
        var isLight = settings.Theme == XosTheme.Light;
        var textBrush = new SolidColorBrush(textColor);
        var surfaceBrush = new SolidColorBrush(surfaceColor);
        var borderBrush = new SolidColorBrush(borderColor);
        DesktopBackground.Background = new SolidColorBrush(desktopColor);
        FontFamily = new FontFamily(settings.FontFamily);
        FontSize = settings.FontSize;
        Foreground = textBrush;
        Background = new SolidColorBrush(desktopColor);
        Application.Current.Resources["XOSTextPrimary"] = textBrush;
        Application.Current.Resources["XOSButtonBackground"] = new SolidColorBrush(buttonColor);
        Application.Current.Resources["XOSButtonBorder"] = borderBrush;
        Application.Current.Resources["XOSButtonHover"] = new SolidColorBrush(hoverColor);
        Application.Current.Resources["XOSWindowSurface"] = new SolidColorBrush(isLight ? surfaceColor : Color.FromRgb(24, 39, 50));
        Application.Current.Resources["XOSWindowHeader"] = new SolidColorBrush(headerColor);
        TopMenuBar.BorderBrush = borderBrush;
        TaskbarBorder.BorderBrush = borderBrush;
        StartPanel.Background = new SolidColorBrush(Color.FromArgb(245, surfaceColor.R, surfaceColor.G, surfaceColor.B));
        StartPanel.BorderBrush = borderBrush;
        StartSearchBox.Background = new SolidColorBrush(isLight ? Color.FromRgb(232, 241, 247) : Color.FromRgb(34, 55, 70));
        StartSearchBox.Foreground = textBrush;
        ActiveWindowText.Foreground = textBrush;
        ClockText.Foreground = textBrush;
        DateText.Foreground = textBrush;
        DriveStatusText.Foreground = textBrush;
        ProfileNameText.Foreground = textBrush;
        if (!string.IsNullOrWhiteSpace(settings.WallpaperPath))
        {
            try
            {
                var parts = settings.WallpaperPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
                var wallpaper = _storage.Layout.GetProfilePath(_storage.Profile.Id, parts);
                if (File.Exists(wallpaper))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit(); bitmap.UriSource = new Uri(wallpaper, UriKind.Absolute);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.EndInit();
                    var imageBrush = new ImageBrush(bitmap) { Stretch = settings.WallpaperStyle switch
                    {
                        WallpaperStyle.Fit => Stretch.Uniform,
                        WallpaperStyle.Stretch => Stretch.Fill,
                        WallpaperStyle.Center => Stretch.None,
                        WallpaperStyle.Tile => Stretch.Fill,
                        _ => Stretch.UniformToFill
                    } };
                    if (settings.WallpaperStyle == WallpaperStyle.Center)
                    {
                        imageBrush.AlignmentX = AlignmentX.Center;
                        imageBrush.AlignmentY = AlignmentY.Center;
                    }
                    else if (settings.WallpaperStyle == WallpaperStyle.Tile)
                    {
                        imageBrush.TileMode = TileMode.Tile;
                        imageBrush.Viewport = new Rect(0, 0, 256, 256);
                        imageBrush.ViewportUnits = BrushMappingMode.Absolute;
                    }
                    DesktopBackground.Background = imageBrush;
                }
            }
            catch (Exception ex) { MessageBox.Show(this, "XOS could not load the saved wallpaper: " + ex.Message, "XOS personalization", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        var color = (Color)ColorConverter.ConvertFromString(settings.AccentColor);
        var accentBrush = new SolidColorBrush(color);
        Application.Current.Resources["XOSAccent"] = accentBrush;
        Application.Current.Resources["XOSAccentBrush"] = accentBrush;
        var alpha = (byte)Math.Clamp(settings.TaskbarOpacity * 255, 0, 255);
        TaskbarBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, surfaceColor.R, surfaceColor.G, surfaceColor.B));
        TopMenuBar.Background = new SolidColorBrush(Color.FromArgb(alpha, surfaceColor.R, surfaceColor.G, surfaceColor.B));
        TaskbarBorder.Opacity = 1;
        BatteryButton.Visibility = settings.ShowHostStatus ? Visibility.Visible : Visibility.Collapsed;
        NetworkButton.Visibility = settings.ShowHostStatus ? Visibility.Visible : Visibility.Collapsed;
        VolumeButton.Visibility = settings.ShowHostStatus ? Visibility.Visible : Visibility.Collapsed;
        DriveStatusText.Visibility = settings.ShowHostStatus ? Visibility.Visible : Visibility.Collapsed;
        DateText.Visibility = settings.ShowDate ? Visibility.Visible : Visibility.Collapsed;
        var dockButtons = new (Button Button, string Glyph, string Label)[]
        {
            (StartDockButton, "✦", "Start"), (FilesDockButton, "▣", "Files"),
            (AppsDockButton, "▦", "Apps"), (BrowserDockButton, "◉", "Browser")
        };
        foreach (var (button, glyph, label) in dockButtons)
        {
            button.Content = settings.ShowDockLabels ? CreateDockLabel(glyph, label) : glyph;
            button.FontSize = Math.Clamp(settings.TaskbarIconSize * 0.62, 18, 30);
            button.Width = Math.Clamp(settings.TaskbarIconSize + 16, 56, 80);
            button.Height = settings.ShowDockLabels ? Math.Clamp(settings.TaskbarIconSize + 36, 72, 96) : Math.Clamp(settings.TaskbarIconSize + 18, 52, 74);
            button.Padding = new Thickness(4);
        }
        foreach (var button in _taskbarItems.OfType<Button>().Concat(RunningPanel.Children.OfType<Button>()).Distinct())
        {
            if (button == StartDockButton || button == FilesDockButton || button == AppsDockButton || button == BrowserDockButton) continue;
            button.FontSize = Math.Clamp(settings.TaskbarIconSize / 3.2, 9, 18);
            button.Padding = new Thickness(Math.Clamp(settings.TaskbarIconSize / 5d, 5, 14), 4, Math.Clamp(settings.TaskbarIconSize / 5d, 5, 14), 4);
        }
        NetworkButton.Content = NetworkInterface.GetAllNetworkInterfaces().Any(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            ? "Online" : "Offline";
        NetworkButton.ToolTip = "Opens Windows network settings. XOS reads status only.";
        ApplyTaskbarPosition(settings.TaskbarAutoHide);
        if (_isFullScreen) ApplyFullScreenLayout();
        else if (settings.StartInFullscreen) SetFullScreen(true);
    }

    private static StackPanel CreateDockLabel(string glyph, string label)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = glyph, FontSize = 23, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = label, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center });
        return panel;
    }

    private Brush GetAccentBrush() => Application.Current.Resources["XOSAccent"] as Brush ?? new SolidColorBrush(Color.FromRgb(53, 198, 244));

    private void ApplyTaskbarPosition(bool collapsed)
    {
        var position = _storage.GeneralSettings.TaskbarPosition;
        var labeledDock = _storage.GeneralSettings.ShowDockLabels;
        var vertical = position is TaskbarPosition.Left or TaskbarPosition.Right;
        var center = !vertical && _storage.GeneralSettings.TaskbarAlignment == TaskbarAlignment.Center;
        if (vertical != _verticalTaskbar || center != _centerTaskbarLayout)
        {
            if (TaskbarBorder.Child is Panel oldPanel) oldPanel.Children.Clear();
            if (vertical)
            {
                var stack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
                foreach (var item in _taskbarItems) stack.Children.Add(item);
                TaskbarBorder.Child = stack;
                RunningPanel.Orientation = Orientation.Vertical;
                RunningScrollViewer.Width = 72;
                RunningScrollViewer.MaxHeight = 480;
                RunningScrollViewer.MaxWidth = double.PositiveInfinity;
                RunningScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                RunningScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            else if (center)
            {
                var dock = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                foreach (var item in _taskbarItems) dock.Children.Add(item);
                RunningScrollViewer.Width = double.NaN;
                RunningScrollViewer.MaxWidth = 560;
                RunningScrollViewer.MaxHeight = double.PositiveInfinity;
                RunningScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                RunningScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                TaskbarBorder.Child = dock;
                RunningPanel.Orientation = Orientation.Horizontal;
            }
            else
            {
                var dock = new DockPanel { LastChildFill = true };
                foreach (var item in _taskbarItems) dock.Children.Add(item);
                TaskbarBorder.Child = dock;
                RunningPanel.Orientation = Orientation.Horizontal;
                RunningScrollViewer.Width = double.NaN;
                RunningScrollViewer.MaxWidth = 560;
                RunningScrollViewer.MaxHeight = double.PositiveInfinity;
                RunningScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                RunningScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            _verticalTaskbar = vertical;
            _centerTaskbarLayout = center;
        }
        if (ShellRoot.ColumnDefinitions.Count == 0)
        {
            ShellRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ShellRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        }
        var rows = ShellRoot.RowDefinitions;
        var columns = ShellRoot.ColumnDefinitions;
        if (vertical)
        {
            rows[0].Height = new GridLength(1, GridUnitType.Star); rows[1].Height = new GridLength(0);
            if (position == TaskbarPosition.Left)
            {
                columns[0].Width = new GridLength(collapsed ? 8 : (labeledDock ? 96 : 78), GridUnitType.Pixel); columns[1].Width = new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(TaskbarBorder, 0); Grid.SetColumn(DesktopArea, 1);
            }
            else
            {
                columns[0].Width = new GridLength(1, GridUnitType.Star); columns[1].Width = new GridLength(collapsed ? 8 : (labeledDock ? 96 : 78), GridUnitType.Pixel);
                Grid.SetColumn(DesktopArea, 0); Grid.SetColumn(TaskbarBorder, 1);
            }
            Grid.SetRow(DesktopArea, 0); Grid.SetRow(TaskbarBorder, 0);
            TaskbarBorder.Width = collapsed ? 8 : (labeledDock ? 96 : 78); TaskbarBorder.Height = double.NaN; TaskbarBorder.Padding = new Thickness(4); TaskbarBorder.Margin = new Thickness(0);
        }
        else
        {
            columns[0].Width = new GridLength(1, GridUnitType.Star); columns[1].Width = new GridLength(0);
            if (position == TaskbarPosition.Top)
            {
                rows[0].Height = new GridLength(collapsed ? 8 : (labeledDock ? 72 : 50), GridUnitType.Pixel); rows[1].Height = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(TaskbarBorder, 0); Grid.SetRow(DesktopArea, 1);
            }
            else
            {
                rows[0].Height = new GridLength(1, GridUnitType.Star); rows[1].Height = new GridLength(collapsed ? 8 : (position == TaskbarPosition.Bottom ? (labeledDock ? 104 : 86) : (labeledDock ? 72 : 50)), GridUnitType.Pixel);
                Grid.SetRow(DesktopArea, 0); Grid.SetRow(TaskbarBorder, 1);
            }
            Grid.SetColumn(TaskbarBorder, 0); Grid.SetColumn(DesktopArea, 0);
            var floatingDock = position == TaskbarPosition.Bottom;
            TaskbarBorder.Height = collapsed ? 8 : (floatingDock ? (labeledDock ? 92 : 68) : (labeledDock ? 72 : 50));
            TaskbarBorder.Width = double.NaN;
            TaskbarBorder.MaxWidth = floatingDock ? Math.Max(380, Math.Min(1120, ActualWidth - 32)) : double.PositiveInfinity;
            TaskbarBorder.Padding = floatingDock ? new Thickness(9, 4, 9, 4) : new Thickness(8, 4, 8, 4);
            TaskbarBorder.Margin = floatingDock ? new Thickness(center ? 0 : 16, 0, 0, 9) : new Thickness(0);
            TaskbarBorder.HorizontalAlignment = floatingDock ? (center ? HorizontalAlignment.Center : HorizontalAlignment.Left) : HorizontalAlignment.Stretch;
            TaskbarBorder.VerticalAlignment = floatingDock ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        }
        if (vertical && TaskbarBorder.Child is StackPanel bar) bar.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (vertical) { TaskbarBorder.HorizontalAlignment = HorizontalAlignment.Stretch; TaskbarBorder.VerticalAlignment = VerticalAlignment.Stretch; }
        else if (position == TaskbarPosition.Top) { TaskbarBorder.HorizontalAlignment = HorizontalAlignment.Stretch; TaskbarBorder.VerticalAlignment = VerticalAlignment.Stretch; }
        TaskbarBorder.Opacity = collapsed ? 0.16 : 1;
    }

    private void TaskbarBorder_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_storage.GeneralSettings.TaskbarAutoHide) ApplyTaskbarPosition(collapsed: false);
    }

    private void TaskbarBorder_MouseLeave(object sender, MouseEventArgs e)
    {
        ResetDockMagnification();
        if (_storage.GeneralSettings.TaskbarAutoHide) ApplyTaskbarPosition(collapsed: true);
    }

    private void TaskbarBorder_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_storage.GeneralSettings.DockMagnification) { ResetDockMagnification(); return; }
        var pointer = e.GetPosition(TaskbarBorder);
        var buttons = _taskbarItems.OfType<Button>().Concat(RunningPanel.Children.OfType<Button>()).Distinct();
        foreach (var button in buttons)
        {
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), TaskbarBorder);
            var distance = (center - pointer).Length;
            var strength = Math.Clamp(1 - distance / 130d, 0, 1);
            var scale = 1 + strength * 0.32;
            button.RenderTransformOrigin = new Point(0.5, 0.5);
            button.RenderTransform = new ScaleTransform(scale, scale);
        }
    }

    private void ResetDockMagnification()
    {
        foreach (var button in _taskbarItems.OfType<Button>().Concat(RunningPanel.Children.OfType<Button>()).Distinct())
            button.RenderTransform = Transform.Identity;
    }

    private void SetFullScreen(bool enabled)
    {
        if (_isFullScreen == enabled) return;
        if (enabled)
        {
            _windowedState = WindowState;
            _windowedResizeMode = ResizeMode;
            _windowedBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            _isFullScreen = true;
            ApplyFullScreenLayout();
            return;
        }

        _isFullScreen = false;
        Topmost = false;
        ResizeMode = _windowedResizeMode;
        TopMenuBar.Visibility = Visibility.Visible;
        TaskbarBorder.Visibility = Visibility.Visible;
        DesktopArea.RowDefinitions[0].Height = new GridLength(54);
        Grid.SetRowSpan(DesktopArea, 1);
        Grid.SetColumnSpan(DesktopArea, 1);
        ApplyTaskbarPosition(_storage.GeneralSettings.TaskbarAutoHide && !TaskbarBorder.IsMouseOver);
        if (_windowedState == WindowState.Normal)
        {
            Left = _windowedBounds.Left;
            Top = _windowedBounds.Top;
            Width = Math.Max(MinWidth, _windowedBounds.Width);
            Height = Math.Max(MinHeight, _windowedBounds.Height);
        }
        WindowState = _windowedState;
    }

    private void ApplyFullScreenLayout()
    {
        TopMenuBar.Visibility = Visibility.Collapsed;
        TaskbarBorder.Visibility = Visibility.Collapsed;
        DesktopArea.RowDefinitions[0].Height = new GridLength(0);
        ShellRoot.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        ShellRoot.RowDefinitions[1].Height = new GridLength(0);
        if (ShellRoot.ColumnDefinitions.Count == 0)
        {
            ShellRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ShellRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        }
        ShellRoot.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        ShellRoot.ColumnDefinitions[1].Width = new GridLength(0);
        Grid.SetRow(DesktopArea, 0);
        Grid.SetColumn(DesktopArea, 0);
        Grid.SetRowSpan(DesktopArea, 2);
        Grid.SetColumnSpan(DesktopArea, 2);
    }

    private void UpdateSystemStatus()
    {
        ClockText.Text = DateTime.Now.ToString(_storage.GeneralSettings.Use24HourClock ? "HH:mm" : "h:mm tt");
        DateText.Text = DateTime.Now.ToString("ddd, d MMM");
        try
        {
            var root = Path.GetPathRoot(_storage.Layout.Root);
            if (root is not null)
            {
                var drive = new DriveInfo(root);
                DriveStatusText.Text = drive.IsReady ? $"USB {FormatSize(drive.AvailableFreeSpace)} free" : "USB unavailable";
            }
        }
        catch { DriveStatusText.Text = "USB unavailable"; }
        try
        {
            if (GetSystemPowerStatus(out var power) && power.BatteryFlag != 128 && power.BatteryLifePercent != 255)
            {
                BatteryButton.Content = $"Battery {power.BatteryLifePercent}%";
                BatteryButton.ToolTip = power.ACLineStatus == 1 ? "Plugged in" : "On battery";
            }
            else { BatteryButton.Content = "No battery"; BatteryButton.ToolTip = "No battery status is available on this PC."; }
        }
        catch { BatteryButton.Content = "Battery"; }
    }

    private void Battery_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this, Convert.ToString(BatteryButton.ToolTip) ?? "Battery status is unavailable.", "Host battery", MessageBoxButton.OK, MessageBoxImage.Information);
    private void Network_Click(object sender, RoutedEventArgs e) => OpenHostUri("ms-settings:network", "Windows network settings could not be opened.");

    private void Volume_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("sndvol.exe") { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void OpenHostUri(string uri, string message)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, message + Environment.NewLine + ex.Message, "XOS", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private static string FormatSize(long size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"]; double value = size; var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return $"{value:0.#} {units[index]}";
    }

    private static string FileShortcutId(string path) => "file-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..14];
    private static void ShowError(Exception ex) => MessageBox.Show(ex.Message, "XOS", MessageBoxButton.OK, MessageBoxImage.Error);
}
