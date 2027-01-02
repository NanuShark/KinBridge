using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CoreKin.UI.Tokens;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public partial class ClockWidgetView : UserControl
{
    private readonly System.Windows.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ThemeManager _themeManager;
    private readonly Action<FrameworkElement> _hoverEnter;
    private readonly Action _hoverLeave;
    private readonly Action _openSettings;
    private readonly Action<FrameworkElement>? _openSystemMenu;

    public ClockWidgetView(
        ThemeManager themeManager,
        bool safePreviewMode,
        Action<FrameworkElement> hoverEnter,
        Action hoverLeave,
        Action openSettings, Action<FrameworkElement> toggle, Action closeDeck,
        Action<string, string>? showVolumeToast = null,
        Action<FrameworkElement>? toggleQuickControls = null,
        Action<FrameworkElement>? toggleTrayOverflow = null,
        Action<FrameworkElement>? openSystemMenu = null)
    {
        InitializeComponent();
        _openSystemMenu = openSystemMenu;
        ClockArea.MouseLeftButtonUp += (_, _) => toggle(ClockArea);
        TrayOverflowButton.Click += (_, _) => toggleTrayOverflow?.Invoke(TrayOverflowButton);
        ShowDesktopButton.Click += (_, _) =>
        {
            closeDeck();
            QuickSettings.ToggleDesktop();
        };
        _themeManager = themeManager;
        _hoverEnter = hoverEnter;
        _hoverLeave = hoverLeave;
        _openSettings = openSettings;

        SetSafePreviewBadge(safePreviewMode);
        UpdateTime(DateTime.Now);

        _clock.Tick += (_, _) => UpdateTime(DateTime.Now);
        Loaded += (_, _) =>
        {
            UpdateTime(DateTime.Now);
            _clock.Start();
            _themeManager.ThemeChanged += OnThemeChanged;
        };
        Unloaded += (_, _) =>
        {
            _clock.Stop();
            _themeManager.ThemeChanged -= OnThemeChanged;
        };
    }

    public void SetSafePreviewBadge(bool visible) =>
        SafeBadge.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnThemeChanged(object? sender, ThemeTokens e) =>
        Dispatcher.InvokeAsync(() => UpdateTime(DateTime.Now));

    private KinBarConfig? _config;

    internal void ConfigureClock(KinBarConfig config)
    {
        _config = config;
        UpdateTime(DateTime.Now);
    }

    private void UpdateTime(DateTime now)
    {
        bool seconds = _config?.ShowClockSeconds ?? _themeManager.CurrentTokens.ShowClockSeconds;
        ClockText.Text = now.ToString(_config?.Clock12Hour == true
            ? (seconds ? "h:mm:ss tt" : "h:mm tt") : (seconds ? "HH:mm:ss" : "HH:mm"));
        DateText.Visibility = _config?.ClockDate == false ? Visibility.Collapsed : Visibility.Visible;
        DateText.Text = HoverCards.ClockDetailCard.FormatCompactDate(DateOnly.FromDateTime(now), CultureInfo.CurrentCulture);
    }

    private void OnClockMouseEnter(object sender, MouseEventArgs e) => _hoverEnter(ClockArea);
    private void OnClockMouseLeave(object sender, MouseEventArgs e) => _hoverLeave();
    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_openSystemMenu is not null) _openSystemMenu(ClockSettings);
        else _openSettings();
    }
}
