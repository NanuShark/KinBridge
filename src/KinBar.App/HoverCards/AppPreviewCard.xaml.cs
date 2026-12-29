using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using KinBar.Core.Interop;
using System.Windows;
using System.Windows.Controls;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class AppPreviewCard : UserControl
{
    private RunningAppItem _item;
    internal bool HasPreview => _item.IsRunning;
    private nint _thumbnail;
    private readonly WindowTrackerService _tracker;
    private readonly Action _hideHost;

    public AppPreviewCard(
        RunningAppItem item,
        WindowTrackerService tracker,
        Action hideHost)
    {
        InitializeComponent();
        _item = item;
        _tracker = tracker;
        _hideHost = hideHost;

        if (item.IsRunning)
        {
            Width = 264;
            HeaderRow.Margin = new Thickness(0, 0, 0, 10);
            Preview.Visibility = Visibility.Visible;
            Preview.IsVisibleChanged += (_, _) => UpdateThumbnail();
            Preview.SizeChanged += (_, _) => UpdateThumbnail();
            Unloaded += (_, _) => ClearThumbnail();
        }
        else
        {
            AppIcon.Visibility = Visibility.Collapsed;
            AppTitle.Foreground = System.Windows.Media.Brushes.White;
            AppTitle.Effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color = (System.Windows.Media.Color)FindResource("Kin.ShadowColor"), ShadowDepth = 1, BlurRadius = 4, Opacity = 1 };
        }
        if (item.Windows.Count > 1)
        {
            foreach (var window in item.Windows)
            {
                var row = new Button
                {
                    Content = new TextBlock { Text = window.Title, TextTrimming = TextTrimming.CharacterEllipsis },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Style = (Style)FindResource("KinPillButtonStyle"),
                    Margin = new Thickness(0, 0, 0, 4),
                    Padding = new Thickness(8, 5, 8, 5)
                };
                row.MouseEnter += (_, _) =>
                {
                    SelectWindow(item with { Hwnd = window.Hwnd, Title = window.Title, ProcessId = window.ProcessId,
                        IsActive = window.IsActive, IsMinimized = window.IsMinimized });
                    UpdateThumbnail();
                };
                row.Click += (_, _) => { _hideHost(); _tracker.ActivateOrToggleApp(window); };
                WindowList.Children.Add(row);
            }
        }
        SelectWindow(item);
    }

    private void SelectWindow(RunningAppItem item)
    {
        _item = item;
        AppIcon.Source = item.Icon;
        AppTitle.Text = item.Title;

    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeMethods.RECT Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(nint host, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out NativeMethods.POINT size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties props);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);

    private void ClearThumbnail()
    {
        if (_thumbnail != 0) DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = 0;
    }

    private void UpdateThumbnail()
    {
        ClearThumbnail();
        Preview.Child.Visibility = Visibility.Visible;
        if (!Preview.IsVisible || Preview.ActualWidth <= 0 || Preview.ActualHeight <= 0 ||
            Window.GetWindow(this) is not Window host ||
            DwmRegisterThumbnail(new WindowInteropHelper(host).Handle, _item.Hwnd, out _thumbnail) != 0) return;
        if (DwmQueryThumbnailSourceSize(_thumbnail, out var size) != 0 || size.X <= 0 || size.Y <= 0) return;

        var dpi = VisualTreeHelper.GetDpi(Preview);
        var center = Preview.TranslatePoint(new Point(Preview.ActualWidth / 2, Preview.ActualHeight / 2), host);
        double scale = Math.Min(Preview.ActualWidth / size.X, Preview.ActualHeight / size.Y);
        var props = new ThumbnailProperties
        {
            Flags = 0x1 | 0x8, // Destination rectangle and visibility
            Visible = 1,
            Destination = new NativeMethods.RECT
            {
                Left = (int)((center.X - size.X * scale / 2) * dpi.DpiScaleX),
                Right = (int)((center.X + size.X * scale / 2) * dpi.DpiScaleX),
                Top = (int)((center.Y - size.Y * scale / 2) * dpi.DpiScaleY),
                Bottom = (int)((center.Y + size.Y * scale / 2) * dpi.DpiScaleY)
            }
        };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref props) == 0)
            Preview.Child.Visibility = Visibility.Hidden;
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        _hideHost();
        _tracker.ActivateOrToggleApp(_item);
    }
}
