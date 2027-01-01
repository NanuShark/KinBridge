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
    private int _maxEntries = 15;
    public int MaxEntryLimit => _maxEntries;

    public void SetMaxEntries(int limit)
    {
        _maxEntries = Math.Clamp(limit, 4, 30);
        if (_entries.Count > _maxEntries)
        {
            while (_entries.Count > _maxEntries)
                _entries.RemoveAt(_entries.Count - 1);
            HistoryChanged?.Invoke(this, _entries.ToList());
        }
    }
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
        if (_maxEntries <= 8 && (long)image.PixelWidth * image.PixelHeight * 4 > 4L * 1024 * 1024)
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

    public void RecordText(string raw)
    {
        if (_disposed || _isPaused || string.IsNullOrWhiteSpace(raw)) return;

        string clipped = raw.Length > MaxTextLength ? raw[..MaxTextLength] : raw;
        string trimmed = clipped.Trim();
        string preview = clipped
            .Replace("\r\n", " ")
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Replace('\t', ' ')
            .Trim();

        if (preview.Length > 84)
            preview = preview[..84] + "…";

        // Skip consecutive identical text copies
        if (_entries.Count > 0 &&
            _entries[0].Kind is ClipboardItemKind.Text or ClipboardItemKind.Link &&
            string.Equals(_entries[0].FullText, clipped, StringComparison.Ordinal))
        {
            return;
        }

        bool isLink = !trimmed.Contains('\n') && !trimmed.Contains(' ') &&
            Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        string? colorHex = System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"\A#[0-9a-fA-F]{6}\z")
            ? trimmed.ToUpperInvariant()
            : null;

        string meta = colorHex is not null
            ? "Color"
            : isLink && Uri.TryCreate(trimmed, UriKind.Absolute, out var hostUri)
                ? hostUri.Host
                : $"{raw.Length} chars";

        InsertEntry(new ClipboardEntry
        {
            Id = Guid.NewGuid(),
            Kind = isLink ? ClipboardItemKind.Link : ClipboardItemKind.Text,
            CapturedAt = DateTime.Now,
            FullText = clipped,
            PreviewText = preview,
            ColorHex = colorHex,
            MetaLabel = meta
        });
    }

    public void RecordFiles(IEnumerable<string> paths)
    {
        if (_disposed || _isPaused) return;
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
        if (list.Count == 0) return;

        string preview = list.Count == 1
            ? System.IO.Path.GetFileName(list[0])
            : $"{list.Count} files ({System.IO.Path.GetFileName(list[0])}…)";
        if (string.IsNullOrWhiteSpace(preview)) preview = list[0];

        string meta = $"{list.Count} item{(list.Count == 1 ? "" : "s")}";
        if (list.Count == 1 && System.IO.File.Exists(list[0]))
        {
            try
            {
                long len = new System.IO.FileInfo(list[0]).Length;
                meta = len < 1024 ? $"{len} B"
                    : len < 1024 * 1024 ? $"{len / 1024.0:0.#} KB"
                    : $"{len / (1024.0 * 1024.0):0.#} MB";
            }
            catch { }
        }

        InsertEntry(new ClipboardEntry
        {
            Id = Guid.NewGuid(),
            Kind = ClipboardItemKind.File,
            CapturedAt = DateTime.Now,
            PreviewText = preview,
            FullText = string.Join(Environment.NewLine, list),
            FilePaths = list,
            MetaLabel = meta
        });
    }

    public void CopyBack(ClipboardEntry entry)
    {
        try
        {
            _ignoreNextUpdate = true;
            if (entry.Kind is ClipboardItemKind.Text or ClipboardItemKind.Link && !string.IsNullOrEmpty(entry.FullText))
            {
                Clipboard.SetText(entry.FullText);
            }
            else if (entry.Kind == ClipboardItemKind.Image && entry.FullImage is not null)
            {
                Clipboard.SetImage(entry.FullImage);
            }
            else if (entry.Kind == ClipboardItemKind.File && entry.FilePaths is { Count: > 0 } files)
            {
                var drop = new System.Collections.Specialized.StringCollection();
                foreach (string f in files) drop.Add(f);
                Clipboard.SetFileDropList(drop);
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

            if (Clipboard.ContainsFileDropList())
            {
                var dropped = Clipboard.GetFileDropList();
                var paths = new List<string>(dropped.Count);
                foreach (string? p in dropped)
                {
                    if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
                }
                if (paths.Count > 0)
                {
                    RecordFiles(paths);
                    return;
                }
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
                RecordText(Clipboard.GetText());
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
            object? raw = data?.GetData("CanIncludeInClipboardHistory");
            if (raw is System.IO.MemoryStream ms && ms.Length >= 4)
            {
                byte[] buf = ms.ToArray();
                int allowed = BitConverter.ToInt32(buf, 0);
                return allowed == 0;
            }
            if (raw is byte[] bytes && bytes.Length >= 4)
                return BitConverter.ToInt32(bytes, 0) == 0;
        }
        catch
        {
        }

        // Fail closed when the exclusion format is present but could not be verified as allowed.
        return true;
    }

    private void InsertEntry(ClipboardEntry entry)
    {
        _entries.Insert(0, entry);
        while (_entries.Count > _maxEntries)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }

        // Cap retained full-resolution images to avoid unbounded RAM growth (keep thumbnails).
        int fullImagesKept = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Kind == ClipboardItemKind.Image && _entries[i].FullImage is not null)
            {
                fullImagesKept++;
                if (fullImagesKept > 8)
                {
                    var old = _entries[i];
                    _entries[i] = new ClipboardEntry
                    {
                        Id = old.Id,
                        Kind = old.Kind,
                        CapturedAt = old.CapturedAt,
                        PreviewText = old.PreviewText,
                        ImageThumbnail = old.ImageThumbnail,
                        FullImage = null,
                        MetaLabel = old.MetaLabel
                    };
                }
            }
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
