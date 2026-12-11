using System.Windows;
using XOS.Core.Profiles;

namespace XOS.App.Settings;

public partial class ProfileChoiceDialog : Window
{
    public ProfileChoiceDialog(IEnumerable<XosProfile> profiles)
    {
        InitializeComponent();
        ProfilesList.ItemsSource = profiles.ToArray();
        ProfilesList.SelectedIndex = 0;
    }

    public XosProfile? SelectedProfile { get; private set; }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        SelectedProfile = ProfilesList.SelectedItem as XosProfile;
        if (SelectedProfile is not null) DialogResult = true;
    }
}
