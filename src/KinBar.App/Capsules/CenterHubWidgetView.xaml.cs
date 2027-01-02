using Windows.Networking.Connectivity;
using KinBar.App.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CoreKin.UI.Tokens;
using KinBar.Core.Models;
using KinBar.Core.Services;
using MediaState = KinBar.Core.Models.MediaState;

namespace KinBar.App.Capsules;

public partial class CenterHubWidgetView : UserControl
{
    private static readonly Color FocusAmber = Color.FromRgb(0xFB, 0xBF, 0x24);
    private static readonly Color FolioLime = Color.FromRgb(0xD9, 0xEC, 0x8C);
    private static readonly Brush FolioPrismBg = FreezeBrush(new LinearGradientBrush(
        Color.FromRgb(0x2A, 0x22, 0x30), Color.FromRgb(0x17, 0x13, 0x1B), 90));
    private static readonly SolidColorBrush FolioPrismRim = Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush FolioPrismFg = Freeze(new SolidColorBrush(Color.FromRgb(0xF3, 0xEC, 0xE4)));
    private static readonly SolidColorBrush FolioPrismMuted = Freeze(new SolidColorBrush(Color.FromRgb(0xA9, 0x9C, 0xA6)));
    private static readonly SolidColorBrush FolioLimeBrush = Freeze(new SolidColorBrush(FolioLime));
    private static Brush FreezeBrush(Brush b) { b.Freeze(); return b; }
    private bool _folioPrism;
    private bool IsFolio => _folioPrism || TryFindResource("Kin.IsFolioTheme") is true;

    internal bool IsOverviewShortcut => _state.Config.CenterUtility == "KinDesk";

    internal void UseFolioPrism()
    {
        _folioPrism = true;
        ((StackPanel)UtilityShortcut.Parent).Children.Remove(UtilityShortcut);
        ((Grid)QuickStatus.Parent).Children.Remove(QuickStatus);
        foreach (var divider in ((Grid)Content).Children.OfType<Border>())
            divider.Visibility = Visibility.Collapsed;
        CenterPillButton.Height = 44;
        CenterPillButton.Resources["Kin.TextPrimaryBrush"] = FolioPrismFg;
        CenterPillButton.Resources["Kin.TextSecondaryBrush"] = FolioPrismMuted;
        CenterPillButton.Resources["Kin.SurfaceHoverBrush"] = FolioPrismBg;
        Refresh();
    }
    private static readonly SolidColorBrush FocusAmberBrush = Freeze(new SolidColorBrush(FocusAmber));
    private static readonly Geometry MusicGeometry = Geometry.Parse("M10,4 L20,2 L20,16 A4,4 0 1 1 18,12.5 L18,7 L10,9 L10,18 A4,4 0 1 1 8,14.5 L8,4 Z");
    private static readonly Geometry SparkGeometry = Geometry.Parse("M2,6 H7 V14 H2 Z M9,4 H15 V14 H9 Z M17,6 H22 V14 H17 Z M1,16 H23 V18 H1 Z");
    private static readonly Geometry CopyGeometry = Geometry.Parse("M8 7H20V21H8ZM5 16H3V3H15V4");
    private static readonly (string Id, string Label, Geometry Icon)[] UtilityPresets =
    [
        ("KinDesk", "KinDesk", Geometry.Parse("M3,4 H10 V11 H3 Z M14,4 H21 V11 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z")),
        ("Focus", "Focus Timer", Geometry.Parse("M12,21 A8,8 0 1 1 12,5 A8,8 0 1 1 12,21 Z M12,9 V13 L15,15 M9.5,2.5 H14.5")),
        ("StickyNotes", "System Notes", Geometry.Parse("M5,4 H19 V15 L14,20 H5 Z M14,20 V15 H19")),
        ("TaskManager", "Task Manager", Geometry.Parse("M2,12 H6 L8.5,5 L12,18 L14.5,10 L17,12 H22")),
        ("Custom", "Custom app / URI…", Geometry.Parse("M13,2 L4,14 H11 L10,22 L19,10 H12 Z"))
    ];

    private readonly SmtcMediaService _media;
    private readonly ClipboardHistoryService _clipboard;
    private readonly Action<FrameworkElement> _hoverEnter;
    private readonly Action _hoverLeave;
    private readonly Action<FrameworkElement> _togglePin;
    private readonly CenterState _state;

    private static readonly SolidColorBrush IdleArtFrameBrush = Freeze(new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)));

    private bool _subscribed;
    private Color? _cachedTintColor;
    private SolidColorBrush? _cachedTintBrush;
    private SolidColorBrush? _cachedBorderBrush;
    private SolidColorBrush? _cachedBgBrush;
    private SolidColorBrush? _cachedFocusBorderBrush;
    private SolidColorBrush? _cachedFocusBgBrush;

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private (SolidColorBrush Fill, SolidColorBrush Border, SolidColorBrush Bg, SolidColorBrush FocusBorder, SolidColorBrush FocusBg) GetTintBrushes(Color tint)
    {
        if (_cachedTintColor != tint || _cachedTintBrush is null || _cachedBorderBrush is null || _cachedBgBrush is null ||
            _cachedFocusBorderBrush is null || _cachedFocusBgBrush is null)
        {
            _cachedTintColor = tint;
            _cachedTintBrush = Freeze(new SolidColorBrush(tint));
            _cachedBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x70, tint.R, tint.G, tint.B)));
            _cachedBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x1E, tint.R, tint.G, tint.B)));
            _cachedFocusBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x88, FocusAmber.R, FocusAmber.G, FocusAmber.B)));
            _cachedFocusBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x1E, FocusAmber.R, FocusAmber.G, FocusAmber.B)));
        }

        return (_cachedTintBrush, _cachedBorderBrush, _cachedBgBrush, _cachedFocusBorderBrush, _cachedFocusBgBrush);
    }

    private readonly DispatcherTimer _ephemeralTimer;
    private bool _ephemeralActive;
    private string _cachedArtKey = string.Empty;
    private Color? _cachedArtAccent;
    private Guid? _lastSeenClipId;
    private long _lastWheelTick;
    private bool _waveRunning;
    private Border[] _waveBars = [];

    public CenterHubWidgetView(
        CenterState state,
        SmtcMediaService media,
        ClipboardHistoryService clipboard,
        Action<FrameworkElement> hoverEnter,
        Action hoverLeave,
        Action<FrameworkElement> togglePin,
        Action<FrameworkElement> toggleQuickControls, Action<FrameworkElement> openAlerts,
        Action<FrameworkElement>? openMedia = null,
        Action? saveConfig = null,
        Action? openUtilitySettings = null,
        Action? hideHover = null,
        Action? openHomeOverview = null)
    {
        InitializeComponent();
        _state = state;
        _media = media;
        _clipboard = clipboard;
        _hoverEnter = hoverEnter;
        _hoverLeave = hoverLeave;
        _togglePin = togglePin;
        UtilityShortcut.Click += (_, _) =>
        {
            switch (_state.Config.CenterUtility)
            {
                case "Snip":
                    hideHover?.Invoke();
                    WindowTrackerService.LaunchApp("ms-screenclip:");
                    break;
                case "Focus":
                    _state.ToggleFocus();
                    break;
                case "Notes":
                case "StickyNotes":
                    hideHover?.Invoke();
                    var pin = _state.Config.PinnedApps.FirstOrDefault(p => CenterState.IsStickyNotes(p.LaunchTarget));
                    if (!((pin is not null && WindowTrackerService.LaunchApp(pin.LaunchTarget)) ||
                          WindowTrackerService.LaunchApp("ms-stickynotes:") ||
                          WindowTrackerService.LaunchApp(@"shell:AppsFolder\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App")))
                    {
                        WindowTrackerService.LaunchApp("notepad.exe");
                    }
                    break;
                case "TaskManager":
                    hideHover?.Invoke();
                    WindowTrackerService.LaunchApp("taskmgr.exe");
                    break;
                case "Custom":
                    hideHover?.Invoke();
                    string custom = _state.Config.CenterUtilityCustomCommand?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(custom))
                    {
                        WindowTrackerService.LaunchApp(custom);
                    }
                    else
                    {
                        openUtilitySettings?.Invoke();
                    }
                    break;
                default:
                    hideHover?.Invoke();
                    openHomeOverview?.Invoke();
                    break;
            }
        };
        UtilityShortcut.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            hideHover?.Invoke();
            var menu = new ContextMenu { PlacementTarget = UtilityShortcut };
            string current = _state.Config.CenterUtility;
            foreach (var preset in UtilityPresets)
            {
                if (preset.Id == "Custom") menu.Items.Add(new Separator());
                var entry = new MenuItem
                {
                    Header = preset.Label,
                    IsChecked = string.Equals(current, preset.Id, StringComparison.OrdinalIgnoreCase)
                };
                string id = preset.Id;
                entry.Click += (_, _) =>
                {
                    _state.Config.CenterUtility = id;
                    saveConfig?.Invoke();
                    RefreshUtility();
                    if (id == "Custom") openUtilitySettings?.Invoke();
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        };
        void Preview(BarAlert item) => ShowEphemeral(item.Source,
            state.Config.HideAlertDetails ? "New notification" : item.Text, Colors.LightSkyBlue);
        QuickStatus.Click += (_, _) => toggleQuickControls(QuickStatus);
        var statusTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        statusTimer.Tick += (_, _) => RefreshQuickStatus();

        _waveBars = [Wave0, Wave1, Wave2, Wave3, Wave4];
        _lastSeenClipId = _clipboard.Entries.FirstOrDefault()?.Id;

        _ephemeralTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2400)
        };
        _ephemeralTimer.Tick += (_, _) =>
        {
            _ephemeralTimer.Stop();
            _ephemeralActive = false;
            Refresh();
        };

        Loaded += (_, _) =>
        {
            if (!_subscribed)
            {
                _subscribed = true;
                state.PreviewAlert += Preview;
                _state.Changed += Refresh;
                _media.MediaStateChanged += OnMediaChanged;
                _clipboard.HistoryChanged += OnClipboardChanged;
            }
            RefreshQuickStatus();
            Refresh();
            statusTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            statusTimer.Stop();
            _ephemeralTimer.Stop();
            StopWaveAnimation();
            if (_subscribed)
            {
                _subscribed = false;
                state.PreviewAlert -= Preview;
                _state.Changed -= Refresh;
                _media.MediaStateChanged -= OnMediaChanged;
                _clipboard.HistoryChanged -= OnClipboardChanged;
            }
        };

        Refresh();
    }

    public void ShowVolumeTakeover(VolumeSnapshot snapshot)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _ephemeralActive = true;
            SetPillWidth(256);
            _ephemeralTimer.Stop();
            _ephemeralTimer.Interval = TimeSpan.FromMilliseconds(1700);

            StopWaveAnimation();
            WavePanel.Visibility = Visibility.Collapsed;
            InlineMediaControls.Visibility = Visibility.Collapsed;
            ArtFrame.Visibility = Visibility.Collapsed;
            PrimaryLabel.Visibility = Visibility.Collapsed;
            SubLabel.Visibility = Visibility.Collapsed;

            bool folio = IsFolio;
            Color accent = folio ? FolioLime : TryFindResource("Kin.AccentColor") is Color c ? c : Color.FromRgb(0x80, 0xE6, 0xFF);
            var brushes = GetTintBrushes(accent);
            if (folio)
            {
                CenterPillButton.Background = FolioPrismBg;
                CenterPillButton.BorderBrush = FolioPrismRim;
                VolumeHudText.Foreground = FolioPrismFg;
                VolumeHudIcon.Foreground = FolioLimeBrush;
                VolumeHudBar.Foreground = FolioLimeBrush;
            }
            else
            {
                CenterPillButton.BorderBrush = brushes.Border;
                CenterPillButton.Background = brushes.Bg;
                VolumeHudText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
                VolumeHudIcon.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
                VolumeHudBar.SetResourceReference(ProgressBar.ForegroundProperty, "Kin.AccentBrush");
            }

            VolumeHudPanel.Visibility = Visibility.Visible;
            VolumeHudIcon.Text = snapshot.IsMuted || snapshot.Percent == 0 ? "\uE74F"
                : snapshot.Percent < 34 ? "\uE993"
                : snapshot.Percent < 67 ? "\uE994"
                : "\uE995";
            VolumeHudBar.Value = snapshot.IsMuted ? 0 : snapshot.Percent;
            VolumeHudText.Text = snapshot.IsMuted ? "Mute" : $"{snapshot.Percent}%";

            _ephemeralTimer.Start();
        });
    }

    /// <summary>
    /// Temporarily morphs the Center Pill into a quiet micro-toast (volume, copy, status) before restoring cleanly.
    /// </summary>
    public void ShowEphemeral(string title, string subtitle, Color accent, BitmapSource? thumbnail = null, int durationMs = 2400)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _ephemeralActive = true;
            VolumeHudPanel.Visibility = Visibility.Collapsed;
            ArtFrame.Visibility = Visibility.Visible;
            PrimaryLabel.Visibility = Visibility.Visible;
            SetPillWidth(256);
            _ephemeralTimer.Stop();
            _ephemeralTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(800, durationMs));

            StopWaveAnimation();
            WavePanel.Visibility = Visibility.Collapsed;
            InlineMediaControls.Visibility = Visibility.Collapsed;

            PrimaryLabel.Text = title;
            SubLabel.Text = subtitle;
            SubLabel.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;

            var accentBrush = Freeze(new SolidColorBrush(accent));
            CenterPillButton.BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xB8, accent.R, accent.G, accent.B)));
            CenterPillButton.Background = _folioPrism ? FolioPrismBg : Freeze(new SolidColorBrush(Color.FromArgb(0x28, accent.R, accent.G, accent.B)));

            if (thumbnail is not null)
            {
                MiniArt.Source = thumbnail;
                MiniArt.Visibility = Visibility.Visible;
                Glyph.Visibility = Visibility.Collapsed;
                KinBarLogoImage.Visibility = Visibility.Collapsed;
            }
            else
            {
                MiniArt.Source = null;
                MiniArt.Visibility = Visibility.Collapsed;
                KinBarLogoImage.Visibility = Visibility.Collapsed;
                Glyph.Data = title.StartsWith("Copied", StringComparison.OrdinalIgnoreCase) ? CopyGeometry : SparkGeometry;
                Glyph.Fill = accentBrush;
                Glyph.Visibility = Visibility.Visible;
            }

            _ephemeralTimer.Start();
        });
    }

    private void OnMediaChanged(object? sender, MediaState state) => Dispatcher.InvokeAsync(Refresh);

    private void OnClipboardChanged(object? sender, IReadOnlyList<ClipboardEntry> entries) => Dispatcher.InvokeAsync(() =>
    {
        if (entries.Count > 0 && entries[0].Id != _lastSeenClipId)
        {
            _lastSeenClipId = entries[0].Id;
            ClipboardEntry latest = entries[0];
            Color accent = TryFindResource("Kin.AccentColor") is Color c ? c : Color.FromRgb(0x80, 0xE6, 0xFF);
            string sub = latest.Kind == ClipboardItemKind.Image ? $"Screenshot · {latest.MetaLabel}" : latest.PreviewText;
            if (!_state.Config.QuietAlerts)
                ShowEphemeral("Copied", _state.Config.HideAlertDetails ? "" : sub, accent,
                    _state.Config.HideAlertDetails ? null : latest.ImageThumbnail, 2300);
            return;
        }

        if (entries.Count == 0)
        {
            _lastSeenClipId = null;
        }
        Refresh();
    });

    public void RefreshUtility()
    {
        string id = _state.Config.CenterUtility;
        var preset = UtilityPresets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (preset.Id is null) preset = UtilityPresets[0];

        UtilityIcon.Data = preset.Icon;
        string label = preset.Id == "Custom"
            ? (string.IsNullOrWhiteSpace(_state.Config.CenterUtilityCustomCommand)
                ? "Custom utility (click to set)"
                : $"Custom: {_state.Config.CenterUtilityCustomCommand.Trim()}")
            : preset.Id == "Focus" && _state.Focus is { } focusText
                ? focusText
                : preset.Label;

        UtilityShortcut.ToolTip = $"{label} (right-click to change)";
        System.Windows.Automation.AutomationProperties.SetName(UtilityShortcut, label);

        bool focusOn = preset.Id == "Focus" && _state.Focus is not null &&
                       !_state.Focus.Contains("complete", StringComparison.OrdinalIgnoreCase);
        if (focusOn)
            UtilityIcon.Stroke = FocusAmberBrush;
        else
            UtilityIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Kin.TextPrimaryBrush");
    }

    private void Refresh()
    {
        RefreshUtility();
        if (_ephemeralActive) return;

        VolumeHudPanel.Visibility = Visibility.Collapsed;
        ArtFrame.Visibility = Visibility.Visible;
        PrimaryLabel.Visibility = Visibility.Visible;

        MediaState m = _media.CurrentState;
        bool focusActive = _state.Focus is not null;
        bool activeMedia = !focusActive && m.HasSession && m.IsPlaying;

        PrimaryLabel.Text = activeMedia ? m.Title : _state.Focus ?? "";
        SubLabel.Text = activeMedia ? m.Artist : "";
        SubLabel.Visibility = string.IsNullOrWhiteSpace(SubLabel.Text) ? Visibility.Collapsed : Visibility.Visible;

        bool folio = IsFolio;
        Color defaultAccent = folio ? FolioLime : TryFindResource("Kin.AccentColor") is Color ac ? ac : Color.FromRgb(0x80, 0xE6, 0xFF);
        Color tint = defaultAccent;

        if (folio && (_folioPrism || activeMedia || focusActive))
        {
            // Signature Folio obsidian Prism capsule against Ivory or Smoked Glass bars.
            CenterPillButton.Background = FolioPrismBg;
            CenterPillButton.BorderBrush = FolioPrismRim;
            PrimaryLabel.Foreground = FolioPrismFg;
            SubLabel.Foreground = FolioPrismMuted;
            PlayPauseGlyph.Foreground = FolioPrismFg;
        }
        else
        {
            PrimaryLabel.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            SubLabel.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
            PlayPauseGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            if (activeMedia && m.Thumbnail is not null && _state.Config.AdaptiveMediaColors)
            {
                bool isLight = TryFindResource("Kin.IsLightTheme") is true;
                string key = $"{m.Title}|{m.Artist}|{isLight}";
                if (!string.Equals(_cachedArtKey, key, StringComparison.Ordinal))
                {
                    _cachedArtKey = key;
                    _cachedArtAccent = WallpaperAccentSampler.SampleBitmapAccent(m.Thumbnail, forLightSurface: isLight);
                }
                tint = _cachedArtAccent ?? defaultAccent;
                var brushes = GetTintBrushes(tint);
                CenterPillButton.BorderBrush = brushes.Border;
                CenterPillButton.Background = brushes.Bg;
            }
            else if (focusActive)
            {
                tint = FocusAmber;
                var brushes = GetTintBrushes(tint);
                CenterPillButton.BorderBrush = brushes.FocusBorder;
                CenterPillButton.Background = brushes.FocusBg;
            }
            else
            {
                CenterPillButton.BorderBrush = Brushes.Transparent;
                CenterPillButton.Background = Brushes.Transparent;
            }
        }

        var tintBrushes = GetTintBrushes(tint);
        Glyph.Data = activeMedia ? MusicGeometry : SparkGeometry;
        Glyph.Fill = tintBrushes.Fill;


        bool showWave = activeMedia;
        SetPillWidth(activeMedia ? 308 : _state.Focus != null ? 168 : 44);
        InlineMediaControls.Visibility = activeMedia ? Visibility.Visible : Visibility.Collapsed;
        if (activeMedia)
        {
            PlayPauseGlyph.Text = "\uE769";
            PlayPauseMediaBtn.ToolTip = "Pause";
        }
        WavePanel.Visibility = showWave ? Visibility.Visible : Visibility.Collapsed;
        if (showWave)
        {
            foreach (var bar in _waveBars) bar.Background = tintBrushes.Fill;
            StartWaveAnimation();
        }
        else
        {
            StopWaveAnimation();
        }

        if (activeMedia && m.Thumbnail is not null)
        {
            MiniArt.Source = m.Thumbnail;
            MiniArt.Visibility = Visibility.Visible;
            Glyph.Visibility = Visibility.Collapsed;
            KinBarLogoImage.Visibility = Visibility.Collapsed;
        }
        else if (!activeMedia && !focusActive)
        {
            MiniArt.Source = null;
            MiniArt.Visibility = Visibility.Collapsed;
            Glyph.Visibility = Visibility.Collapsed;
            KinBarLogoImage.Visibility = Visibility.Visible;
        }
        else
        {
            MiniArt.Source = null;
            MiniArt.Visibility = Visibility.Collapsed;
            KinBarLogoImage.Visibility = Visibility.Collapsed;
            Glyph.Visibility = Visibility.Visible;
        }
    }

    private bool _featured;
    public void SetFeatured(bool featured)
    {
        _featured = featured;
        CenterPillButton.Height = featured ? 46 : 38;
        if (!_ephemeralActive) Refresh();
    }

    private void SetPillWidth(double width)
    {
        bool hero = _featured && width == 44;
        ArtFrame.Width = ArtFrame.Height = hero ? 40 : 28;
        ArtFrame.CornerRadius = new CornerRadius(hero ? 20 : 14);
        ArtFrame.Background = width == 44 ? Brushes.Transparent : IdleArtFrameBrush;
        ArtFrame.Margin = new Thickness(0, 0, width == 44 ? 0 : 8, 0);
        Glyph.Width = Glyph.Height = width == 44 ? 16 : 12;
        KinBarLogoImage.Width = KinBarLogoImage.Height = hero ? 38 : 28;
        if (hero)
        {
            Glyph.Width = Glyph.Height = 23;
            width = 56;
        }
        if (Math.Abs(CenterPillButton.Width - width) < 1) return;
        double from = CenterPillButton.Width;
        CenterPillButton.BeginAnimation(WidthProperty, null);
        CenterPillButton.Width = width;
        if (SystemParameters.ClientAreaAnimation)
            CenterPillButton.BeginAnimation(WidthProperty, new DoubleAnimation(from, width, TimeSpan.FromMilliseconds(180))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void StartWaveAnimation()
    {
        if (_waveRunning || !SystemParameters.ClientAreaAnimation || TryFindResource("Kin.PowerSaver") is true) return;
        _waveRunning = true;

        double[] delaysMs = [0, 140, 70, 210, 110];
        double[] durationsMs = [560, 440, 520, 470, 610];
        for (int i = 0; i < _waveBars.Length; i++)
        {
            var bar = _waveBars[i];
            if (bar.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1, 1);
                bar.RenderTransform = st;
            }
            var anim = new DoubleAnimation(0.28, 1.0, TimeSpan.FromMilliseconds(durationsMs[i]))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(delaysMs[i]),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            st.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
    }

    private void StopWaveAnimation()
    {
        if (!_waveRunning) return;
        _waveRunning = false;
        foreach (var bar in _waveBars)
        {
            if (bar.RenderTransform is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                st.ScaleY = 1.0;
            }
        }
    }

    private async void OnCenterMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_media.CurrentState.HasSession) return;
        long now = Environment.TickCount64;
        if (now - _lastWheelTick < 350) return;
        _lastWheelTick = now;
        e.Handled = true;

        if (e.Delta < 0)
            await _media.NextAsync();
        else if (e.Delta > 0)
            await _media.PreviousAsync();
    }

    private void RefreshQuickStatus()
    {
        var (icon, network) = ReadNetwork();
        NetworkIcon.Visibility = icon.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SignalBars.Visibility = icon.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NetworkIcon.Text = icon;
        var volume = SystemVolumeService.GetVolume();
        SoundIcon.Text = volume switch
        {
            null or { IsMuted: true } or { Percent: 0 } => "\uE74F",
            { Percent: < 34 } => "\uE993",
            { Percent: < 67 } => "\uE994",
            _ => "\uE995"
        };
        string audio = volume is not { } v ? "Audio unavailable" :
            v.IsMuted ? "Muted" : $"Volume {v.Percent}%";

        var (battery, percent, charging) = WindowsQuickControlsService.ReadPowerStatus();
        if (battery) _state.CheckWarning("Battery", !charging && percent <= 20, $"Battery at {percent}%");
        if (icon != "?") _state.CheckWarning("Network", icon == "\uE774", network);
        BatteryFrame.Visibility = battery ? Visibility.Visible : Visibility.Collapsed;
        BatteryFill.Width = battery ? 14 * percent / 100.0 : 0;
        BatteryFill.SetResourceReference(BackgroundProperty, charging ? "Kin.StatusGoodBrush" :
            percent <= 20 ? "Kin.StatusWarnBrush" : "Kin.TextPrimaryBrush");
        PowerIcon.Text = charging ? "\uE945" : "";
        ChargeLabel.Text = battery ? $"{percent}%" : percent < 0 ? "?" : "AC";
        string power = battery ? $"Battery {percent}%{(charging ? " \u00b7 Charging" : "")}" :
            percent < 0 ? "Power unavailable" : "AC power";
        string summary = $"{network} \u00b7 {audio} \u00b7 {power}";
        QuickStatus.ToolTip = $"Quick Controls\n{summary}";
        System.Windows.Automation.AutomationProperties.SetHelpText(QuickStatus, summary);
    }

    private (string Icon, string Label) ReadNetwork()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile?.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.InternetAccess)
                return ("\uE774", profile is null ? "Offline" : "No internet access");
            if (profile.IsWlanConnectionProfile)
            {
                if (profile.GetSignalBars() is not byte bars) return ("\uE701", "Wi-Fi connected");
                if (SignalBars.Children.Count == 0)
                    for (int i = 0; i < 5; i++)
                    {
                        var bar = new Border { Width = 2, Height = 4 + 2.5 * i, Margin = new Thickness(0,0,1,0),
                            VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1) };
                        bar.SetResourceReference(BackgroundProperty, "Kin.TextPrimaryBrush");
                        SignalBars.Children.Add(bar);
                    }
                for (int i = 0; i < 5; i++) SignalBars.Children[i].Opacity = i < bars ? 1 : .22;
                return ("", $"Wi-Fi signal {bars}/5");
            }
            if (profile.IsWwanConnectionProfile)
                return ("\uE870", "Cellular connected");
            return ("\uE839", "Internet connected");
        }
        catch (Exception)
        {
            return ("?", "Network status unavailable");
        }
    }

    private async void OnInlinePrevClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await _media.PreviousAsync();
    }

    private async void OnInlinePlayPauseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await _media.TogglePlayPauseAsync();
    }

    private async void OnInlineNextClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await _media.NextAsync();
    }

    private void OnCenterClick(object sender, RoutedEventArgs e) => _togglePin(CenterPillButton);
    private void OnCenterMouseEnter(object sender, MouseEventArgs e) => _hoverEnter(CenterPillButton);
    private void OnCenterMouseLeave(object sender, MouseEventArgs e) => _hoverLeave();
}
