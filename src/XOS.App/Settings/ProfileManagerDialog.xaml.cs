using System.Windows;
using XOS.App.Presentation;
using XOS.Core.Profiles;
using XOS.Core.Storage;

namespace XOS.App.Settings;

public partial class ProfileManagerDialog : Window
{
    private readonly StorageSession _storage;
    private readonly List<XosProfile> _profiles = [];

    public ProfileManagerDialog(StorageSession storage)
    {
        InitializeComponent();
        _storage = storage;
        ProfilesGrid.ItemsSource = _profiles;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var profiles = await _storage.Profiles.GetAllAsync();
            _profiles.Clear();
            _profiles.AddRange(profiles);
            ProfilesGrid.Items.Refresh();
            ProfilesGrid.SelectedItem = _profiles.FirstOrDefault(profile => profile.Id == _storage.Profile.Id);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "XOS profiles", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = NewProfileNameBox.Text.Trim();
            var profile = await _storage.Profiles.CreateProfileAsync(name);
            NewProfileNameBox.Clear();
            await LoadAsync();
            ProfilesGrid.SelectedItem = _profiles.FirstOrDefault(item => item.Id == profile.Id);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not create profile", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesGrid.SelectedItem is not XosProfile profile) return;
        if (profile.Id == _storage.Profile.Id) { Close(); return; }
        if (MessageBox.Show(this, $"Switch to '{profile.DisplayName}' and restart XOS?", "Switch profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var directory = _storage.Layout.GetProfilePath(profile.Id);
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("That profile folder is missing. XOS will not create a replacement profile automatically.");
            await _storage.Profiles.SetActiveAsync(profile.Id);
            XosRestart.Start(_storage.Layout.Root);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not switch profile", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
