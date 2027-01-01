using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KinBridge.Manager;

internal sealed partial class Manager
{
    private SystemThemeProbe.Desktop? lastDesktop;
    private int previewGeneration;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyWindowFrame();
    }

    // Leave hit testing, window snapping and caption buttons to Windows.
    private void ApplyWindowFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || cleanedUp) return;
        bool contrast = SystemParameters.HighContrast;
        void Set(int attr, int value) => DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int));
        Set(20, contrast ? 0 : 1); // DWMWA_USE_IMMERSIVE_DARK_MODE
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        Set(34, contrast ? -1 : 0x00333230); // border, COLORREF (BGR)
        Set(35, contrast ? -1 : 0x00181514); // caption matches #141518
        Set(36, contrast ? -1 : 0x00EFF4F6); // text matches #f6f4ef
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    // Deliver the wallpaper separately from the frequent status payload. Neither
    // the wallpaper path nor a screen capture is exposed to the web view.
    private async void RefreshDesktopPreview(SystemThemeProbe.Desktop? source = null)
    {
        if (cleanedUp || !webViewInitialized || !IsVisible) return;
        var desktop = source ?? SystemThemeProbe.DesktopSource();
        if (lastDesktop == desktop) return;
        lastDesktop = desktop;
        int generation = ++previewGeneration;
        try
        {
            var image = await Task.Run(() => EncodeWallpaper(desktop.Path));
            if (cleanedUp || generation != previewGeneration) return;
            var c = desktop.Background;
            Post(new { desktopPreview = image, desktopColor = $"#{c.R:X2}{c.G:X2}{c.B:X2}" });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A temporary shell or WebView failure can be retried on the next refresh.
            if (generation == previewGeneration) lastDesktop = null;
        }
    }

    internal static string? EncodeWallpaper(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = input;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1280;
            image.EndInit();
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0)));
            using var output = new MemoryStream();
            encoder.Save(output);
            return Convert.ToBase64String(output.GetBuffer(), 0, checked((int)output.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException or InvalidOperationException or COMException)
        {
            return null;
        }
    }
}
