using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

/// <summary>
/// Extracts and caches real Windows application icons as frozen WPF BitmapSources.
/// Only destroys icon handles owned by this process (SHGetFileInfo), never shared HWND/class icons.
/// </summary>
public sealed class IconCacheService
{
    private readonly ConcurrentDictionary<string, (BitmapSource? Icon, long ExpiresTick)> _exeIconCache = new(StringComparer.OrdinalIgnoreCase);

    public BitmapSource? GetIcon(IntPtr hwnd, string executablePath)
    {
        if (!string.IsNullOrWhiteSpace(executablePath) &&
            _exeIconCache.TryGetValue(executablePath, out var cached) &&
            (cached.Icon is not null || (hwnd == IntPtr.Zero && Environment.TickCount64 < cached.ExpiresTick)))
        {
            return cached.Icon;
        }

        BitmapSource? fromExe = !string.IsNullOrWhiteSpace(executablePath) && (File.Exists(executablePath) || executablePath.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            ? ExtractFromFile(executablePath)
            : null;

        if (fromExe is not null && !string.IsNullOrWhiteSpace(executablePath))
        {
            _exeIconCache[executablePath] = (fromExe, long.MaxValue);
            return fromExe;
        }

        if (hwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(executablePath))
        {
            // Expire negative icon lookups after 30s so transiently unavailable icons recover.
            _exeIconCache[executablePath] = (null, Environment.TickCount64 + 30_000);
            return null;
        }

        if (hwnd != IntPtr.Zero)
        {
            BitmapSource? fromHwnd = ExtractFromWindow(hwnd);
            if (fromHwnd is not null)
            {
                if (!string.IsNullOrWhiteSpace(executablePath))
                {
                    _exeIconCache[executablePath] = (fromHwnd, long.MaxValue);
                }
                return fromHwnd;
            }
        }

        return null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string path, nint context, out nint pidl, uint flags, out uint attributes);

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", ExactSpelling = true)]
    private static extern nint GetItemIcon(nint pidl, uint attributes, ref NativeMethods.SHFILEINFO info, uint size, uint flags);

    private static BitmapSource? ExtractFromFile(string path)
    {
        try
        {
            var shfi = new NativeMethods.SHFILEINFO();
            uint size = (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>();
            uint flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
            IntPtr result;
            if (path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            {
                if (SHParseDisplayName(path, 0, out var pidl, 0, out _) != 0) return null;
                try { result = GetItemIcon(pidl, 0, ref shfi, size, flags | 0x8 /* SHGFI_PIDL */); }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            else result = NativeMethods.SHGetFileInfo(path, 0, ref shfi, size, flags);

            if (result != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
            {
                try
                {
                    return CreateFrozenBitmap(shfi.hIcon);
                }
                finally
                {
                    NativeMethods.DestroyIcon(shfi.hIcon);
                }
            }
        }
        catch
        {
            // Swallow shell icon lookup failures gracefully.
        }

        return null;
    }

    private static BitmapSource? ExtractFromWindow(IntPtr hwnd)
    {
        IntPtr hIcon = TrySendGetIcon(hwnd, NativeMethods.ICON_BIG);
        if (hIcon == IntPtr.Zero)
        {
            hIcon = TrySendGetIcon(hwnd, NativeMethods.ICON_SMALL2);
        }
        if (hIcon == IntPtr.Zero)
        {
            hIcon = TrySendGetIcon(hwnd, NativeMethods.ICON_SMALL);
        }
        if (hIcon == IntPtr.Zero)
        {
            hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
        }
        if (hIcon == IntPtr.Zero)
        {
            hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICONSM);
        }

        if (hIcon == IntPtr.Zero)
        {
            return null;
        }

        // Do NOT call DestroyIcon on icons borrowed from another window/class.
        return CreateFrozenBitmap(hIcon);
    }

    private static IntPtr TrySendGetIcon(IntPtr hwnd, int iconType)
    {
        IntPtr res = NativeMethods.SendMessageTimeout(
            hwnd,
            NativeMethods.WM_GETICON,
            new IntPtr(iconType),
            IntPtr.Zero,
            NativeMethods.SMTO_ABORTIFHUNG,
            80,
            out IntPtr hIcon);

        return res != IntPtr.Zero ? hIcon : IntPtr.Zero;
    }

    private static BitmapSource? CreateFrozenBitmap(IntPtr hIcon)
    {
        try
        {
            BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
    }
}
