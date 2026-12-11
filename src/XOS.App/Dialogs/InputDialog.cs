using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace XOS.App.Dialogs;

public static class InputDialog
{
    public static string? Show(Window? owner, string title, string prompt, string initialValue = "")
    {
        var dialog = new Window
        {
            Title = title,
            Width = 390,
            Height = 190,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner,
            Background = new SolidColorBrush(Color.FromRgb(25, 41, 53)),
            Foreground = Brushes.White,
            ShowInTaskbar = false
        };
        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TextBlock { Text = prompt, FontSize = 14, Margin = new Thickness(0, 0, 0, 10) });
        var input = new TextBox { Text = initialValue, Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(input, 1);
        root.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Save", IsDefault = true, MinWidth = 78, Margin = new Thickness(4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 78, Margin = new Thickness(4) };
        ok.Click += (_, _) => { dialog.DialogResult = true; dialog.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);
        dialog.Content = root;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }
}
