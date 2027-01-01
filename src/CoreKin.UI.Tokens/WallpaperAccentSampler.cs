using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CoreKin.UI.Tokens;

/// <summary>
/// Samples a tasteful accent color from the active Windows desktop wallpaper using documented APIs,
/// caching the result by file path and timestamp so repeated reads incur ~0 CPU cost.
/// </summary>
public static class WallpaperAccentSampler
{
    private const uint SPI_GETDESKWALLPAPER = 0x0073;
    private const int MAX_PATH = 260;

    private static readonly object Sync = new();
    private static Color[,]? _map;

    // Use only a tiny decoded wallpaper, never a desktop capture.
    public static Color SampleAt(double x, double y, Color fallback)
    {
        lock (Sync)
        {
            if (_map == null) return fallback;
            int ix = (int)Math.Round(Math.Clamp(x, 0, 1) * (_map.GetLength(0) - 1));
            int iy = (int)Math.Round(Math.Clamp(y, 0, 1) * (_map.GetLength(1) - 1));
            Color sample = _map[ix, iy];
            if (sample.A < 128 || Math.Max(sample.R, Math.Max(sample.G, sample.B)) -
                Math.Min(sample.R, Math.Min(sample.G, sample.B)) < 12) return fallback;
            return TuneAccentForDarkGlass(sample);
        }
    }

    private static string? _cachedPath;
    private static DateTime _cachedWriteTimeUtc;
    private static WallpaperAccentResult? _cachedResult;

    public readonly record struct WallpaperAccentResult(Color AccentColor, Color TintedSurfaceBase, string Source);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, char[] pvParam, uint fWinIni);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetColorizationColor(out uint pcrColorization, [MarshalAs(UnmanagedType.Bool)] out bool pfOpaqueBlend);

    public static void InvalidateCache()
    {
        lock (Sync)
        {
            _map = null;
            _cachedPath = null;
            _cachedWriteTimeUtc = default;
            _cachedResult = null;
        }
    }

    public static WallpaperAccentResult Sample()
    {
        string path = GetWallpaperPath();
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            DateTime writeTime;
            try
            {
                writeTime = File.GetLastWriteTimeUtc(path);
            }
            catch
            {
                writeTime = default;
            }

            lock (Sync)
            {
                if (_cachedResult is { } cached &&
                    string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedWriteTimeUtc == writeTime)
                {
                    return cached;
                }
            }

            if (TrySampleFromImage(path, out Color imageAccent))
            {
                Color tunedAccent = TuneAccentForDarkGlass(imageAccent);
                Color tintedSurface = MixColors(Color.FromRgb(0x0E, 0x12, 0x1A), tunedAccent, 0.22);
                var result = new WallpaperAccentResult(tunedAccent, tintedSurface, $"Wallpaper:{Path.GetFileName(path)}");

                lock (Sync)
                {
                    _cachedPath = path;
                    _cachedWriteTimeUtc = writeTime;
                    _cachedResult = result;
                }

                return result;
            }
        }

        Color fallbackAccent = TryGetDwmColorizationColor(out Color dwmColor)
            ? TuneAccentForDarkGlass(dwmColor)
            : Color.FromRgb(0x5B, 0x8D, 0xEF);

        Color fallbackSurface = MixColors(Color.FromRgb(0x0E, 0x12, 0x1A), fallbackAccent, 0.20);
        return new WallpaperAccentResult(fallbackAccent, fallbackSurface, "DwmColorizationFallback");
    }

    private static string GetWallpaperPath()
    {
        var buffer = new char[MAX_PATH];
        if (!SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)buffer.Length, buffer, 0))
        {
            return string.Empty;
        }

        int nullIndex = Array.IndexOf(buffer, '\0');
        return nullIndex >= 0 ? new string(buffer, 0, nullIndex) : new string(buffer);
    }

    public static bool IsWindowsLightTheme()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is 1;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    public static bool TryGetWindowsAccentColor(out Color color)
    {
        color = default;
        try
        {
            object? raw = Microsoft.Win32.Registry.GetValue(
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
                color = Color.FromRgb(
                    (byte)(val & 0xFF),
                    (byte)((val >> 8) & 0xFF),
                    (byte)((val >> 16) & 0xFF));
                return true;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Fall through to DWM colorization.
        }

        return TryGetDwmColorizationColor(out color);
    }

    private static bool TryGetDwmColorizationColor(out Color color)
    {
        color = default;
        try
        {
            int hr = DwmGetColorizationColor(out uint argb, out _);
            if (hr == 0)
            {
                color = Color.FromRgb(
                    (byte)((argb >> 16) & 0xFF),
                    (byte)((argb >> 8) & 0xFF),
                    (byte)(argb & 0xFF));
                return true;
            }
        }
        catch
        {
            // Ignore when DWM colorization is unavailable.
        }

        return false;
    }

    private static bool TrySampleFromImage(string filePath, out Color accent)
    {
        accent = default;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelHeight = 24;
            bitmap.DecodePixelWidth = 32;
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            FormatConvertedBitmap converted = new(bitmap, PixelFormats.Bgra32, null, 0);
            converted.Freeze();

            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            var map = new Color[width, height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * stride + x * 4;
                map[x, y] = Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]);
            }
            lock (Sync) _map = map;

            double sumR = 0;
            double sumG = 0;
            double sumB = 0;
            double weightSum = 0;

            double allR = 0;
            double allG = 0;
            double allB = 0;
            int count = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];
                if (a < 128)
                {
                    continue;
                }

                allR += r;
                allG += g;
                allB += b;
                count++;

                (_, double s, double l) = RgbToHsl(r, g, b);
                if (l < 0.08 || l > 0.92)
                {
                    continue;
                }

                double weight = Math.Max(0.05, s * s * (1.0 - Math.Abs(l - 0.52)));
                sumR += r * weight;
                sumG += g * weight;
                sumB += b * weight;
                weightSum += weight;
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
        catch
        {
            // Fall through to DWM colorization fallback.
        }

        return false;
    }

    public static Color TuneAccentForDarkGlass(Color raw)
    {
        (double h, double s, double l) = RgbToHsl(raw.R, raw.G, raw.B);
        double clampedS = Math.Clamp(s, 0.38, 0.82);
        double clampedL = Math.Clamp(l, 0.58, 0.72);
        return HslToRgb(h, clampedS, clampedL);
    }

    public static Color TuneAccentForLightGlass(Color raw)
    {
        (double h, double s, double l) = RgbToHsl(raw.R, raw.G, raw.B);
        double clampedS = Math.Clamp(s, 0.42, 0.80);
        double clampedL = Math.Clamp(l, 0.26, 0.38);
        return HslToRgb(h, clampedS, clampedL);
    }

    /// <summary>
    /// Samples a saturation-weighted dominant accent from any BitmapSource (e.g., SMTC album art thumbnail)
    /// and tunes it for legible dark-glass or light-glass rim lights and washes.
    /// </summary>
    public static Color? SampleBitmapAccent(BitmapSource? source, bool forLightSurface = false)
    {
        if (source is null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
        {
            return null;
        }

        try
        {
            BitmapSource working = source;
            if (working.PixelWidth > 32 || working.PixelHeight > 32)
            {
                double scale = Math.Min(32.0 / working.PixelWidth, 32.0 / working.PixelHeight);
                var scaled = new TransformedBitmap(working, new ScaleTransform(scale, scale));
                scaled.Freeze();
                working = scaled;
            }

            var converted = new FormatConvertedBitmap(working, PixelFormats.Bgra32, null, 0);
            converted.Freeze();

            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            double sumR = 0, sumG = 0, sumB = 0, weightSum = 0;
            double allR = 0, allG = 0, allB = 0;
            int count = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
                if (a < 128) continue;

                allR += r; allG += g; allB += b;
                count++;

                (_, double s, double l) = RgbToHsl(r, g, b);
                if (l < 0.08 || l > 0.92) continue;

                double weight = Math.Max(0.05, s * s * (1.0 - Math.Abs(l - 0.52)));
                sumR += r * weight;
                sumG += g * weight;
                sumB += b * weight;
                weightSum += weight;
            }

            if (weightSum > 0.001)
            {
                var raw = Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(sumR / weightSum), 0, 255),
                    (byte)Math.Clamp(Math.Round(sumG / weightSum), 0, 255),
                    (byte)Math.Clamp(Math.Round(sumB / weightSum), 0, 255));
                return forLightSurface ? TuneAccentForLightGlass(raw) : TuneAccentForDarkGlass(raw);
            }

            if (count > 0)
            {
                var raw = Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(allR / count), 0, 255),
                    (byte)Math.Clamp(Math.Round(allG / count), 0, 255),
                    (byte)Math.Clamp(Math.Round(allB / count), 0, 255));
                return forLightSurface ? TuneAccentForLightGlass(raw) : TuneAccentForDarkGlass(raw);
            }
        }
        catch
        {
            // Ignore malformed bitmaps gracefully.
        }

        return null;
    }

    public static Color MixColors(Color a, Color b, double ratioB)
    {
        double t = Math.Clamp(ratioB, 0.0, 1.0);
        double inv = 1.0 - t;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(a.R * inv + b.R * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G * inv + b.G * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B * inv + b.B * t), 0, 255));
    }

    private static (double H, double S, double L) RgbToHsl(byte rByte, byte gByte, byte bByte)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2.0;

        if (Math.Abs(max - min) < 0.0001)
        {
            return (0, 0, l);
        }

        double d = max - min;
        double s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;

        if (max == r)
        {
            h = (g - b) / d + (g < b ? 6.0 : 0.0);
        }
        else if (max == g)
        {
            h = (b - r) / d + 2.0;
        }
        else
        {
            h = (r - g) / d + 4.0;
        }

        h /= 6.0;
        return (h, s, l);
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        double r, g, b;

        if (s < 0.0001)
        {
            r = g = b = l;
        }
        else
        {
            double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
            double p = 2.0 * l - q;
            r = HueToRgb(p, q, h + 1.0 / 3.0);
            g = HueToRgb(p, q, h);
            b = HueToRgb(p, q, h - 1.0 / 3.0);
        }

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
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
}
