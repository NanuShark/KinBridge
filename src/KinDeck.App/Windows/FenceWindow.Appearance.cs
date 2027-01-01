using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KinDeck.App.Models;
using KinDeck.App.Services;

namespace KinDeck.App.Windows;

public partial class FenceWindow
{
    private int _studioRadius = 8;
    private bool _studioCards, _clearGlass, _hasGlass;
    private int Radius => Math.Clamp(Config.RadiusOverride ?? _studioRadius, 0, 30);
    private bool UseCards => (Config.CardTabsOverride ?? _studioCards) && Config.Tabs.Count > 1;
    private string FrameBrush => !_hasGlass ? "Kin.SurfaceFallbackBrush" :
        _clearGlass ? "Kin.SurfaceBrush" : "Kin.SurfaceElevatedBrush";

    public void SetAppearance(int radius, bool cards, bool clearGlass)
    {
        if ((_studioRadius, _studioCards, _clearGlass) == (radius, cards, clearGlass)) return;
        (_studioRadius, _studioCards, _clearGlass) = (radius, cards, clearGlass);
        UpdateAppearance();
        RefreshTabs();
    }

    private void UpdateAppearance()
    {
        int r = Radius;
        FenceFrame.CornerRadius = Config.DockedSide switch
        {
            FenceDockSide.Left => new CornerRadius(0, r, r, 0),
            FenceDockSide.Right => new CornerRadius(r, 0, 0, r),
            _ => new CornerRadius(r)
        };
        FenceFrame.SetResourceReference(Border.BackgroundProperty, FrameBrush);
        bool collapsed = Config.IsRolledUp && !_isHoverExpanded && !_isPeeking;
        HeaderRow.Height = new GridLength(collapsed ? RolledUpHeight - 2 : _clearGlass ? 32 : 36);
        HeaderBorder.BorderThickness = collapsed ? default : new Thickness(0, 0, 0, 1);
        HeaderBorder.CornerRadius = collapsed ? FenceFrame.CornerRadius :
            new CornerRadius(FenceFrame.CornerRadius.TopLeft, FenceFrame.CornerRadius.TopRight, 0, 0);
        if (_clearGlass || collapsed) HeaderBorder.Background = Brushes.Transparent;
        else HeaderBorder.SetResourceReference(Border.BackgroundProperty, "Kin.PillIdleBrush");
        HeaderBorder.Padding = new Thickness(Math.Max(0, r - 18) / 2, 0, Math.Max(0, r - 18) / 2, 0);
        bool cards = UseCards && TabStripBorder.Visibility == Visibility.Visible;
        Cards.Visibility = cards ? Visibility.Visible : Visibility.Collapsed;
        Cards.Radius = Math.Min(15, r);
        Cards.Selected = Config.ActiveTabIndex;
        Cards.Headers = () => Enumerable.Range(0, TabsList.Items.Count)
            .Select(i => TabsList.ItemContainerGenerator.ContainerFromIndex(i)).OfType<FrameworkElement>();
        Cards.Refresh();
        BodyHost.Margin = cards ? new Thickness(7, 1, 12, 6) : default;
        TabStripBorder.Padding = cards ? new Thickness(23, 3, 8, 0) : new Thickness(8, 5, 8, 5);
        TabStripBorder.BorderThickness = cards ? default : new Thickness(0, 0, 0, 1);
        TabWell.Padding = new Thickness(cards ? 0 : 2);
        TabWell.BorderThickness = new Thickness(cards ? 0 : 1);
        if (cards) TabWell.Background = Brushes.Transparent;
        else TabWell.SetResourceReference(Border.BackgroundProperty, "Kin.WellFillBrush");
    }

    private void OnTabSizeChanged(object sender, SizeChangedEventArgs e) => Cards.Refresh();
    private void OnTabsScrolled(object sender, ScrollChangedEventArgs e) => Cards.Refresh();

    private void ApplyTileLayout()
    {
        // Window-local values keep every tab in this fence consistent.
        Resources["Deck.TileWidth"] = Config.CompactIcons ? 54d : 70d;
        Resources["Deck.TileHeight"] = Config.ShowLabels ? 74d : Config.CompactIcons ? 46d : 54d;
        Resources["Deck.LabelVisibility"] = Config.ShowLabels ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RevealContent(UIElement content)
    {
        if (!IsLoaded || content.Visibility == Visibility.Visible || !SystemParameters.ClientAreaAnimation ||
            SystemParameters.HighContrast || _isDraggingOrResizing) return;
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(155))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    private void Shuffle(int direction)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Cards.Shuffle(direction);
        var move = new TranslateTransform();
        BodyHost.RenderTransform = move;
        const double offset = 7;
        var duration = TimeSpan.FromMilliseconds(250);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(direction * offset, 0, duration) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-offset, 0, duration) { EasingFunction = ease });
    }

    private void AddAppearanceMenu(ContextMenu menu)
    {
        var appearance = new MenuItem { Header = "Appearance" };
        menu.Items.Add(appearance);
        void Options<T>(string title, T? current, Action<T?> set, params (string Label, T? Value)[] choices) where T : struct
        {
            var group = new MenuItem { Header = title };
            appearance.Items.Add(group);
            foreach (var (label, value) in choices)
            {
                var option = new MenuItem { Header = label, IsChecked = Nullable.Equals(current, value) };
                option.Click += (_, _) =>
                {
                    set(value);
                    UpdateAppearance();
                    RefreshTabs();
                    _save();
                };
                group.Items.Add(option);
            }
        }
        Options<int>("Shape", Config.RadiusOverride, v => Config.RadiusOverride = v,
            ("Follow KinStudio", null), ("Square", 0), ("Soft", 8), ("Rounded", 18));
        Options<bool>("Tabs", Config.CardTabsOverride, v => Config.CardTabsOverride = v,
            ("Follow KinStudio", null), ("Pills", false), ("Card Stack", true));
        appearance.Items.Add(new Separator());
        void Toggle(string label, bool initial, Action<bool> set)
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = initial };
            item.Click += (_, _) =>
            {
                set(item.IsChecked);
                ApplyTileLayout();
                _save();
            };
            appearance.Items.Add(item);
        }
        Toggle("Show icon labels", Config.ShowLabels, value => Config.ShowLabels = value);
        Toggle("Compact icon spacing", Config.CompactIcons, value => Config.CompactIcons = value);
    }
}
