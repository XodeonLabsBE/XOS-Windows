using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using XOS.App.Dialogs;
using XOS.Core.Explorer;
using XOS.Core.Storage;

namespace XOS.App.Explorer;

public partial class ExplorerView : UserControl
{
    private readonly StorageSession _storage;
    private readonly PortableFileService _files;
    private readonly ObservableCollection<FileEntry> _entries = [];
    private readonly Stack<string> _back = new();
    private readonly Stack<string> _forward = new();
    private string _currentPath;
    private List<FileEntry> _clipboardEntries = [];
    private bool _clipboardIsCut;
    private Point _dragStart;

    public ExplorerView(StorageSession storage, string? initialPath = null)
    {
        InitializeComponent();
        _storage = storage;
        _files = new PortableFileService(storage.Layout, storage.Profile.Id);
        _currentPath = _files.EnsureSafePath(initialPath ?? storage.Layout.GetProfileLocation(storage.Profile.Id, "documents"));
        EntriesGrid.ItemsSource = _entries;
        Loaded += async (_, _) => await LoadCurrentAsync();
    }

    public async Task NavigateAsync(string path)
    {
        path = _files.EnsureSafePath(path);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"Folder not found: {path}");
        if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
        {
            _back.Push(_currentPath);
            _forward.Clear();
        }
        _currentPath = path;
        await LoadCurrentAsync();
    }

    private async Task LoadCurrentAsync()
    {
        try
        {
            AddressBox.Text = _currentPath;
            var entries = await _files.ListDirectoryAsync(_currentPath, _storage.GeneralSettings.ShowHiddenFiles);
            _entries.Clear();
            foreach (var item in entries) _entries.Add(item);
            DetailsText.Text = $"{entries.Count} items - {_currentPath}";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void QuickAccess_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string location }) return;
        var target = location switch
        {
            "root" => _storage.Layout.Root,
            "apps" => _storage.Layout.GetRootPath("Apps"),
            _ => _storage.Layout.GetProfileLocation(_storage.Profile.Id, location)
        };
        await NavigateAsync(target);
    }

    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_back.TryPop(out var previous))
        {
            _forward.Push(_currentPath);
            _currentPath = previous;
            await LoadCurrentAsync();
        }
    }

    private async void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_forward.TryPop(out var next))
        {
            _back.Push(_currentPath);
            _currentPath = next;
            await LoadCurrentAsync();
        }
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        var parent = Directory.GetParent(_currentPath)?.FullName;
        if (parent is null || !_files.IsWithinRoot(parent)) return;
        await NavigateAsync(parent);
    }

    private async void Go_Click(object sender, RoutedEventArgs e) => await NavigateAddressAsync();
    private async void AddressBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) await NavigateAddressAsync(); }

    private async Task NavigateAddressAsync()
    {
        try { await NavigateAsync(AddressBox.Text); }
        catch (Exception ex) { ShowError(ex); AddressBox.Text = _currentPath; }
    }

    private async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        var name = InputDialog.Show(Window.GetWindow(this), "New folder", "Folder name", "New folder");
        if (name is null) return;
        try { _files.CreateFolder(_currentPath, name); await LoadCurrentAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void NewFile_Click(object sender, RoutedEventArgs e)
    {
        var name = InputDialog.Show(Window.GetWindow(this), "New text file", "File name", "New document.txt");
        if (name is null) return;
        try { _files.CreateTextFile(_currentPath, name); await LoadCurrentAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => SetClipboard(cut: false);
    private void Cut_Click(object sender, RoutedEventArgs e) => SetClipboard(cut: true);

    private void SetClipboard(bool cut)
    {
        var selected = SelectedItems();
        if (selected.Count == 0) { MessageBox.Show(Window.GetWindow(this), "Select at least one item to cut or copy.", "XOS Explorer", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _clipboardEntries = selected;
        _clipboardIsCut = cut;
        var fileList = new System.Collections.Specialized.StringCollection();
        fileList.AddRange(selected.Select(item => item.FullPath).ToArray());
        try { Clipboard.SetFileDropList(fileList); } catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private async void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (_clipboardEntries.Count == 0)
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    foreach (var source in Clipboard.GetFileDropList().Cast<string>())
                    {
                        if (_files.IsWithinRoot(source)) await _files.CopyAsync(source, _currentPath);
                        else await ImportExternalFileAsync(source, _currentPath);
                    }
                    await LoadCurrentAsync();
                }
            }
            catch (Exception ex) { ShowError(ex); }
            return;
        }
        try
        {
            foreach (var item in _clipboardEntries.ToArray())
            {
                if (_clipboardIsCut) _files.Move(item.FullPath, _currentPath);
                else await _files.CopyAsync(item.FullPath, _currentPath);
            }
            if (_clipboardIsCut) _clipboardEntries.Clear();
            await LoadCurrentAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedItems();
        if (selected.Count != 1) return;
        var name = InputDialog.Show(Window.GetWindow(this), "Rename", "New name", selected[0].Name);
        if (name is null) return;
        try { _files.Rename(selected[0].FullPath, name); await LoadCurrentAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedItems();
        if (selected.Count == 0) return;
        var names = string.Join(Environment.NewLine, selected.Take(5).Select(item => item.Name));
        if (selected.Count > 5) names += Environment.NewLine + $"and {selected.Count - 5} more";
        if (_storage.GeneralSettings.ConfirmDelete && MessageBox.Show(Window.GetWindow(this), $"Move these items out of XOS permanently?\n\n{names}", "Confirm delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var item in selected) _files.Delete(item.FullPath);
            await LoadCurrentAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Open_Click(object sender, RoutedEventArgs e) => await OpenSelectedAsync();
    private async void EntriesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => await OpenSelectedAsync();

    private async Task OpenSelectedAsync()
    {
        if (EntriesGrid.SelectedItem is not FileEntry entry) return;
        try
        {
            if (entry.IsDirectory) await NavigateAsync(entry.FullPath);
            else
            {
                _files.Open(entry.FullPath);
                _ = _storage.Profiles.RecordFileOpenAsync(_storage.Profile.Id, entry.FullPath);
            }
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void SearchBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) await SearchAsync(); }

    private async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text)) { await LoadCurrentAsync(); return; }
        try
        {
            var results = await _files.SearchProfileAsync(_storage.Profile.Id, SearchBox.Text, _storage.GeneralSettings.ShowHiddenFiles);
            _entries.Clear();
            foreach (var item in results) _entries.Add(item);
            DetailsText.Text = $"{results.Count} matching profile items - double-click to open";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void EntriesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = SelectedItems();
        DetailsText.Text = selected.Count == 1
            ? $"{selected[0].Type} - {selected[0].SizeText} - {selected[0].ModifiedUtc.ToLocalTime():g}"
            : $"{selected.Count} items selected";
    }

    private void View_DragOver(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && _files.IsEditable(_currentPath) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void View_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || !_files.IsEditable(_currentPath)) return;
        var sources = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        var dropRow = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
        var destination = dropRow?.Item is FileEntry { IsDirectory: true } folder ? folder.FullPath : _currentPath;
        try
        {
            foreach (var source in sources)
            {
                if (_files.IsWithinRoot(source))
                {
                    if (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey)) await _files.CopyAsync(source, destination);
                    else _files.Move(source, destination);
                }
                else await ImportExternalFileAsync(source, destination);
            }
            await LoadCurrentAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private List<FileEntry> SelectedItems() => EntriesGrid.SelectedItems.Cast<FileEntry>().ToList();

    private async Task ImportExternalFileAsync(string source, string destinationDirectory)
    {
        if (File.Exists(source))
        {
            var fileName = Path.GetFileName(source);
            var target = Path.Combine(destinationDirectory, fileName);
            if (File.Exists(target) || Directory.Exists(target))
                target = Path.Combine(destinationDirectory, $"{Path.GetFileNameWithoutExtension(fileName)} - imported {DateTime.Now:HHmmss}{Path.GetExtension(fileName)}");
            await Task.Run(() => File.Copy(source, target, overwrite: false));
        }
    }

    private void EntriesGrid_MouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(EntriesGrid);

    private void EntriesGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || SelectedItems().Count == 0) return;
        var point = e.GetPosition(EntriesGrid);
        if (Math.Abs(point.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var data = new DataObject(DataFormats.FileDrop, SelectedItems().Select(item => item.FullPath).ToArray());
        DragDrop.DoDragDrop(EntriesGrid, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    private void EntriesGrid_MouseUp(object sender, MouseButtonEventArgs e) { }

    private void EntriesGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (e.Key == Key.C) { SetClipboard(cut: false); e.Handled = true; }
        else if (e.Key == Key.X) { SetClipboard(cut: true); e.Handled = true; }
        else if (e.Key == Key.V) { Paste_Click(sender, new RoutedEventArgs()); e.Handled = true; }
    }

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T found) return found;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    private static void ShowError(Exception ex) => MessageBox.Show(ex.Message, "XOS Explorer", MessageBoxButton.OK, MessageBoxImage.Error);
}
