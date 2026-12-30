using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CoreKin.UI.Tokens;
using KinBar.Core.Models;

namespace KinBar.App.Windows;

public partial class SetupWindow : Window
{
    public bool Temporary { get; private set; }
    public bool InstallRequested { get; private set; }

    public void PreviewOnly()
    {
        Portable.Visibility = Install.Visibility = Visibility.Collapsed;
        Hint.Text = "Preview only · Your current profile will stay unchanged.";
    }

    private void TrySetup(object sender, RoutedEventArgs e)
    {
        Temporary = true;
        DialogResult = true;
    }

    private static bool Animate => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    public SetupWindow()
    {
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        if (Animate)
            Wave.BeginAnimation(OpacityProperty, new DoubleAnimation(.48, 1, TimeSpan.FromMilliseconds(720))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        Choices.AddHandler(RadioButton.CheckedEvent, new RoutedEventHandler(UpdateRail));
    }

    private void UpdateRail(object sender, RoutedEventArgs e)
    {
        bool joined = Unified.IsChecked == true && Choices.IsVisible;
        foreach (Border island in Rail.Children)
        {
            island.Margin = new Thickness(joined ? 0 : Floating.IsChecked == true && Choices.IsVisible ? 8 : 3);
            island.CornerRadius = !joined ? new CornerRadius(23) :
                island == Rail.Children[0] ? new CornerRadius(23, 0, 0, 23) :
                island == Rail.Children[^1] ? new CornerRadius(0, 23, 23, 0) : new CornerRadius(0);
        }
    }

    private void Tint(object sender, RoutedEventArgs e)
    {
        if (Rail == null) return;
        var color = (Color)ColorConverter.ConvertFromString((string)((RadioButton)sender).Tag);
        foreach (Border island in Rail.Children)
            island.Background = new LinearGradientBrush(color, Color.FromRgb(6, 19, 40), 90);
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        Welcome.Visibility = Actions.Visibility = Visibility.Collapsed;
        Choices.Visibility = Visibility.Visible;
        Rail.Margin = new Thickness(0, 345, 0, 0);
        UpdateRail(sender, e);
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        Choices.Visibility = Visibility.Collapsed;
        Welcome.Visibility = Actions.Visibility = Visibility.Visible;
        Rail.Margin = new Thickness(0, 273, 0, 0);
        UpdateRail(sender, e);
    }

    private void Skip(object sender, RoutedEventArgs e)
    {
        Fusion.IsChecked = Glass.IsChecked = true;
        DialogResult = true;
    }

    private async void ContinueSetup(object sender, RoutedEventArgs e)
    {
        InstallRequested = true;
        Choices.Visibility = Visibility.Collapsed;
        Rail.Margin = new Thickness(0, 244, 0, 0);
        Status.Visibility = Visibility.Visible;
        Status.Text = "Building your desktop…";
        if (Animate)
        {
            for (int i = 0; i < Rail.Children.Count; i++)
            {
                var slide = new TranslateTransform();
                Rail.Children[i].RenderTransform = slide;
                slide.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation((i - 2) * 36, 0, TimeSpan.FromMilliseconds(780))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            await Task.Delay(820);
            if (!IsVisible) return;
        }
        Status.Text = "Preparing KinBar…";
        await Task.Delay(850);
        if (IsVisible) DialogResult = true;
    }

    public void ApplyTo(KinBarConfig config)
    {
        config.FreeformLayout = Floating.IsChecked == true;
        config.FloatingLayout = Unified.IsChecked != true;
        config.SignatureLayout = !config.FreeformLayout;
        config.ActiveTheme = Dark.IsChecked == true ? ThemePreset.FrostedObsidian : ThemePreset.PremiumGlass;
        config.GlassAccent = Violet.IsChecked == true ? "#B665FF" :
            Frost.IsChecked == true ? "#65DBFF" : "#80E6FF";
        config.SetWidgetEnabled("weather", OptWeatherCheck.IsChecked == true);
        config.SetWidgetEnabled("ai", OptAiCheck.IsChecked == true);
    }
}
