using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Event-driven, strictly in-memory clipboard history using documented AddClipboardFormatListener.
/// Zero keyboard hooks, zero disk persistence, and automatically honors password-manager exclusion flags.
/// </summary>
public sealed class ClipboardHistoryService : IDisposable
{
    private const int MaxEntries = 15;
    private const int MaxTextLength = 4096;

    private readonly uint _excludeFormat;
    private readonly uint _canIncludeFormat;
    private readonly List<ClipboardEntry> _entries = [];
    private HwndSource? _messageWindow;
    private bool _isPaused;
    private bool _ignoreNextUpdate;
    private bool _disposed;

    public bool IsPaused => _isPaused;
    public bool IsListenerActive => _messageWindow is not null;
    public IReadOnlyList<ClipboardEntry> Entries => _entries;
    public event EventHandler<IReadOnlyList<ClipboardEntry>>? HistoryChanged;

    private readonly System.Windows.Threading.DispatcherTimer _expiry = new() { Interval = TimeSpan.FromSeconds(10) };
    public int RetentionMinutes { get; private set; }

    public void SetRetention(int minutes)
    {
        RetentionMinutes = minutes is 15 or 60 or 1440 ? minutes : 0;
        _expiry.IsEnabled = RetentionMinutes > 0;
        Expire(DateTime.UtcNow);
    }

    internal void Expire(DateTime utcNow)
    {
        if (RetentionMinutes > 0 && _entries.RemoveAll(e =>
            e.CapturedAt.ToUniversalTime() <= utcNow.AddMinutes(-RetentionMinutes)) > 0)
            HistoryChanged?.Invoke(this, _entries.ToList());
    }

    public void Remove(Guid id)
    {
        if (_entries.RemoveAll(e => e.Id == id) > 0)
            HistoryChanged?.Invoke(this, _entries.ToList());
    }

    public ClipboardHistoryService()
    {
        _expiry.Tick += (_, _) => Expire(DateTime.UtcNow);
        _excludeFormat = NativeMethods.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        _canIncludeFormat = NativeMethods.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    }

    public void Start()
    {
        if (_disposed || _messageWindow is not null)
        {
            return;
        }

        var parameters = new HwndSourceParameters("KinBarClipboardListener")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE (invisible message-only window)
        };

        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
        NativeMethods.AddClipboardFormatListener(_messageWindow.Handle);
    }

    public void SetPaused(bool paused)
    {
        _isPaused = paused;
        HistoryChanged?.Invoke(this, _entries.ToList());
    }

    public void Clear()
    {
        _entries.Clear();
        HistoryChanged?.Invoke(this, []);
    }

    public void RecordImage(BitmapSource image, string label = "Screenshot")
    {
        if (_disposed || _isPaused)
        {
            return;
        }

        BitmapSource frozen = EnsureFrozen(image);
        BitmapSource thumb = CreateThumbnail(frozen, 96);

        var entry = new ClipboardEntry
        {
            Id = Guid.NewGuid(),
            Kind = ClipboardItemKind.Image,
            CapturedAt = DateTime.Now,
            PreviewText = label,
            ImageThumbnail = thumb,
            FullImage = frozen,
            MetaLabel = $"{frozen.PixelWidth}×{frozen.PixelHeight}"
        };

        InsertEntry(entry);
    }

    public void CopyBack(ClipboardEntry entry)
    {
        try
        {
            _ignoreNextUpdate = true;
            if (entry.Kind == ClipboardItemKind.Text && !string.IsNullOrEmpty(entry.FullText))
            {
                Clipboard.SetText(entry.FullText);
            }
            else if (entry.Kind == ClipboardItemKind.Image && entry.FullImage is not null)
            {
                Clipboard.SetImage(entry.FullImage);
            }
        }
        catch
        {
            _ignoreNextUpdate = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            OnClipboardUpdated();
        }
        return IntPtr.Zero;
    }

    private void OnClipboardUpdated()
    {
        if (_disposed || _isPaused)
        {
            return;
        }

        if (_ignoreNextUpdate)
        {
            _ignoreNextUpdate = false;
            return;
        }

        try
        {
            // Honor Windows & password-manager exclusion markers (Bitwarden, 1Password, KeePass, etc.)
            if (_excludeFormat != 0 && NativeMethods.IsClipboardFormatAvailable(_excludeFormat))
            {
                return;
            }

            if (IsExplicitlyExcludedFromHistory())
            {
                return;
            }

            if (Clipboard.ContainsImage())
            {
                BitmapSource? bmp = Clipboard.GetImage();
                if (bmp is not null)
                {
                    RecordImage(bmp, "Copied image");
                }
                return;
            }

            if (Clipboard.ContainsText())
            {
                string raw = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return;
                }

                string clipped = raw.Length > MaxTextLength ? raw[..MaxTextLength] : raw;
                string preview = clipped
                    .Replace("\r\n", " ")
                    .Replace('\n', ' ')
                    .Replace('\r', ' ')
                    .Replace('\t', ' ')
                    .Trim();

                if (preview.Length > 84)
                {
                    preview = preview[..84] + "…";
                }

                // Skip consecutive identical text copies
                if (_entries.Count > 0 &&
                    _entries[0].Kind == ClipboardItemKind.Text &&
                    string.Equals(_entries[0].FullText, clipped, StringComparison.Ordinal))
                {
                    return;
                }

                InsertEntry(new ClipboardEntry
                {
                    Id = Guid.NewGuid(),
                    Kind = ClipboardItemKind.Text,
                    CapturedAt = DateTime.Now,
                    FullText = clipped,
                    PreviewText = preview,
                    MetaLabel = $"{raw.Length} chars"
                });
            }
        }
        catch
        {
            // Clipboard may be temporarily locked by another app; ignore silently.
        }
    }

    private bool IsExplicitlyExcludedFromHistory()
    {
        if (_canIncludeFormat == 0 || !NativeMethods.IsClipboardFormatAvailable(_canIncludeFormat))
        {
            return false;
        }

        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data?.GetData("CanIncludeInClipboardHistory") is System.IO.MemoryStream ms && ms.Length >= 4)
            {
                byte[] buf = ms.ToArray();
                int allowed = BitConverter.ToInt32(buf, 0);
                return allowed == 0;
            }
        }
        catch
        {
        }

        return false;
    }

    private void InsertEntry(ClipboardEntry entry)
    {
        _entries.Insert(0, entry);
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }

        HistoryChanged?.Invoke(this, _entries.ToList());
    }

    private static BitmapSource EnsureFrozen(BitmapSource source)
    {
        if (source.CanFreeze && !source.IsFrozen)
        {
            source.Freeze();
        }
        return source;
    }

    private static BitmapSource CreateThumbnail(BitmapSource source, int maxWidth)
    {
        if (source.PixelWidth <= maxWidth)
        {
            return source;
        }

        double scale = maxWidth / (double)source.PixelWidth;
        var transformed = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        transformed.Freeze();
        return transformed;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _expiry.Stop();
        if (_messageWindow is not null)
        {
            try
            {
                NativeMethods.RemoveClipboardFormatListener(_messageWindow.Handle);
                _messageWindow.RemoveHook(WndProc);
                _messageWindow.Dispose();
            }
            catch
            {
            }
            _messageWindow = null;
        }

        _entries.Clear();
    }
}
