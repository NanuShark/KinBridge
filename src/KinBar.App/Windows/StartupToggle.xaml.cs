using System.Windows;
using System.Windows.Controls;
using KinBar.App.Services;

namespace KinBar.App.Windows;

public partial class StartupToggle : UserControl
{
    public StartupToggle()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
    }

    private void Refresh()
    {
        try
        {
            Toggle.IsChecked = WindowsStartup.IsEnabled();
            Toggle.IsEnabled = true;
            Hint.Text = "Launch KinBar when you sign in to Windows.";
        }
        catch (Exception ex)
        {
            Toggle.IsEnabled = false;
            Hint.Text = ex.Message;
        }
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        try
        {
            WindowsStartup.SetEnabled(Toggle.IsChecked == true);
        }
        catch (Exception ex)
        {
            Refresh();
            Hint.Text = $"Couldn’t change startup. {ex.Message}";
        }
    }
}
