using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.App.Browser;

public partial class BrowserView : UserControl
{
    private readonly StorageSession _storage;
    private readonly string _profileFolder;
    private bool _initializing;

    public BrowserView(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        _profileFolder = storage.Layout.GetProfileLocation(storage.Profile.Id, "browserdata");
        Loaded += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        if (_initializing) return;
        _initializing = true;
        try
        {
            Directory.CreateDirectory(_profileFolder);
            await LoadBookmarksAsync();
            await NewTabAsync();
            BrowserStatusText.Text = "Browser profile is stored on this drive.";
        }
        catch (Exception ex)
        {
            BrowserStatusText.Text = "WebView2 could not start: " + ex.Message;
            RuntimeHelpButton.Visibility = Visibility.Visible;
        }
    }

    private async Task NewTabAsync(string? address = null)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _profileFolder);
            var browser = new WebView2();
            var tab = new TabItem { Header = CreateTabHeader("New tab", null), Content = browser };
            BrowserTabs.Items.Add(tab);
            BrowserTabs.SelectedItem = tab;
            await browser.EnsureCoreWebView2Async(environment);
            browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            browser.CoreWebView2.NavigationStarting += (_, _) => BrowserStatusText.Text = "Loading page...";
            browser.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                if (BrowserTabs.SelectedItem == tab)
                {
                    AddressBox.Text = browser.Source?.ToString() ?? string.Empty;
                    BrowserStatusText.Text = "Browser profile data is stored on this drive. Websites may still use host services and network data.";
                }
                UpdateTabTitle(tab, browser.CoreWebView2.DocumentTitle);
            };
            browser.CoreWebView2.DownloadStarting += (_, args) =>
            {
                var name = Path.GetFileName(Uri.TryCreate(args.DownloadOperation.Uri, UriKind.Absolute, out var uri) ? uri.LocalPath : "download.bin");
                if (string.IsNullOrWhiteSpace(name)) name = "download.bin";
                var target = UniqueFilePath(_storage.Layout.GetProfileLocation(_storage.Profile.Id, "downloads"), name);
                args.ResultFilePath = target;
                BrowserStatusText.Text = "Downloading to " + target;
            };
            if (!string.IsNullOrWhiteSpace(address)) Navigate(address);
        }
        catch (Exception ex)
        {
            BrowserStatusText.Text = "WebView2 runtime is unavailable or could not initialize: " + ex.Message;
            RuntimeHelpButton.Visibility = Visibility.Visible;
        }
    }

    private void Navigate(string text)
    {
        if (ActiveBrowser() is not { CoreWebView2: not null } browser) return;
        var address = text.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            address = address.Contains('.') && !address.Contains(' ') ? "https://" + address : "https://www.google.com/search?q=" + Uri.EscapeDataString(address);
        }
        browser.CoreWebView2.Navigate(address);
    }

    private async Task LoadBookmarksAsync()
    {
        var bookmarks = await _storage.Profiles.GetBookmarksAsync(_storage.Profile.Id);
        BookmarksBox.ItemsSource = bookmarks;
    }

    private async void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        var browser = ActiveBrowser();
        var url = browser?.Source?.ToString();
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        var title = string.IsNullOrWhiteSpace(browser?.CoreWebView2?.DocumentTitle) ? uri.Host : browser.CoreWebView2.DocumentTitle;
        try
        {
            await _storage.Profiles.AddBookmarkAsync(_storage.Profile.Id, title, uri.AbsoluteUri);
            await LoadBookmarksAsync();
            BrowserStatusText.Text = "Bookmark saved on this drive.";
        }
        catch (Exception ex) { BrowserStatusText.Text = ex.Message; }
    }

    private async void NewTab_Click(object sender, RoutedEventArgs e) => await NewTabAsync();
    private void Go_Click(object sender, RoutedEventArgs e) => Navigate(AddressBox.Text);
    private void AddressBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Navigate(AddressBox.Text); }
    private void Back_Click(object sender, RoutedEventArgs e) { if (ActiveBrowser()?.CoreWebView2?.CanGoBack == true) ActiveBrowser()!.CoreWebView2.GoBack(); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (ActiveBrowser()?.CoreWebView2?.CanGoForward == true) ActiveBrowser()!.CoreWebView2.GoForward(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => ActiveBrowser()?.CoreWebView2?.Reload();

    private void BrowserTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BrowserTabs.SelectedItem is TabItem { Content: WebView2 browser }) AddressBox.Text = browser.Source?.ToString() ?? string.Empty;
    }

    private void BookmarksBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BookmarksBox.SelectedItem is BrowserBookmark bookmark)
        {
            BookmarksBox.SelectedItem = null;
            Navigate(bookmark.Url);
        }
    }

    private void RuntimeHelp_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
    }

    private WebView2? ActiveBrowser() => (BrowserTabs.SelectedItem as TabItem)?.Content as WebView2;

    private static UIElement CreateTabHeader(string title, Action? close)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) });
        if (close is not null)
        {
            var button = new Button { Content = "x", Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(0) };
            button.Click += (_, _) => close();
            panel.Children.Add(button);
        }
        return panel;
    }

    private static void UpdateTabTitle(TabItem tab, string title)
    {
        var button = new Button { Content = "x", Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(0) };
        button.Click += (_, _) => (tab.Parent as TabControl)?.Items.Remove(tab);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(title) ? "Page" : title, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) });
        panel.Children.Add(button);
        tab.Header = panel;
    }

    private static string UniqueFilePath(string folder, string fileName)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path)) return path;
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var index = 2;
        while (File.Exists(Path.Combine(folder, $"{name} ({index}){extension}"))) index++;
        return Path.Combine(folder, $"{name} ({index}){extension}");
    }
}
