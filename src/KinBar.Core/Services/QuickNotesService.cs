using System.IO;
using System.Text.Json;

namespace KinBar.Core.Services;

public sealed class QuickNoteItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = string.Empty;
    public bool IsDone { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Lightweight local To-Do / Quick Notes store persisted atomically at %LOCALAPPDATA%\CoreKin\KinBar\notes.json.
/// </summary>
public sealed class QuickNotesService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly List<QuickNoteItem> _items = [];

    public IReadOnlyList<QuickNoteItem> Items => _items;
    public event EventHandler<IReadOnlyList<QuickNoteItem>>? NotesChanged;

    public QuickNotesService(string? customPath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoreKin",
                "KinBar",
                "notes.json")
            : customPath;
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var loaded = JsonSerializer.Deserialize<List<QuickNoteItem>>(File.ReadAllText(_filePath), JsonOptions);
                if (loaded is not null)
                {
                    _items.Clear();
                    _items.AddRange(loaded.Where(n => !string.IsNullOrWhiteSpace(n.Text)));
                    return;
                }
            }
        }
        catch
        {
        }
        _items.Clear();
    }

    public QuickNoteItem Add(string text)
    {
        var item = new QuickNoteItem { Text = text.Trim() };
        _items.Insert(0, item);
        SaveAndNotify();
        return item;
    }

    public void ToggleDone(Guid id)
    {
        var item = _items.FirstOrDefault(n => n.Id == id);
        if (item is null) return;
        item.IsDone = !item.IsDone;
        SaveAndNotify();
    }

    public void Remove(Guid id)
    {
        if (_items.RemoveAll(n => n.Id == id) > 0)
        {
            SaveAndNotify();
        }
    }

    public void ClearCompleted()
    {
        if (_items.RemoveAll(n => n.IsDone) > 0)
        {
            SaveAndNotify();
        }
    }

    private readonly object _writeLock = new();

    private void SaveAndNotify()
    {
        lock (_writeLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = $"{_filePath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_items, JsonOptions));
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
            }
        }
        NotesChanged?.Invoke(this, _items.ToList());
    }
}
