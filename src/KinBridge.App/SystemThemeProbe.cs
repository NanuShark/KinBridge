using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace KinBridge.Manager;

internal static class SystemThemeProbe
{
    private const uint SPI_GETDESKWALLPAPER = 0x0073;

    private static readonly object Sync = new();
    private static string? _cachedWallPath;
    private static DateTime _cachedWallWriteUtc;
    private static (string AccentHex, string SurfaceHex)? _cachedWallColors;

    public static void InvalidateCache()
    {
        lock (Sync)
        {
            _cachedWallPath = null;
            _cachedWallWriteUtc = default;
            _cachedWallColors = null;
        }
    }

    public static bool IsWindowsLightTheme()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is 1;
        }
        catch
        {
            return false;
        }
    }

    public static string GetWindowsAccentHex()
    {
        try
        {
            object? raw = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM",
                "AccentColor", null);
            uint? abgr = raw switch
            {
                int i => unchecked((uint)i),
                uint u => u,
                _ => null
            };
            if (abgr is uint val)
            {
                return ToHex(Color.FromRgb(
                    (byte)(val & 0xFF),
                    (byte)((val >> 8) & 0xFF),
                    (byte)((val >> 16) & 0xFF)));
            }
        }
        catch { }

        try
        {
            if (DwmGetColorizationColor(out uint argb, out _) == 0)
            {
                return ToHex(Color.FromRgb(
                    (byte)((argb >> 16) & 0xFF),
                    (byte)((argb >> 8) & 0xFF),
                    (byte)(argb & 0xFF)));
            }
        }
        catch { }

        return "#0078d4";
    }

    internal readonly record struct Desktop(string Path, DateTime Modified, Color Background);

    internal static (string AccentHex, string SurfaceHex) GetWallpaperColors(Desktop desktop)
    {
        var (path, writeUtc, _) = desktop;
        if (!string.IsNullOrEmpty(path))
        {
            lock (Sync)
            {
                if (_cachedWallColors is { } cached &&
                    string.Equals(_cachedWallPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedWallWriteUtc == writeUtc)
                {
                    return cached;
                }
            }

            if (TrySampleWallpaper(path, out Color accent))
            {
                Color tuned = TuneForDarkGlass(accent);
                Color surface = Mix(Color.FromRgb(0x0E, 0x12, 0x1A), tuned, 0.22);
                var res = (ToHex(tuned), ToHex(surface));
                lock (Sync)
                {
                    _cachedWallPath = path;
                    _cachedWallWriteUtc = writeUtc;
                    _cachedWallColors = res;
                }
                return res;
            }
        }

        string winHex = GetWindowsAccentHex();
        var winColor = ParseHex(winHex, Color.FromRgb(0x5B, 0x8D, 0xEF));
        var fallbackSurface = Mix(Color.FromRgb(0x0E, 0x12, 0x1A), winColor, 0.20);
        return (winHex, ToHex(fallbackSurface));
    }

    internal static Desktop DesktopSource()
    {
        string path = GetWallpaperPath();
        DateTime modified = default;
        if (!string.IsNullOrWhiteSpace(path))
        {
            // A slideshow or removable drive can leave the original unavailable.
            // A blank path means Windows is using a solid colour.
            if (!File.Exists(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            try { modified = File.GetLastWriteTimeUtc(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new(path, modified, System.Windows.SystemColors.DesktopColor);
    }

    private static string GetWallpaperPath()
    {
        var buffer = new char[32768];
        if (!SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)buffer.Length, buffer, 0))
            return string.Empty;
        int nullIdx = Array.IndexOf(buffer, '\0');
        return nullIdx >= 0 ? new string(buffer, 0, nullIdx) : new string(buffer);
    }

    private static bool TrySampleWallpaper(string filePath, out Color accent)
    {
        accent = default;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = 32;
            bmp.DecodePixelHeight = 24;
            bmp.UriSource = new Uri(filePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            converted.Freeze();

            int stride = converted.PixelWidth * 4;
            byte[] px = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(px, stride, 0);

            double sumR = 0, sumG = 0, sumB = 0, weightSum = 0;
            double allR = 0, allG = 0, allB = 0;
            int count = 0;

            for (int i = 0; i < px.Length; i += 4)
            {
                byte b = px[i], g = px[i + 1], r = px[i + 2], a = px[i + 3];
                if (a < 128) continue;
                allR += r; allG += g; allB += b; count++;

                (_, double s, double l) = RgbToHsl(r, g, b);
                if (l < 0.08 || l > 0.92) continue;

                double w = Math.Max(0.05, s * s * (1.0 - Math.Abs(l - 0.52)));
                sumR += r * w; sumG += g * w; sumB += b * w; weightSum += w;
            }

            if (weightSum > 0.001)
            {
                accent = Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(sumR / weightSum), 0, 255),
                    (byte)Math.Clamp(Math.Round(sumG / weightSum), 0, 255),
                    (byte)Math.Clamp(Math.Round(sumB / weightSum), 0, 255));
                return true;
            }
            if (count > 0)
            {
                accent = Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(allR / count), 0, 255),
                    (byte)Math.Clamp(Math.Round(allG / count), 0, 255),
                    (byte)Math.Clamp(Math.Round(allB / count), 0, 255));
                return true;
            }
        }
        catch { }
        return false;
    }

    private static string ToHex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    private static Color ParseHex(string hex, Color fallback)
    {
        if (hex is { Length: 7 } && hex[0] == '#' &&
            int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int rgb))
            return Color.FromRgb((byte)(rgb >> 16), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
        return fallback;
    }

    private static Color Mix(Color a, Color b, double ratioB)
    {
        double t = Math.Clamp(ratioB, 0, 1);
        double inv = 1 - t;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(a.R * inv + b.R * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G * inv + b.G * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B * inv + b.B * t), 0, 255));
    }

    private static Color TuneForDarkGlass(Color raw)
    {
        (double h, double s, double l) = RgbToHsl(raw.R, raw.G, raw.B);
        return HslToRgb(h, Math.Clamp(s, 0.38, 0.82), Math.Clamp(l, 0.58, 0.72));
    }

    private static (double H, double S, double L) RgbToHsl(byte rByte, byte gByte, byte bByte)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 0.0001) return (0, 0, l);
        double d = max - min;
        double s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6.0 : 0.0)
            : max == g ? (b - r) / d + 2.0
            : (r - g) / d + 4.0;
        return (h / 6.0, s, l);
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s < 0.0001)
        {
            byte v = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromRgb(v, v, v);
        }
        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0), 0, 255));
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0.0) t += 1.0;
        if (t > 1.0) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, [Out] char[] pvParam, uint fWinIni);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetColorizationColor(out uint pcrColorization, [MarshalAs(UnmanagedType.Bool)] out bool pfOpaqueBlend);
}
