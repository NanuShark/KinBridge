using System.Windows;
using KinBar.App.Services;

namespace KinBar.App.Windows;

public partial class TrialWindow : Window
{
    private readonly Action _save;
    private bool _busy;
    private bool _installed;

    public TrialWindow(Action save, bool previewOnly, bool installNow)
    {
        InitializeComponent();
        _save = save;
        if (previewOnly)
        {
            Install.Visibility = Visibility.Collapsed;
            Details.Text = "This preview leaves your saved layout and theme unchanged. End the test to close KinBar.";
        }
        if (installNow) ContentRendered += InstallOnOpen;
        Closing += (_, e) => e.Cancel = _busy;
        Closed += (_, _) =>
        {
            if (!_installed) Application.Current.Shutdown();
        };
    }

    private void InstallOnOpen(object? sender, EventArgs e)
    {
        ContentRendered -= InstallOnOpen;
        Complete(this, new RoutedEventArgs());
    }

    private void EndTest(object sender, RoutedEventArgs e) => Close();

    private async void Complete(object sender, RoutedEventArgs e)
    {
        if (_busy || _installed) return;
        _busy = true;
        End.IsEnabled = Install.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Heading.Text = "Installing KinBar…";
        Details.Text = "Copying files to your Programs folder and adding a Start menu shortcut.";
        try
        {
            await UserInstall.InstallAsync(_save);
            _installed = true;
            Heading.Text = "KinBar is installed";
            Details.Text = "Your setup is saved. Open KinBar from Start next time.";
            Install.Visibility = Visibility.Collapsed;
            StartupOption.Visibility = Visibility.Visible;
            End.Content = "Done";
        }
        catch (Exception ex)
        {
            Heading.Text = "Installation didn’t finish";
            Details.Text = ex.Message;
            Install.Content = "Retry installation";
        }
        finally
        {
            _busy = false;
            Progress.Visibility = Visibility.Collapsed;
            End.IsEnabled = Install.IsEnabled = true;
        }
    }
}
