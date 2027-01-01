using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Diagnostics;

namespace KinBar.Core.Services;

public sealed record CalendarReminder(string Id, string DateKey, string Text, DateTimeOffset CreatedUtc);

/// <summary>
/// Lightweight local calendar reminder storage persisted atomically at %LOCALAPPDATA%\CoreKin\KinBar\reminders.json.
/// Also provides a pure 6x7 month grid helper respecting locale week start.
/// </summary>
public sealed class CalendarReminderService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _lock = new();
    private List<CalendarReminder> _items = [];

    public event Action? Changed;
    public event Action<Exception>? PersistenceError;
    public Exception? LastError { get; private set; }

    public CalendarReminderService(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoreKin", "KinBar", "reminders.json")
            : filePath;
        Load();
    }

    public static string ToDateKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Builds a 42-cell (6 rows x 7 columns) calendar grid for the given month starting on <paramref name="firstDayOfWeek"/>.
    /// </summary>
    public static IReadOnlyList<DateOnly> BuildMonthGrid(int year, int month, DayOfWeek firstDayOfWeek)
    {
        var firstOfMonth = new DateOnly(year, month, 1);
        int offset = ((int)firstOfMonth.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        var start = firstOfMonth.AddDays(-offset);
        var grid = new DateOnly[42];
        for (int i = 0; i < 42; i++)
            grid[i] = start.AddDays(i);
        return grid;
    }

    public IReadOnlyList<CalendarReminder> GetForDate(DateOnly date)
    {
        string key = ToDateKey(date);
        lock (_lock)
            return _items.Where(i => string.Equals(i.DateKey, key, StringComparison.Ordinal)).OrderBy(i => i.CreatedUtc).ToList();
    }

    public HashSet<DateOnly> GetDatesWithReminders(int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        var end = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        return GetDatesWithReminders(start, end);
    }

    public HashSet<DateOnly> GetDatesWithReminders(DateOnly start, DateOnly end)
    {
        var result = new HashSet<DateOnly>();
        lock (_lock)
        {
            foreach (var item in _items)
            {
                if (DateOnly.TryParseExact(item.DateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) &&
                    d >= start && d <= end)
                {
                    result.Add(d);
                }
            }
        }
        return result;
    }

    public CalendarReminder? Add(DateOnly date, string text)
    {
        string clean = text?.Trim() ?? string.Empty;
        if (clean.Length == 0) return null;
        if (clean.Length > 200) clean = clean[..200];

        var reminder = new CalendarReminder(Guid.NewGuid().ToString("N"), ToDateKey(date), clean, DateTimeOffset.UtcNow);
        lock (_lock)
        {
            _items.Add(reminder);
            if (!SaveLocked())
            {
                _items.Remove(reminder);
                return null;
            }
        }
        Changed?.Invoke();
        return reminder;
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool removed;
        CalendarReminder[] removedItems;
        int firstIndex;
        lock (_lock)
        {
            removedItems = _items.Where(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (removedItems.Length == 0) return false;
            firstIndex = _items.FindIndex(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            _items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            removed = SaveLocked();
            if (!removed)
                _items.InsertRange(firstIndex, removedItems);
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath);
                _items = JsonSerializer.Deserialize<List<CalendarReminder>>(json, JsonOptions) ?? [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                _items = [];
                ReportPersistenceError(ex);
            }
        }
    }

    private bool SaveLocked()
    {
        string? tmp = null;
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            tmp = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, JsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
            LastError = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            if (tmp is not null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            ReportPersistenceError(ex);
            return false;
        }
    }

    private void ReportPersistenceError(Exception error)
    {
        LastError = error;
        Debug.WriteLine($"Calendar reminder persistence failed: {error.Message}");
        PersistenceError?.Invoke(error);
    }
}
