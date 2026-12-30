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
    private readonly Border[] _hubWaveBars;
    private bool _hubWaveRunning;
    private string _clipFilter = "All";
    private string _clipSearch = string.Empty;
    private bool _syncingVolume;
    private bool _syncingBrightness;
    private bool _syncingMediaVolume;
    private bool _syncingOutputDevice;

    /// <summary>
    /// Calm, read-only hover glance for Main Center (separate from clicking for the full Command Center).
    /// </summary>
    public static UIElement CreateGlance(
        CenterState state,
        SmtcMediaService media,
        ClipboardHistoryService clipboard,
        SystemStatusService? telemetry)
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

        var lines = new List<string>();
        if (media.CurrentState.HasSession) lines.Add($"♪  {media.CurrentState.Title}");
        if (state.Focus is { } f) lines.Add($"⏱  {f}");
        if (state.Unread > 0) lines.Add($"●  {state.Unread} unread alert{(state.Unread == 1 ? "" : "s")}");
        if (clipboard.Entries.Count > 0) lines.Add($"⧉  {clipboard.Entries.Count} clipboard item{(clipboard.Entries.Count == 1 ? "" : "s")}");
        if (telemetry?.LatestSnapshot is { } s) lines.Add($"CPU {s.CpuPercent:0}%  ·  RAM {s.MemoryPercent:0}%  ·  GPU {s.Performance.GpuPercent.Display("%")}");
        if (lines.Count == 0) lines.Add("Desktop ready");

        foreach (string line in lines)
        {
            var tb = new TextBlock { Text = line, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
            stack.Children.Add(tb);
        }

        var hint = new TextBlock { Text = "Click center for Command Center", FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
        stack.Children.Add(hint);
        return stack;
    }

    public CenterDeckCard(SmtcMediaService media, ClipboardHistoryService clipboard, CenterState state,
        Action save, Action close, Action keepOpen, QuickNotesService? notes = null, string initialTab = "Overview",
        SystemStatusService? telemetry = null, Action? openSettings = null, Action? openAiMonitor = null)
    {
        InitializeComponent();
        _hubWaveBars = [Hw0, Hw1, Hw2, Hw3, Hw4, Hw5, Hw6, Hw7, Hw8];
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
            RefreshCockpit();
            if (_state.IsFocusRunning || _state.IsFocusComplete)
                RenderCenter();
        };

        _state.AlertsChanged += RenderAlerts;
        _state.AlertsChanged += RefreshCockpit;
        CommandCards.Headers = () => Tabs.Children.Cast<FrameworkElement>();
        SelectTab(initialTab);
        SetResourceReference(CardTabsProperty, "Kin.CardTabs");
        RenderCenter();
        RefreshCockpit();
        RefreshHubVolume();
        RefreshBrightness();
        RefreshDndAlertsButton();
        UpdateClipFilterButtons();
        _state.Changed += RenderCenter;
        _state.Changed += RefreshDndAlertsButton;

        Loaded += (_, _) =>
        {
            RefreshCockpit();
            RefreshHubVolume();
            RefreshBrightness();
            RefreshMediaAudioControls();
            _hubTimer.Start();
            if (MediaPanel.Visibility == Visibility.Visible || QuickActions.Visibility == Visibility.Visible)
            {
                _tick.Start();
                RefreshProgress();
            }
        };

        ApplyMedia(_media.CurrentState);
        _media.MediaStateChanged += OnMediaChanged;
        ApplyClipboard(_clipboard.Entries);

        _clipboard.HistoryChanged += OnClipboardChanged;
        Unloaded += (_, _) =>
        {
            _tick.Stop();
            _hubTimer.Stop();
            StopHubWave();
            _state.Changed -= RenderCenter;
            _state.Changed -= RefreshDndAlertsButton;
            _state.AlertsChanged -= RenderAlerts;
            _state.AlertsChanged -= RefreshCockpit;
            _media.MediaStateChanged -= OnMediaChanged;
            _clipboard.HistoryChanged -= OnClipboardChanged;
        };
    }

    private void OnThirdTile(object sender, RoutedEventArgs e)
    {
        var pin = _state.Config.PinnedApps.FirstOrDefault(p => CenterState.IsStickyNotes(p.LaunchTarget));
        if ((pin is not null && WindowTrackerService.LaunchApp(pin.LaunchTarget)) ||
            WindowTrackerService.LaunchApp("ms-stickynotes:") ||
            WindowTrackerService.LaunchApp(@"shell:AppsFolder\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App") ||
            WindowTrackerService.LaunchApp("notepad.exe"))
        {
            _close();
        }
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
            card.SelectTab(card._selectedTab);
        }));

    private void SelectTab(string tab)
    {
        if (tab == "Notes") tab = "Overview";
        static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
        bool cards = (bool)GetValue(CardTabsProperty) && tab is "Overview" or "Clipboard";
        int index = tab == "Overview" ? 0 : 1;
        CommandCards.Visibility = Visible(cards);
        CommandCards.Selected = index;
        CommandCards.Refresh();
        if (cards && IsLoaded && _selectedTab != tab) CommandCards.Shuffle(index == 0 ? -1 : 1);
        _selectedTab = tab;
        TabBar.BorderThickness = new Thickness(cards ? 0 : 1);
        TabBar.Padding = cards ? new Thickness(15, 2, 21, 0) : new Thickness(3);
        if (cards) TabBar.Background = Brushes.Transparent;
        else TabBar.SetResourceReference(BackgroundProperty, "Kin.WellFillBrush");
        QuickActions.Margin = ClipboardPanel.Margin = cards ? new Thickness(12, 2, 18, 12) : default;
        foreach (Button button in Tabs.Children)
        {
            bool selected = (string)button.Tag == tab;
            button.Margin = cards ? (selected ? new Thickness(0, 6, 0, 0) : new Thickness(0, 0, 0, 6))
                : new Thickness(1, 0, 1, 0);
            button.Opacity = cards && !selected ? .78 : 1;
            if (selected && !cards)
            {
                button.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
                button.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
            }
            else
            {
                button.BorderBrush = Brushes.Transparent;
                button.Background = Brushes.Transparent;
            }
        }
        bool overview = tab == "Overview";
        bool isAlerts = tab == "Alerts";
        QuickActions.Visibility = Visible(overview);
        AlertsPanel.Visibility = Visible(isAlerts);
        if (isAlerts) RenderAlerts();
        ClipboardPanel.Visibility = Visible(tab == "Clipboard");
        bool isMedia = tab == "Media";
        MediaHeading.Visibility = MediaPanel.Visibility = Visible(isMedia);
        TabBar.Visibility = Visible(!isMedia && !isAlerts);
        if (isMedia)
        {
            ApplyMedia(_media.CurrentState);
            RefreshMediaAudioControls();
            if (IsLoaded) _tick.Start();
        }
        else if (overview)
        {
            ApplyMedia(_media.CurrentState);
            if (IsLoaded) _tick.Start();
        }
        else
        {
            _tick.Stop();
            StopHubWave();
        }
        if (tab == "Alerts") RefreshDndAlertsButton();
        RefreshProgress();
    }

    private void OnSwitchToHub(object sender, RoutedEventArgs e)
    {
        _keepOpen();
        SelectTab("Overview");
    }

    private void RefreshMediaAudioControls()
    {
        _syncingMediaVolume = true;
        VolumeSnapshot? snap = SystemVolumeService.GetVolume();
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

        _syncingOutputDevice = true;
        var devices = SystemVolumeService.GetOutputDevices();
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

        FocusPlayPauseGlyph.Data = running ? PauseGeometry : PlayGeometry;
        FocusPlayPauseGlyph.Margin = running ? new Thickness(0) : new Thickness(1, 0, 0, 0);
        FocusButton.ToolTip = done ? "Reset Focus timer" : running ? "Pause Focus timer" : paused ? "Resume Focus timer" : "Start Focus timer";
        FocusResetBtn.Visibility = running || paused || done ? Visibility.Visible : Visibility.Collapsed;

        ThirdTileButton.Content = "System notes";

        double totalSec = Math.Max(60, _state.FocusMinutes * 60.0);
        double pct = done ? 100
            : (running || paused) ? Math.Clamp((totalSec - rem.TotalSeconds) / totalSec * 100.0, 2, 100)
            : 0;
        double length = Math.PI * (54 - FocusRingArc.StrokeThickness) / FocusRingArc.StrokeThickness;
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
        GreetingSubText.Text = $"{now:ddd, MMM d}  ·  {now:HH:mm}";

        if (_state.Unread > 0)
        {
            HubStatusPill.Visibility = Visibility.Visible;
            HubStatusPillText.Text = _state.Unread == 1 ? "1 alert" : $"{_state.Unread} alerts";
        }
        else if (_state.Focus is { } focus && !focus.Contains("complete", StringComparison.OrdinalIgnoreCase))
        {
            HubStatusPill.Visibility = Visibility.Visible;
            HubStatusPillText.Text = focus;
        }
        else
        {
            HubStatusPill.Visibility = Visibility.Collapsed;
        }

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
        _syncingVolume = true;
        VolumeSnapshot? snap = SystemVolumeService.GetVolume();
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
    }

    private void RefreshBrightness()
    {
        if (!ScreenBrightnessService.IsSupported)
        {
            BrightnessRow.Visibility = Visibility.Collapsed;
            return;
        }
        _syncingBrightness = true;
        BrightnessRow.Visibility = Visibility.Visible;
        int? value = ScreenBrightnessService.GetBrightness();
        BrightnessSlider.Value = value ?? 100;
        BrightnessText.Text = value.HasValue ? $"{value.Value}%" : "—";
        _syncingBrightness = false;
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

    private void RenderAlerts()
    {
        if (AlertsPanel.Visibility != Visibility.Visible) return;
        if (_state.Unread > 0) { _state.MarkRead(); return; }
        AlertRows.Children.Clear();
        if (_state.Alerts.Count == 0)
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
                Text = "New KinBar alerts will appear here",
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
        foreach (var group in _state.Alerts.GroupBy(x => x.Source))
        {
            var header = new TextBlock
            {
                Text = group.Key,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, 6, 0, 4)
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
            AlertRows.Children.Add(header);
            foreach (var alert in group)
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
                dismiss.Click += (_, _) => _state.Dismiss(alert);
                var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                var time = new TextBlock
                {
                    Text = alert.Created.LocalDateTime.ToString("HH:mm"),
                    FontSize = 9.5,
                    Margin = new Thickness(0, 0, 0, 2)
                };
                time.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                var msg = new TextBlock
                {
                    Text = alert.Text,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                };
                msg.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
                body.Children.Add(time);
                body.Children.Add(msg);
                row.Children.Add(dismiss);
                row.Children.Add(body);
                card.Child = row;
                AlertRows.Children.Add(card);
            }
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
        DndAlertsBtn.Content = dnd ? "DND On" : "DND Off";
        if (dnd)
        {
            DndAlertsBtn.Background = new SolidColorBrush(Color.FromArgb(0x3A, 0xA8, 0x8B, 0xFF));
            DndAlertsBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xA8, 0x8B, 0xFF));
        }
        else
        {
            DndAlertsBtn.SetResourceReference(BackgroundProperty, "Kin.PillIdleBrush");
            DndAlertsBtn.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
        }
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

    private void OnFocus(object sender, RoutedEventArgs e) => _state.ToggleFocus();
    private void OnClose(object sender, RoutedEventArgs e) => _close();
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _dragging;
    private bool _seeking;
    private void RefreshProgress()
    {
        if (_dragging || _seeking) return;
        var timeline = _media.Timeline();
        if (QuickActions.Visibility == Visibility.Visible)
        {
            if (timeline is { } ht)
            {
                HubMediaTimeline.Visibility = Visibility.Visible;
                HubMediaProgress.Maximum = ht.Duration;
                HubMediaProgress.Value = ht.Position;
                static string HTime(double s) => $"{(int)s / 60}:{(int)s % 60:00}";
                HubElapsed.Text = HTime(ht.Position);
                HubRemaining.Text = HTime(ht.Duration);
            }
            else
            {
                HubMediaTimeline.Visibility = Visibility.Collapsed;
            }
        }
        if (MediaPanel.Visibility != Visibility.Visible || timeline is not { } t)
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
        Dispatcher.InvokeAsync(() => ApplyMedia(state));

    private void OnClipboardChanged(object? sender, IReadOnlyList<ClipboardEntry> entries) =>
        Dispatcher.InvokeAsync(() => ApplyClipboard(entries));

    private void ApplyMedia(MediaState state)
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

        MediaStateBadge.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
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
            if (CoreKin.UI.Tokens.WallpaperAccentSampler.SampleBitmapAccent(state.Thumbnail) is Color glowColor)
            {
                var glow = new RadialGradientBrush(Color.FromArgb(0x64, glowColor.R, glowColor.G, glowColor.B), Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B));
                glow.Freeze();
                MediaAmbientGlow.Fill = glow;
                MediaAmbientGlow.Opacity = 0.65;
            }
        }
        else
        {
            AlbumArt.Source = null;
            AlbumArt.Visibility = Visibility.Collapsed;
            MusicGlyph.Visibility = Visibility.Visible;
            MediaAmbientGlow.Opacity = 0;
        }

        // Sync inline Prism Hub Media card
        HubMediaTitle.Text = state.HasSession ? state.Title : "Nothing playing";
        HubMediaArtist.Text = state.HasSession ? state.Artist : "Start music in any player";
        HubPlayPauseGlyph.Data = state.IsPlaying ? PauseGeometry : PlayGeometry;
        HubPrevBtn.IsEnabled = state.HasSession && state.CanPrevious;
        HubPlayPauseBtn.IsEnabled = state.HasSession;
        HubNextBtn.IsEnabled = state.HasSession && state.CanNext;
        HubShuffleBtn.IsEnabled = state.HasSession && state.IsShuffleSupported;
        HubShuffleBtn.Opacity = HubShuffleBtn.IsEnabled ? (state.IsShuffleActive ? 1.0 : 0.65) : 0.3;
        HubRepeatBtn.IsEnabled = state.HasSession && state.IsRepeatSupported;
        HubRepeatBtn.Opacity = HubRepeatBtn.IsEnabled ? (state.RepeatMode != "None" ? 1.0 : 0.65) : 0.3;
        HubRepeatGlyph.Text = state.RepeatMode == "Track" ? "\uE8ED" : "\uE8EE";

        if (state.Thumbnail is not null)
        {
            HubAlbumArt.Source = state.Thumbnail;
            HubAlbumArt.Visibility = Visibility.Visible;
            HubMusicGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            HubAlbumArt.Source = null;
            HubAlbumArt.Visibility = Visibility.Collapsed;
            HubMusicGlyph.Visibility = Visibility.Visible;
        }

        if (state.HasSession && state.IsPlaying && QuickActions.Visibility == Visibility.Visible)
            StartHubWave();
        else
            StopHubWave();
    }

    private void StartHubWave()
    {
        if (_hubWaveRunning || !SystemParameters.ClientAreaAnimation) return;
        _hubWaveRunning = true;
        double[] delays = [0, 90, 180, 60, 140, 220, 110, 40, 160];
        double[] durations = [520, 440, 600, 480, 420, 560, 470, 540, 490];
        for (int i = 0; i < _hubWaveBars.Length; i++)
        {
            var bar = _hubWaveBars[i];
            if (bar.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1, 1);
                bar.RenderTransform = st;
            }
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.28, 1.0, TimeSpan.FromMilliseconds(durations[i]))
            {
                AutoReverse = true,
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(delays[i]),
                EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }
            });
        }
    }

    private void StopHubWave()
    {
        if (!_hubWaveRunning) return;
        _hubWaveRunning = false;
        foreach (var bar in _hubWaveBars)
        {
            if (bar.RenderTransform is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                st.ScaleY = 1.0;
            }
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
        ClipsButton.Content = entries.Count.ToString();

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
        EmptyClipboardText.Text = entries.Count == 0
            ? "Copy text, links, files, or screenshots to see them here."
            : "No clips match the current filter.";

        ClipsButton.ApplyTemplate();
        if (ClipsButton.Template.FindName("LatestClipPreview", ClipsButton) is TextBlock preview)
        {
            preview.Text = entries.Count == 0
                ? "Text & screenshots"
                : entries[0].Kind == ClipboardItemKind.Image
                    ? $"Image · {entries[0].MetaLabel}"
                    : entries[0].PreviewText;
        }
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
