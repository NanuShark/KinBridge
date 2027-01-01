using KinBar.App.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KinBar.Core.Models;
using KinBar.Core.Services;
using MediaState = KinBar.Core.Models.MediaState;

namespace KinBar.App.HoverCards;

public partial class CenterDeckCard : UserControl
{
    private static readonly Geometry PlayGeometry = Geometry.Parse("M8,5.14V19.14L19,12.14L8,5.14Z");
    private static readonly Geometry PauseGeometry = Geometry.Parse("M14,19H18V5H14M6,19H10V5H6V19Z");

    private readonly SmtcMediaService _media;
    private readonly ClipboardHistoryService _clipboard;
    private readonly SystemStatusService? _telemetry;
    private readonly Action? _openSettings;
    private readonly Action? _openAiMonitor;

    private readonly CenterState _state;
    private readonly Action _save;
    private readonly Action _close;
    private readonly Action _keepOpen;
    private readonly System.Windows.Threading.DispatcherTimer _hubTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _clipFilter = "All";
    private string _alertFilter = "All";
    private string _clipSearch = string.Empty;
    private System.Windows.Media.Imaging.BitmapSource? _lastSampledThumb;
    private Color? _lastSampledColor;
    private bool _lastSampledLight;
    private bool _syncingVolume;
    private bool _syncingBrightness;
    private bool _syncingMediaVolume;
    private bool _syncingOutputDevice;
    private bool _initialized;
    private bool _initialLoadedDone;
    private string? _lastLoadedActivityTab;

    /// <summary>
    /// Calm, read-only hover glance for Main Center (separate from clicking for the full Dynamic Center).
    /// </summary>
    public static UIElement CreateGlance(CenterState state, SmtcMediaService media)
    {
        var stack = new StackPanel { Width = 248 };
        string user = SystemVolumeService.ResolveUserDisplayName(state.Config.UserDisplayName);
        var now = DateTime.Now;
        string greet = now.Hour switch { < 12 => "Good morning", < 17 => "Good afternoon", < 21 => "Good evening", _ => "Late session" };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var clock = new TextBlock { Text = now.ToString("HH:mm"), FontSize = 12, FontWeight = FontWeights.SemiBold };
        clock.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
        System.Windows.Documents.Typography.SetNumeralAlignment(clock, FontNumeralAlignment.Tabular);
        DockPanel.SetDock(clock, Dock.Right);
        header.Children.Add(clock);
        header.Children.Add(new TextBlock { Text = $"{greet}, {user}", FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(header);

        var current = media.CurrentState;
        string detail = OpeningActivity(state, current) switch
        {
            "Focus" => state.Focus ?? "Focus",
            "Media" => state.Config.HideAlertDetails ? "Media playing" : current.Title,
            _ => now.ToString("dddd, d MMMM")
        };
        var subtitle = new TextBlock
        {
            Text = detail, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
        stack.Children.Add(subtitle);

        var hint = new TextBlock { Text = "Click to open Dynamic Center", FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
        stack.Children.Add(hint);
        return stack;
    }

    public CenterDeckCard(SmtcMediaService media, ClipboardHistoryService clipboard, CenterState state,
        Action save, Action close, Action keepOpen, QuickNotesService? notes = null, string initialTab = "Auto",
        SystemStatusService? telemetry = null, Action? openSettings = null, Action? openAiMonitor = null)
    {
        InitializeComponent();
        _media = media;
        _clipboard = clipboard;
        _telemetry = telemetry;
        _openSettings = openSettings;
        _openAiMonitor = openAiMonitor;
        _state = state;
        _save = save;
        _close = close;
        _keepOpen = keepOpen;
        Retention.SelectedIndex = clipboard.RetentionMinutes switch { 15 => 1, 60 => 2, 1440 => 3, _ => 0 };
        Retention.SelectionChanged += (_, _) =>
        {
            if (Retention.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            _state.Config.ClipboardRetentionMinutes = int.Parse(value);
            _clipboard.SetRetention(_state.Config.ClipboardRetentionMinutes);
            _save();
        };
        _tick.Tick += (_, _) => RefreshProgress();
        _hubTimer.Tick += (_, _) =>
        {
            if (_state.IsFocusRunning || _state.IsFocusComplete)
                RenderCenter();
            else
                RefreshCockpit();
        };

        CommandCards.Headers = () => Tabs.Children.Cast<FrameworkElement>();
        SetResourceReference(CardTabsProperty, "Kin.CardTabs");
        // Resolve once per opening. Incoming events can refresh the current view, never replace it.
        SelectTab(initialTab == "Auto" ? OpeningActivity(state, media.CurrentState) : initialTab, refreshCockpit: false);
        _initialized = true;
        if (_selectedTab is "Alerts" or "Clipboard")
            _lastLoadedActivityTab = _selectedTab;
        RenderCenter();
        UpdateClipFilterButtons();
        UpdateAlertFilterButtons();

        Loaded += (_, _) =>
        {
            _state.AlertsChanged -= RenderAlerts;
            _state.AlertsChanged += RenderAlerts;
            _state.AlertsChanged -= RefreshCockpit;
            _state.AlertsChanged += RefreshCockpit;
            _state.Changed -= RenderCenter;
            _state.Changed += RenderCenter;
            _state.Changed -= RefreshDndAlertsButton;
            _state.Changed += RefreshDndAlertsButton;
            _media.MediaStateChanged -= OnMediaChanged;
            _media.MediaStateChanged += OnMediaChanged;
            _clipboard.HistoryChanged -= OnClipboardChanged;
            _clipboard.HistoryChanged += OnClipboardChanged;

            bool firstLoad = !_initialLoadedDone;
            _initialLoadedDone = true;
            if (!firstLoad)
            {
                RenderCenter();
                RefreshDndAlertsButton();
            }
            LoadActivity();
            _hubTimer.Start();
        };

        Unloaded += (_, _) =>
        {
            _initialLoadedDone = false;
            _lastLoadedActivityTab = null;
            _tick.Stop();
            _hubTimer.Stop();
            _state.Changed -= RenderCenter;
            _state.Changed -= RefreshDndAlertsButton;
            _state.AlertsChanged -= RenderAlerts;
            _state.AlertsChanged -= RefreshCockpit;
            _media.MediaStateChanged -= OnMediaChanged;
            _clipboard.HistoryChanged -= OnClipboardChanged;
        };
    }

    internal void FocusShortcut()
    {
        if (_selectedTab == "Controls") ControlsButton.Focus();
        else if (_selectedTab == "Overview") CenterHome.Focus();
        else Tabs.Children[CommandCards.Selected].Focus();
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        _keepOpen();
        SelectTab((string)((Button)sender).Tag);
    }

    private string _selectedTab = "Overview";
    private static readonly DependencyProperty CardTabsProperty = DependencyProperty.Register(
        "CardTabs", typeof(bool), typeof(CenterDeckCard), new PropertyMetadata(false, (sender, _) =>
        {
            var card = (CenterDeckCard)sender;
            if (!card._initialized) return;
            card.SelectTab(card._selectedTab);
        }));

    internal static string OpeningActivity(CenterState state, MediaState media) =>
        state.Focus != null ? "Focus" : media.HasSession && media.IsPlaying ? "Media" : "Overview";

    private void SelectTab(string tab, bool refreshCockpit = true)
    {
        static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
        if (tab is not ("Overview" or "Media" or "Focus" or "Clipboard" or "Alerts" or "Controls"))
            tab = "Overview";
        bool changed = !string.Equals(_selectedTab, tab, StringComparison.Ordinal);
        if (changed) _lastLoadedActivityTab = null;
        _selectedTab = tab;
        ActivityTitle.Text = tab switch
        {
            "Media" => "Now playing",
            "Focus" => "Focus",
            "Clipboard" => "Clipboard",
            "Alerts" => "Notifications",
            "Controls" => "System controls",
            _ => "Dynamic Center"
        };
        QuickActions.Visibility = Visible(tab == "Overview");
        FocusPanel.Visibility = Visible(tab == "Focus");
        ControlsPanel.Visibility = Visible(tab == "Controls");
        AlertsPanel.Visibility = Visible(tab == "Alerts");
        ClipboardPanel.Visibility = Visible(tab == "Clipboard");
        MediaPanel.Visibility = Visible(tab == "Media");
        MediaStateBadgeText.Visibility = Visible(tab == "Media" && _media.CurrentState.HasSession);
        ControlsButton.Opacity = tab == "Controls" ? 1 : .8;

        bool stacked = (bool)GetValue(CardTabsProperty);
        bool cards = stacked && tab != "Controls";
        Grid.SetRow(TabBar, stacked ? 0 : 2);
        TabBar.BorderThickness = stacked ? new Thickness(0) : new Thickness(0, 1, 0, 0);
        TabBar.Padding = stacked ? new Thickness(8, 2, 8, 0) : new Thickness(4, 4, 4, 2);
        Activity.Margin = stacked ? new Thickness(12, 8, 12, 12) : new Thickness(0, 0, 0, 6);
        // The logo returns home. Stacked sheets still need a dedicated Home header.
        Tabs.Children[0].Visibility = Visible(stacked);
        int last = CommandCards.Selected;
        foreach (Button button in Tabs.Children)
        {
            bool selected = (string)button.Tag == tab;
            if (selected) CommandCards.Selected = Tabs.Children.IndexOf(button);
            button.SetResourceReference(ForegroundProperty, selected ? "Kin.AccentBrush" : "Kin.TextSecondaryBrush");
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
            if (selected && !cards) button.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
            else button.Background = Brushes.Transparent;
            button.BorderThickness = new Thickness(0);
            if (selected && !cards)
                button.SetResourceReference(BorderBrushProperty, "Kin.AccentBrush");
            else
                button.BorderBrush = Brushes.Transparent;
            button.Margin = new Thickness(1, 0, 1, 0);
        }
        CommandCards.Visibility = Visible(cards);
        CommandCards.Refresh();
        if (cards && IsLoaded && last != CommandCards.Selected && !SystemParameters.HighContrast)
            CommandCards.Shuffle(Math.Sign(CommandCards.Selected - last));
        else if (IsLoaded && !cards && changed && Windows.PanelPerspective.ShouldAnimate(Activity))
            Windows.PanelPerspective.AnimateContentSwap(Activity);

        if (tab != "Media")
        {
            _tick.Stop();
            ApplyMediaArtworkTint(null);
        }
        if (tab != "Clipboard") ClipboardList.ItemsSource = null;
        if (IsLoaded) LoadActivity();
        else if (tab == "Alerts") RenderAlerts();
        else if (tab == "Clipboard") ApplyClipboard(_clipboard.Entries);
        RefreshDndAlertsButton();
        if (refreshCockpit) RefreshCockpit();
    }

    private void LoadActivity()
    {
        bool skipPreloaded = _lastLoadedActivityTab == _selectedTab;
        _lastLoadedActivityTab = null;
        switch (_selectedTab)
        {
            case "Media":
                ApplyMedia(_media.CurrentState);
                RefreshMediaAudioControls();
                RefreshProgress();
                _tick.Start();
                break;
            case "Clipboard":
                if (!skipPreloaded) ApplyClipboard(_clipboard.Entries);
                break;
            case "Alerts":
                if (!skipPreloaded) RenderAlerts();
                break;
            case "Controls":
                RefreshHubVolume();
                RefreshBrightnessAsync();
                break;
        }
    }

    private void OnStartFocus(object sender, RoutedEventArgs e)
    {
        _keepOpen();
        if (_state.Focus == null) _state.StartOrTogglePauseFocus();
        SelectTab("Focus");
        RenderCenter();
        FocusButton.Focus();
    }

    private void RefreshMediaAudioControls()
    {
        if (MediaPanel.Visibility != Visibility.Visible) return;
        _ = Task.Run(SystemVolumeService.GetVolume).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            VolumeSnapshot? snap = t.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || MediaPanel.Visibility != Visibility.Visible) return;
                _syncingMediaVolume = true;
                if (snap is { } v)
                {
                    MediaVolumeSlider.IsEnabled = true;
                    MediaMuteBtn.IsEnabled = true;
                    MediaVolumeSlider.Value = v.Percent;
                    MediaVolumeText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
                    MediaVolumeGlyph.Text = v.IsMuted || v.Percent == 0 ? "\uE74F" : v.Percent < 34 ? "\uE993" : v.Percent < 67 ? "\uE994" : "\uE995";
                }
                else
                {
                    MediaVolumeSlider.IsEnabled = false;
                    MediaMuteBtn.IsEnabled = false;
                    MediaVolumeText.Text = "—";
                }
                _syncingMediaVolume = false;
            });
        });

        _ = Task.Run(SystemVolumeService.GetOutputDevices).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            var devices = t.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || MediaPanel.Visibility != Visibility.Visible) return;
                _syncingOutputDevice = true;
                if (devices.Count > 0)
                {
                    MediaOutputRow.Visibility = Visibility.Visible;
                    MediaOutputCombo.ItemsSource = devices;
                    MediaOutputCombo.SelectedItem = devices.FirstOrDefault(d => d.IsDefault);
                    if (MediaOutputCombo.SelectedIndex < 0) MediaOutputCombo.SelectedIndex = 0;
                }
                else
                {
                    MediaOutputRow.Visibility = Visibility.Collapsed;
                    MediaOutputCombo.ItemsSource = null;
                }
                _syncingOutputDevice = false;
            });
        });
    }

    private void OnMediaVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingMediaVolume || !IsLoaded) return;
        if (SystemVolumeService.SetVolumeScalar((float)(e.NewValue / 100.0)) is { } v)
        {
            MediaVolumeText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
            MediaVolumeGlyph.Text = v.IsMuted || v.Percent == 0 ? "\uE74F" : v.Percent < 34 ? "\uE993" : v.Percent < 67 ? "\uE994" : "\uE995";
            RefreshHubVolume();
        }
    }

    private void OnMediaMuteClick(object sender, RoutedEventArgs e)
    {
        if (SystemVolumeService.ToggleMute() is { } v)
        {
            MediaVolumeText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
            MediaVolumeGlyph.Text = v.IsMuted || v.Percent == 0 ? "\uE74F" : v.Percent < 34 ? "\uE993" : v.Percent < 67 ? "\uE994" : "\uE995";
            RefreshHubVolume();
        }
    }

    private void OnMediaOutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingOutputDevice || !IsLoaded) return;
        if (MediaOutputCombo.SelectedItem is AudioOutputDevice dev && !string.IsNullOrWhiteSpace(dev.Id))
        {
            if (SystemVolumeService.SetDefaultOutputDevice(dev.Id))
            {
                RefreshMediaAudioControls();
                RefreshHubVolume();
            }
        }
    }

    private void RenderCenter()
    {
        bool running = _state.IsFocusRunning;
        bool paused = _state.IsFocusPaused;
        bool done = _state.IsFocusComplete;
        TimeSpan rem = _state.FocusDisplayRemaining;

        FocusTimeText.Text = done
            ? "Done"
            : $"{(int)rem.TotalMinutes:00}:{rem.Seconds:00}";

        FocusStatus.Text = done ? "Complete" : running ? "Focusing" : paused ? "Paused" : "Ready";
        FocusButton.Content = done ? "Finish" : running ? "Pause" : paused ? "Resume" : "Start";
        FocusResetBtn.Visibility = running || paused ? Visibility.Visible : Visibility.Collapsed;
        FocusPresetGrid.IsEnabled = !running && !paused;
        StartFocus.Content = running || paused || done ? "View focus session" : $"Start {_state.FocusMinutes} min focus";

        double totalSec = Math.Max(60, _state.FocusMinutes * 60.0);
        double pct = done ? 100
            : (running || paused) ? Math.Clamp((totalSec - rem.TotalSeconds) / totalSec * 100.0, 2, 100)
            : 0;
        double length = Math.PI * (FocusDial.Width - FocusRingArc.StrokeThickness) / FocusRingArc.StrokeThickness;
        FocusRingArc.StrokeDashArray = new DoubleCollection { length * pct / 100.0, length + 1 };
        FocusRingArc.Stroke = running || paused || done
            ? new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24))
            : (TryFindResource("Kin.AccentBrush") as Brush ?? Brushes.LightSkyBlue);

        foreach (Button btn in FocusPresetGrid.Children)
        {
            bool selected = int.TryParse(btn.Tag as string, out int mins) && mins == _state.FocusMinutes;
            if (selected)
            {
                btn.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
                btn.SetResourceReference(BorderBrushProperty, "Kin.AccentBrush");
            }
            else
            {
                btn.SetResourceReference(BackgroundProperty, "Kin.PillIdleBrush");
                btn.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
            }
        }

        RefreshCockpit();
    }

    private void OnFocusPlayPause(object sender, RoutedEventArgs e)
    {
        _state.StartOrTogglePauseFocus();
        RenderCenter();
    }

    private void OnFocusReset(object sender, RoutedEventArgs e)
    {
        _state.ResetFocus();
        RenderCenter();
    }

    private void OnFocusPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int mins))
        {
            _state.SetFocusMinutes(mins);
            RenderCenter();
        }
    }

    private void RefreshCockpit()
    {
        var now = DateTime.Now;
        string user = SystemVolumeService.ResolveUserDisplayName(_state.Config.UserDisplayName);
        string salutation = now.Hour switch
        {
            < 12 => "Good morning",
            < 17 => "Good afternoon",
            < 21 => "Good evening",
            _ => "Late session"
        };
        GreetingText.Text = $"{salutation}, {user}";
        HomeTime.Text = now.ToString("HH:mm");
        GreetingSubText.Text = now.ToString("dddd, d MMMM");
        UnreadButton.Visibility = _state.Unread > 0 && _selectedTab != "Alerts" ? Visibility.Visible : Visibility.Collapsed;
        UnreadButton.Content = _state.Unread > 99 ? "99+" : _state.Unread.ToString();
        System.Windows.Automation.AutomationProperties.SetName(UnreadButton, $"{_state.Unread} unread alerts");
        AiPulseBar.Visibility = _state.Config.IsWidgetEnabled("ai") ? Visibility.Visible : Visibility.Collapsed;
        if (_selectedTab != "Controls") return;

        if (_telemetry?.LatestSnapshot is { } snap)
        {
            VitalsCpuText.Text = $"{snap.CpuPercent:0}%";
            VitalsCpuBar.Value = Math.Clamp(snap.CpuPercent, 0, 100);
            VitalsRamText.Text = $"{snap.MemoryPercent:0}%";
            VitalsRamBar.Value = Math.Clamp(snap.MemoryPercent, 0, 100);
            if (snap.Performance.GpuPercent is double gpu)
            {
                VitalsGpuText.Text = $"{gpu:0}%";
                VitalsGpuBar.Value = Math.Clamp(gpu, 0, 100);
            }
            else
            {
                VitalsGpuText.Text = "—";
                VitalsGpuBar.Value = 0;
            }
            VitalsNetText.Text = $"↓ {((double?)snap.NetDownloadKBps).Rate()}";
        }

        var activeTools = _state.ActiveTools;
        if (_state.Config.IsWidgetEnabled("ai"))
        {
            AiPulseBar.Visibility = Visibility.Visible;
            var quotaSource = activeTools.Length > 0 ? activeTools : _state.Tools;
            var minRem = quotaSource
                .SelectMany(t => _state.Report(t.Name).Limits.Where(l => l.Current))
                .Select(l => (double?)l.Remaining)
                .Min();

            if (activeTools.Length > 0)
            {
                AiPulseTitle.Text = string.Join(" · ", activeTools.Select(t => t.Name));
                if (minRem is double rem)
                {
                    AiPulsePct.Text = $"{rem:0}% left";
                    AiPulseMeter.Value = Math.Clamp(rem, 0, 100);
                }
                else
                {
                    AiPulsePct.Text = "Active";
                    AiPulseMeter.Value = 100;
                }
            }
            else if (minRem is double idleRem)
            {
                AiPulseTitle.Text = "AI Monitor · Idle";
                AiPulsePct.Text = $"{idleRem:0}% left";
                AiPulseMeter.Value = Math.Clamp(idleRem, 0, 100);
            }
            else
            {
                AiPulseTitle.Text = "AI Monitor";
                AiPulsePct.Text = "Idle";
                AiPulseMeter.Value = 0;
            }
        }
        else
        {
            AiPulseBar.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshHubVolume()
    {
        _ = Task.Run(SystemVolumeService.GetVolume).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            VolumeSnapshot? snap = t.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded) return;
                _syncingVolume = true;
                if (snap is { } v)
                {
                    HubVolumeSlider.IsEnabled = true;
                    HubMuteBtn.IsEnabled = true;
                    HubVolumeSlider.Value = v.Percent;
                    HubVolumeText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
                    HubVolumeGlyph.Text = v.IsMuted || v.Percent == 0 ? "\uE74F" : v.Percent < 34 ? "\uE993" : v.Percent < 67 ? "\uE994" : "\uE995";
                }
                else
                {
                    HubVolumeSlider.IsEnabled = false;
                    HubMuteBtn.IsEnabled = false;
                    HubVolumeText.Text = "—";
                }
                _syncingVolume = false;
            });
        });
    }

    private void RefreshBrightness() => RefreshBrightnessAsync();

    private void RefreshBrightnessAsync()
    {
        if (!ScreenBrightnessService.IsSupported)
        {
            BrightnessRow.Visibility = Visibility.Collapsed;
            return;
        }
        BrightnessRow.Visibility = Visibility.Visible;
        _ = Task.Run(ScreenBrightnessService.GetBrightness).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            int? value = t.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded) return;
                _syncingBrightness = true;
                BrightnessSlider.Value = value ?? 100;
                BrightnessText.Text = value.HasValue ? $"{value.Value}%" : "—";
                _syncingBrightness = false;
            });
        });
    }

    private void OnHubVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingVolume || !IsLoaded) return;
        if (SystemVolumeService.SetVolumeScalar((float)(e.NewValue / 100.0)) is { } v)
        {
            HubVolumeText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
            HubVolumeGlyph.Text = v.IsMuted || v.Percent == 0 ? "\uE74F" : v.Percent < 34 ? "\uE993" : v.Percent < 67 ? "\uE994" : "\uE995";
        }
    }

    private void OnBrightnessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingBrightness || !IsLoaded) return;
        int val = (int)Math.Round(e.NewValue);
        ScreenBrightnessService.SetBrightness(val);
        BrightnessText.Text = $"{val}%";
    }

    private void OnHubMuteClick(object sender, RoutedEventArgs e)
    {
        if (SystemVolumeService.ToggleMute() is { } v)
        {
            HubVolumeText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
            HubVolumeGlyph.Text = v.IsMuted || v.Percent == 0 ? "\uE74F" : v.Percent < 34 ? "\uE993" : v.Percent < 67 ? "\uE994" : "\uE995";
        }
    }

    private void OnHubTaskManager(object sender, RoutedEventArgs e)
    {
        _close();
        WindowTrackerService.LaunchApp("taskmgr.exe");
    }

    private void OnHubLock(object sender, RoutedEventArgs e)
    {
        _close();
        KinBar.Core.Interop.NativeMethods.LockWorkStation();
    }

    private void OnHubSettings(object sender, RoutedEventArgs e)
    {
        _close();
        _openSettings?.Invoke();
    }

    private void OnHubAiMonitor(object sender, RoutedEventArgs e)
    {
        _close();
        _openAiMonitor?.Invoke();
    }

    private void OnAlertFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            _keepOpen();
            _alertFilter = tag;
            UpdateAlertFilterButtons();
            RenderAlerts();
        }
    }

    private void UpdateAlertFilterButtons()
    {
        foreach (Button btn in AlertFilters.Children)
        {
            bool active = string.Equals(btn.Tag as string, _alertFilter, StringComparison.OrdinalIgnoreCase);
            if (active)
            {
                btn.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
                btn.SetResourceReference(BorderBrushProperty, "Kin.AccentBrush");
            }
            else
            {
                btn.SetResourceReference(BackgroundProperty, "Kin.PillIdleBrush");
                btn.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
            }
        }
    }

    private void OnToggleHideAlertDetails(object sender, RoutedEventArgs e)
    {
        _keepOpen();
        _state.Config.HideAlertDetails = !_state.Config.HideAlertDetails;
        _save();
        _state.Refresh();
        UpdateWindowsNotifControls();
        RenderAlerts();
    }

    private void OnToggleWindowsNotifications(object sender, RoutedEventArgs e)
    {
        _keepOpen();
        bool next = !_state.Config.ShowWindowsNotifications;
        _state.SetWindowsNotificationsEnabled(next);
        _save();
        UpdateWindowsNotifControls();
        RenderAlerts();
    }

    private void UpdateWindowsNotifControls()
    {
        bool hide = _state.Config.HideAlertDetails;
        HideDetailsAlertsBtn.Content = hide ? "Hide details: On" : "Hide details";
        if (hide)
        {
            HideDetailsAlertsBtn.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
            HideDetailsAlertsBtn.SetResourceReference(BorderBrushProperty, "Kin.AccentBrush");
        }
        else
        {
            HideDetailsAlertsBtn.SetResourceReference(BackgroundProperty, "Kin.PillIdleBrush");
            HideDetailsAlertsBtn.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
        }

        bool on = _state.Config.ShowWindowsNotifications;
        WinNotifToggleBtn.Content = on ? "Windows: On" : "Windows: Off";
        if (on)
        {
            WinNotifToggleBtn.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
            WinNotifToggleBtn.SetResourceReference(BorderBrushProperty, "Kin.AccentBrush");
        }
        else
        {
            WinNotifToggleBtn.SetResourceReference(BackgroundProperty, "Kin.PillIdleBrush");
            WinNotifToggleBtn.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
        }

        AlertsStatusText.Text = _state.WindowsAccessState switch
        {
            WindowsNotificationAccessState.ConnectedWinRt => "Kin + Windows notifications (live, memory only)",
            WindowsNotificationAccessState.ConnectedDatabase => "Kin + Windows notifications (memory only)",
            WindowsNotificationAccessState.Denied => "Windows permission denied · Kin alerts only",
            WindowsNotificationAccessState.Unavailable => "Windows history unavailable · Kin alerts only",
            _ => "KinBar alerts · Windows access is off"
        };
    }

    private void RenderAlerts()
    {
        if (AlertsPanel.Visibility != Visibility.Visible) return;
        if (_state.Unread > 0)
        {
            _state.MarkRead();
            if (IsLoaded) return; // AlertsChanged already rendered the read history.
        }
        UpdateWindowsNotifControls();
        AlertRows.Children.Clear();

        bool showKin = _alertFilter is "All" or "Kin";
        bool showWin = _alertFilter is "All" or "Windows";

        // Inline opt-in card when user switches to Windows filter while access is disabled.
        if (_alertFilter == "Windows" && !_state.Config.ShowWindowsNotifications)
        {
            var optIn = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 48, 16, 48)
            };
            var heading = new TextBlock
            {
                Text = "Show Windows notifications here",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            var desc = new TextBlock
            {
                Text = "Optional read-only access. Windows entries stay in memory only and are never saved to disk.",
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 12)
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            var enableBtn = new Button
            {
                Content = "Enable Windows notifications",
                Style = (Style)FindResource("KinPillButtonStyle"),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            enableBtn.Click += OnToggleWindowsNotifications;
            optIn.Children.Add(heading);
            optIn.Children.Add(desc);
            optIn.Children.Add(enableBtn);
            AlertRows.Children.Add(optIn);
            return;
        }

        // Explicit Denied / Unavailable fallback when Windows filter is selected
        if (_alertFilter == "Windows" && _state.Config.ShowWindowsNotifications &&
            _state.WindowsAccessState is WindowsNotificationAccessState.Denied or WindowsNotificationAccessState.Unavailable)
        {
            bool denied = _state.WindowsAccessState == WindowsNotificationAccessState.Denied;
            var fallback = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 48, 16, 48)
            };
            var heading = new TextBlock
            {
                Text = denied ? "Windows notification access denied" : "Windows notification history unavailable",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            var desc = new TextBlock
            {
                Text = "KinBar alerts continue normally. Windows content stays in memory only and can be opened directly in Windows.",
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 12)
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            var openWinBtn = new Button
            {
                Content = "Open Windows",
                Style = (Style)FindResource("KinPillButtonStyle"),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            openWinBtn.Click += OnWindowsAlerts;
            fallback.Children.Add(heading);
            fallback.Children.Add(desc);
            fallback.Children.Add(openWinBtn);
            AlertRows.Children.Add(fallback);
            return;
        }

        var combined = new List<(DateTimeOffset Time, string Source, string Badge, string Title, string Body, Action Dismiss)>();
        bool redact = _state.Config.HideAlertDetails;

        if (showKin)
        {
            foreach (var alert in _state.Alerts)
            {
                var captured = alert;
                combined.Add((
                    alert.Created,
                    alert.Source,
                    "Kin",
                    redact ? "Alert hidden (Privacy mode)" : alert.Text,
                    string.Empty,
                    () => _state.Dismiss(captured)));
            }
        }

        if (showWin && _state.Config.ShowWindowsNotifications)
        {
            foreach (var wn in _state.WindowsNotifications)
            {
                string id = wn.Id;
                combined.Add((
                    wn.Timestamp,
                    wn.AppName,
                    "Windows",
                    redact ? "Notification hidden (Privacy mode)" : wn.Title,
                    redact ? string.Empty : wn.Body,
                    () => _state.DismissWindowsNotification(id)));
            }
        }

        if (combined.Count == 0)
        {
            var empty = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 68, 0, 68)
            };
            var icon = new TextBlock
            {
                Text = "\uEA8F",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 24,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.55,
                Margin = new Thickness(0, 0, 0, 8)
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            var title = new TextBlock
            {
                Text = "No notifications",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            var sub = new TextBlock
            {
                Text = _alertFilter == "Windows"
                    ? "No current Windows toast notifications"
                    : "New alerts will appear here",
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            empty.Children.Add(icon);
            empty.Children.Add(title);
            empty.Children.Add(sub);
            AlertRows.Children.Add(empty);
            return;
        }

        foreach (var item in combined.OrderByDescending(x => x.Time))
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 8, 8),
                Margin = new Thickness(0, 0, 0, 5)
            };
            card.SetResourceReference(Border.BackgroundProperty, "Kin.TileFillBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
            var row = new DockPanel();
            var dismiss = new Button
            {
                Content = "\u00d7",
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                ToolTip = "Dismiss",
                VerticalAlignment = VerticalAlignment.Top,
                Style = (Style)FindResource("KinIconButtonStyle")
            };
            DockPanel.SetDock(dismiss, Dock.Right);
            var dismissAction = item.Dismiss;
            dismiss.Click += (_, _) =>
            {
                _keepOpen();
                dismissAction();
            };

            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            var src = new TextBlock
            {
                Text = item.Source,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 6, 0)
            };
            src.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
            var badge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 0.5, 4, 0.5),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.SetResourceReference(Border.BackgroundProperty, "Kin.WellFillBrush");
            var badgeText = new TextBlock { Text = item.Badge, FontSize = 8.5, FontWeight = FontWeights.SemiBold };
            badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
            badge.Child = badgeText;
            var time = new TextBlock
            {
                Text = item.Time.LocalDateTime.ToString("HH:mm"),
                FontSize = 9.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            time.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            meta.Children.Add(src);
            meta.Children.Add(badge);
            meta.Children.Add(time);

            var msg = new TextBlock
            {
                Text = item.Title,
                FontSize = 11.5,
                FontWeight = string.IsNullOrEmpty(item.Body) ? FontWeights.Normal : FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            msg.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            body.Children.Add(meta);
            body.Children.Add(msg);
            if (!string.IsNullOrEmpty(item.Body))
            {
                var subMsg = new TextBlock
                {
                    Text = item.Body,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 0)
                };
                subMsg.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
                body.Children.Add(subMsg);
            }
            row.Children.Add(dismiss);
            row.Children.Add(body);
            card.Child = row;
            AlertRows.Children.Add(card);
        }
    }

    private void OnToggleDndAlerts(object sender, RoutedEventArgs e)
    {
        _state.Config.QuietAlerts = !_state.Config.QuietAlerts;
        _save();
        _state.Refresh();
        RefreshDndAlertsButton();
    }

    private void OnTurnOffDndBanner(object sender, RoutedEventArgs e)
    {
        _state.Config.QuietAlerts = false;
        _save();
        _state.Refresh();
        RefreshDndAlertsButton();
    }

    private void RefreshDndAlertsButton()
    {
        bool dnd = _state.Config.QuietAlerts;
        DndBanner.Visibility = dnd ? Visibility.Visible : Visibility.Collapsed;
        DndAlertsBtn.Content = dnd ? "\uE7ED" : "\uE708";
        string label = dnd ? "Do Not Disturb is on. Turn off" : "Do Not Disturb is off. Turn on";
        DndAlertsBtn.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(DndAlertsBtn, label);
        DndAlertsBtn.SetResourceReference(ForegroundProperty, dnd ? "Kin.AccentBrush" : "Kin.TextSecondaryBrush");
        if (dnd) DndAlertsBtn.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
        else DndAlertsBtn.Background = Brushes.Transparent;
    }

    private void OnClearAlerts(object sender, RoutedEventArgs e) => _state.Dismiss(null);
    private void OnWindowsAlerts(object sender, RoutedEventArgs e)
    {
        _close();
        if (!Capsules.QuickSettings.OpenNotifications()) WindowTrackerService.LaunchApp("ms-settings:notifications");
    }
    private void OnNotificationSettings(object sender, RoutedEventArgs e)
    {
        _close();
        WindowTrackerService.LaunchApp("ms-settings:quiethours");
    }

    private void OnClose(object sender, RoutedEventArgs e) => _close();
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _dragging;
    private bool _seeking;
    private void RefreshProgress()
    {
        if (_dragging || _seeking) return;
        if (MediaPanel.Visibility != Visibility.Visible) return;
        var timeline = _media.Timeline();
        if (timeline is not { } t)
        {
            Timeline.Visibility = Visibility.Collapsed;
            return;
        }
        Timeline.Visibility = Visibility.Visible;
        Seek.IsEnabled = t.Seekable;
        Seek.Maximum = t.Duration;
        Seek.Value = t.Position;
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        static string Time(double s) => $"{(int)s / 60}:{(int)s % 60:00}";
        Elapsed.Text = Time(Seek.Value);
        Remaining.Text = "−" + Time(Seek.Maximum - Seek.Value);
    }

    private void ShowTimes(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) UpdateLabels();
    }

    private void StartSeek(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_seeking) return;
        _keepOpen();
        _dragging = true;
        Seek.CaptureMouse();
        DragSeek(sender, e);
        e.Handled = true;
    }

    private void DragSeek(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_dragging || !Seek.IsMouseCaptured) return;
        Seek.Value = Seek.Maximum * Math.Clamp((e.GetPosition(Seek).X - 5) / Math.Max(1, Seek.ActualWidth - 10), 0, 1);
    }

    private void CancelSeek(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!Seek.IsMouseCaptureWithin) _dragging = false;
    }

    private async void FinishSeek(object sender, RoutedEventArgs e)
    {
        if (e is System.Windows.Input.KeyEventArgs key && key.Key is not
            (System.Windows.Input.Key.Left or System.Windows.Input.Key.Right or System.Windows.Input.Key.Home or
             System.Windows.Input.Key.End or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown or
             System.Windows.Input.Key.Up or System.Windows.Input.Key.Down)) return;
        if (_seeking || !Seek.IsEnabled || (e is System.Windows.Input.MouseEventArgs && !_dragging)) return;
        _dragging = false;
        if (Seek.IsMouseCaptured) Seek.ReleaseMouseCapture();
        _seeking = true;
        bool accepted = await _media.SeekAsync(Seek.Value);
        Seek.ToolTip = accepted ? null : "Player declined seeking";
        _seeking = false;
    }

    private void RemoveClip(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry }) _clipboard.Remove(entry.Id);
    }

    private void OnMediaChanged(object? sender, MediaState state) =>
        Dispatcher.InvokeAsync(() => { if (IsLoaded && _selectedTab == "Media") ApplyMedia(state); });

    private void OnClipboardChanged(object? sender, IReadOnlyList<ClipboardEntry> entries) =>
        Dispatcher.InvokeAsync(() => { if (IsLoaded && _selectedTab == "Clipboard") ApplyClipboard(_clipboard.Entries); });

    internal void ApplyMedia(MediaState state)
    {
        if (_dragging && MediaTitle.Text != state.Title)
        {
            _dragging = false;
            Seek.ReleaseMouseCapture();
        }
        MediaTitle.Text = state.HasSession ? state.Title : "Nothing playing";
        MediaArtist.Text = state.HasSession ? state.Artist : "Start music in any player";

        MediaSourceBadge.Visibility = state.HasSession && !string.IsNullOrWhiteSpace(state.SourceAppName)
            ? Visibility.Visible : Visibility.Collapsed;
        MediaSourceText.Text = state.SourceAppName;

        MediaStateBadgeText.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
        MediaStateBadgeText.Text = state.IsPlaying ? "PLAYING" : "PAUSED";

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(state.AlbumTitle)) metaParts.Add(state.AlbumTitle);
        if (state.TrackNumber > 0)
            metaParts.Add(state.AlbumTrackCount > 0 ? $"Track {state.TrackNumber}/{state.AlbumTrackCount}" : $"Track {state.TrackNumber}");
        if (!string.IsNullOrWhiteSpace(state.Genres)) metaParts.Add(state.Genres);
        string metaText = string.Join(" · ", metaParts);
        MediaAlbumMeta.Text = metaText;
        MediaAlbumMeta.Visibility = state.HasSession && metaText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        PlayPauseGlyph.Data = state.IsPlaying ? PauseGeometry : PlayGeometry;
        PrevBtn.IsEnabled = state.HasSession && state.CanPrevious;
        PlayPauseBtn.IsEnabled = state.HasSession;
        NextBtn.IsEnabled = state.HasSession && state.CanNext;

        ShuffleBtn.IsEnabled = state.HasSession && state.IsShuffleSupported;
        ShuffleBtn.Opacity = ShuffleBtn.IsEnabled ? (state.IsShuffleActive ? 1.0 : 0.65) : 0.28;
        if (ShuffleBtn.Content is TextBlock shufTb)
            shufTb.SetResourceReference(TextBlock.ForegroundProperty, state.IsShuffleActive ? "Kin.AccentBrush" : "Kin.TextSecondaryBrush");

        RepeatBtn.IsEnabled = state.HasSession && state.IsRepeatSupported;
        RepeatBtn.Opacity = RepeatBtn.IsEnabled ? (state.RepeatMode != "None" ? 1.0 : 0.65) : 0.28;
        RepeatGlyph.Text = state.RepeatMode == "Track" ? "\uE8ED" : "\uE8EE";
        RepeatGlyph.SetResourceReference(TextBlock.ForegroundProperty, state.RepeatMode != "None" ? "Kin.AccentBrush" : "Kin.TextSecondaryBrush");

        if (state.Thumbnail is not null)
        {
            AlbumArt.Source = state.Thumbnail;
            AlbumArt.Visibility = Visibility.Visible;
            MusicGlyph.Visibility = Visibility.Collapsed;
            if (_state.Config.AdaptiveMediaColors)
            {
                bool isLight = TryFindResource("Kin.IsLightTheme") is true;
                if (!ReferenceEquals(_lastSampledThumb, state.Thumbnail) || _lastSampledLight != isLight)
                {
                    _lastSampledThumb = state.Thumbnail;
                    _lastSampledLight = isLight;
                    _lastSampledColor = CoreKin.UI.Tokens.WallpaperAccentSampler.SampleBitmapAccent(state.Thumbnail, forLightSurface: isLight);
                }
                ApplyMediaArtworkTint(_lastSampledColor, isLight);
            }
            else
            {
                ApplyMediaArtworkTint(null);
            }
        }
        else
        {
            AlbumArt.Source = null;
            AlbumArt.Visibility = Visibility.Collapsed;
            MusicGlyph.Visibility = Visibility.Visible;
            _lastSampledThumb = null;
            _lastSampledColor = null;
            ApplyMediaArtworkTint(null);
        }
    }

    private void ApplyMediaArtworkTint(Color? artworkAccent, bool isLight = false)
    {
        if (artworkAccent is Color glowColor)
        {
            byte glowAlpha = isLight ? (byte)0x38 : (byte)0x64;
            var glow = new RadialGradientBrush(Color.FromArgb(glowAlpha, glowColor.R, glowColor.G, glowColor.B), Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B));
            glow.Freeze();
            MediaAmbientGlow.Fill = glow;
            MediaAmbientGlow.Opacity = isLight ? 0.24 : 0.55;

            var wash = new RadialGradientBrush
            {
                Center = new Point(0.12, 0.2),
                GradientOrigin = new Point(0.12, 0.2),
                RadiusX = 0.68,
                RadiusY = 0.75
            };
            wash.GradientStops.Add(new GradientStop(glowColor, 0.0));
            wash.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
            wash.Freeze();
            CenterAmbientWash.Background = wash;

            var accentBrush = MakeFrozenBrush(glowColor);
            MediaStateBadgeText.Foreground = accentBrush;
            MediaVolumeGlyph.Foreground = accentBrush;
        }
        else
        {
            MediaAmbientGlow.Opacity = 0;
            Color baseWash = TryFindResource("Kin.AmbientWashColor") is Color wc
                ? wc
                : (TryFindResource("Kin.AccentColor") is Color ac ? ac : Color.FromRgb(0x60, 0xA5, 0xFA));
            var wash = new RadialGradientBrush
            {
                Center = new Point(0.12, 0.2),
                GradientOrigin = new Point(0.12, 0.2),
                RadiusX = 0.68,
                RadiusY = 0.75
            };
            wash.GradientStops.Add(new GradientStop(baseWash, 0.0));
            wash.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
            wash.Freeze();
            CenterAmbientWash.Background = wash;
            MediaStateBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
            MediaVolumeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
        }
    }

    private sealed record ClipRowVm(
        ClipboardEntry Entry,
        string BadgeGlyph,
        Brush BadgeBg,
        Brush BadgeFg,
        Visibility GlyphVisibility,
        Visibility ThumbVisibility);

    private static Brush MakeFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private void UpdateClipFilterButtons()
    {
        foreach (Button btn in ClipFilters.Children)
        {
            bool active = string.Equals(btn.Tag as string, _clipFilter, StringComparison.OrdinalIgnoreCase);
            if (active)
            {
                btn.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
                btn.SetResourceReference(BorderBrushProperty, "Kin.AccentBrush");
            }
            else
            {
                btn.SetResourceReference(BackgroundProperty, "Kin.PillIdleBrush");
                btn.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
            }
        }
    }

    private void OnClipFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            _clipFilter = tag;
            UpdateClipFilterButtons();
            ApplyClipboard(_clipboard.Entries);
        }
    }

    private void OnClipSearchChanged(object sender, TextChangedEventArgs e)
    {
        _clipSearch = (ClipSearchBox.Text ?? string.Empty).Trim();
        ClipSearchHint.Visibility = string.IsNullOrEmpty(ClipSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyClipboard(_clipboard.Entries);
    }

    private void OnQuickStashDragOver(object sender, DragEventArgs e)
    {
        bool ok = e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetDataPresent(DataFormats.UnicodeText)
            || e.Data.GetDataPresent(DataFormats.Text)
            || e.Data.GetDataPresent(DataFormats.Bitmap);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        if (ok) QuickStashZone.SetResourceReference(Border.BorderBrushProperty, "Kin.AccentBrush");
        e.Handled = true;
    }

    private void OnQuickStashDragLeave(object sender, DragEventArgs e)
    {
        QuickStashZone.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
    }

    private void OnQuickStashDrop(object sender, DragEventArgs e)
    {
        QuickStashZone.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _clipboard.RecordFiles(files);
        }
        else if (e.Data.GetDataPresent(DataFormats.Bitmap) && e.Data.GetData(DataFormats.Bitmap) is System.Windows.Media.Imaging.BitmapSource bmp)
        {
            _clipboard.RecordImage(bmp, "Stashed image");
        }
        else if (e.Data.GetDataPresent(DataFormats.UnicodeText) && e.Data.GetData(DataFormats.UnicodeText) is string ut)
        {
            _clipboard.RecordText(ut);
        }
        else if (e.Data.GetDataPresent(DataFormats.Text) && e.Data.GetData(DataFormats.Text) is string t)
        {
            _clipboard.RecordText(t);
        }
        e.Handled = true;
    }

    private void ApplyClipboard(IReadOnlyList<ClipboardEntry> entries)
    {
        PauseBtn.Content = _clipboard.IsPaused ? "Resume" : "Pause";

        var filtered = entries.Where(entry =>
        {
            if (_clipFilter != "All" && !string.Equals(entry.Kind.ToString(), _clipFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (_clipSearch.Length == 0) return true;
            return entry.PreviewText.Contains(_clipSearch, StringComparison.OrdinalIgnoreCase)
                || (entry.FullText?.Contains(_clipSearch, StringComparison.OrdinalIgnoreCase) ?? false)
                || entry.MetaLabel.Contains(_clipSearch, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        var rows = filtered.Select(entry =>
        {
            if (entry.Kind == ClipboardItemKind.Image)
                return new ClipRowVm(entry, string.Empty, Brushes.Transparent, Brushes.White, Visibility.Collapsed, Visibility.Visible);

            if (!string.IsNullOrWhiteSpace(entry.ColorHex))
            {
                try
                {
                    var col = (Color)ColorConverter.ConvertFromString(entry.ColorHex);
                    return new ClipRowVm(entry, string.Empty, MakeFrozenBrush(col), Brushes.Transparent, Visibility.Visible, Visibility.Collapsed);
                }
                catch { }
            }

            return entry.Kind switch
            {
                ClipboardItemKind.Link => new ClipRowVm(entry, "\uE71B", MakeFrozenBrush(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8)), MakeFrozenBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)), Visibility.Visible, Visibility.Collapsed),
                ClipboardItemKind.File => new ClipRowVm(entry, "\uE8A5", MakeFrozenBrush(Color.FromArgb(0x28, 0xFB, 0xBF, 0x24)), MakeFrozenBrush(Color.FromRgb(0xFD, 0xE6, 0x8A)), Visibility.Visible, Visibility.Collapsed),
                _ => new ClipRowVm(entry, "\uE8D2", MakeFrozenBrush(Color.FromArgb(0x22, 0xA8, 0x8B, 0xFF)), MakeFrozenBrush(Color.FromRgb(0xC4, 0xB5, 0xFD)), Visibility.Visible, Visibility.Collapsed)
            };
        }).ToList();

        ClipboardList.ItemsSource = rows;
        EmptyClipboardText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyClipboardText.Text = _clipboard.IsPaused && entries.Count == 0
            ? "Clipboard capture is paused. Resume to collect new clips."
            : entries.Count == 0
            ? "Copy text, links, files, or screenshots to see them here."
            : "No clips match the current filter.";
    }

    private async void OnShuffleClick(object sender, RoutedEventArgs e) => await _media.ToggleShuffleAsync();
    private async void OnRepeatClick(object sender, RoutedEventArgs e) => await _media.CycleRepeatAsync();
    private async void OnPrevClick(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private async void OnPlayPauseClick(object sender, RoutedEventArgs e) => await _media.TogglePlayPauseAsync();
    private async void OnNextClick(object sender, RoutedEventArgs e) => await _media.NextAsync();

    private void OnPauseToggleClick(object sender, RoutedEventArgs e) =>
        _clipboard.SetPaused(!_clipboard.IsPaused);

    private void OnClearClick(object sender, RoutedEventArgs e) =>
        _clipboard.Clear();

    private void OnClipboardItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ClipboardEntry entry })
        {
            _clipboard.CopyBack(entry);
        }
    }
}
