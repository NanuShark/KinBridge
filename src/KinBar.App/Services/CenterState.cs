using System.Windows.Threading;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Services;

public sealed record BarAlert(string Source, string Text, DateTimeOffset Created);
public sealed class CenterState(KinBarConfig config) : IDisposable
{
    private readonly UsageForecast _forecast = new();
    public string Estimate { get; private set; } = "";
    private readonly AiActivityReader _activity = new();
    public AiTool[] Tools { get; private set; } = [];
    private HashSet<string> _recent = [];
    private readonly Dictionary<string, DateTime> _lastForeground = [];
    public AiTool[] ActiveTools => Tools.Where(tool => _recent.Contains(tool.Name) ||
        Activity.Any(item => item.Provider == tool.Name && item.Last > DateTimeOffset.Now.AddMinutes(-Config.AiIdleMinutes)) ||
        (tool.Name == "Codex" && Usage?.Recorded > DateTimeOffset.Now.AddMinutes(-Config.AiIdleMinutes)) ||
        _lastForeground.GetValueOrDefault(tool.Name) > DateTime.UtcNow.AddMinutes(-Config.AiIdleMinutes)).ToArray();
    private DateTime _scanAfter;
    private DateTime _quotaAfter;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, QuotaReport> _reports = [];
    private bool _checking;

    public QuotaReport Report(string provider)
    {
        if (provider == "Codex")
        {
            var windows = new[] { Usage?.Primary, Usage?.Secondary }.OfType<UsageWindow>()
                .Select(w => new ProviderLimit(w.Label, w.Remaining, w.Reset)).ToArray();
            return new(windows.Length == 0 ? "Waiting for local limits" : "", windows);
        }
        return _reports.GetValueOrDefault(provider) ?? new(_checking ? "Checking..." : "Limits unavailable", []);
    }

    public async void RefreshQuotas(bool force = false)
    {
        if (_disposed || _checking || !config.IsWidgetEnabled("ai") || (!force && DateTime.UtcNow < _quotaAfter)) return;
        var names = Tools.Select(x => x.Name).Where(x => x is "Antigravity" or "GitHub Copilot" or "Claude Code").ToArray();
        if (names.Length == 0) return;
        _checking = true;
        _quotaAfter = DateTime.UtcNow.AddMinutes(5);
        var token = _shutdown.Token;
        try
        {
            await Task.WhenAll(names.Select(async name =>
            {
                var report = await Task.Run(() => ProviderQuotas.ReadAsync(name, token));
                if (_disposed || !config.IsWidgetEnabled("ai")) return;
                _reports[name] = report;
                CheckLimits();
                Changed?.Invoke();
            }));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Quota refresh failed: {ex.Message}"); }
        finally { _checking = false; }
    }
    public AiActivity[] Activity { get; private set; } = [];
    private readonly CodexUsageReader _reader = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _reading;
    private bool _disposed;
    private DateTimeOffset? _focusEnd;
    private TimeSpan? _focusPausedRemaining;
    public int FocusMinutes { get; private set; } = 25;
    private readonly List<BarAlert> _alerts = [];
    private readonly HashSet<string> _warnings = [];
    private readonly WindowsNotificationService _windowsNotifications = new();
    public IReadOnlyList<BarAlert> Alerts => _alerts;
    public IReadOnlyList<WindowsNotificationItem> WindowsNotifications => _windowsNotifications.Items;
    public WindowsNotificationAccessState WindowsAccessState => _windowsNotifications.AccessState;
    public int Unread { get; private set; }
    public event Action? AlertsChanged;
    public event Action<BarAlert>? PreviewAlert;

    public void SetWindowsNotificationsEnabled(bool enabled)
    {
        config.ShowWindowsNotifications = enabled;
        _windowsNotifications.Changed -= OnWindowsNotificationsChanged;
        _windowsNotifications.Changed += OnWindowsNotificationsChanged;
        _windowsNotifications.SetEnabled(enabled);
        AlertsChanged?.Invoke();
    }

    internal void SetWindowsSnapshotForTesting(IEnumerable<WindowsNotificationItem> items, WindowsNotificationAccessState state) =>
        _windowsNotifications.ApplySnapshotForTesting(items, state);

    public void DismissWindowsNotification(string id) => _windowsNotifications.Dismiss(id);

    public Task RefreshWindowsNotificationsAsync() => _windowsNotifications.RefreshAsync();

    public void Notify(string source, string text)
    {
        var alert = new BarAlert(source, text, DateTimeOffset.Now);
        _alerts.Insert(0, alert);
        if (_alerts.Count > 50) _alerts.RemoveAt(50);
        Unread = Math.Min(Unread + 1, _alerts.Count);
        AlertsChanged?.Invoke();
        if (!config.QuietAlerts) PreviewAlert?.Invoke(alert);
    }

    public void CheckWarning(string source, bool active, string text)
    {
        if (!active) _warnings.Remove(source);
        else if (_warnings.Add(source)) Notify(source, text);
    }

    public void MarkRead()
    {
        if (Unread == 0) return;
        Unread = 0;
        AlertsChanged?.Invoke();
    }

    public void Dismiss(BarAlert? item)
    {
        if (item == null) _alerts.Clear();
        else _alerts.Remove(item);
        Unread = Math.Min(Unread, _alerts.Count);
        AlertsChanged?.Invoke();
    }

    private void CheckLimits()
    {
        foreach (var tool in ActiveTools)
        {
            var remaining = Report(tool.Name).Limits.Where(x => x.Current).Min(x => (double?)x.Remaining);
            if (remaining.HasValue) CheckWarning(tool.Name, remaining <= config.CodexWarningPercent,
                $"{remaining:0.#}% of the lowest allowance remains");
        }
    }

    public static bool IsStickyNotes(string target) =>
        target.Contains("Microsoft.MicrosoftStickyNotes_", StringComparison.OrdinalIgnoreCase)
        || System.IO.Path.GetFileName(target).Equals("Sticky Notes.lnk", StringComparison.OrdinalIgnoreCase);

    public KinBarConfig Config => config;
    public CodexUsage? Usage { get; private set; }
    public event Action? Changed;
    public bool IsFocusRunning => _focusEnd.HasValue && _focusEnd.Value > DateTimeOffset.Now;
    public bool IsFocusPaused => !_focusEnd.HasValue && _focusPausedRemaining.HasValue;
    public bool IsFocusComplete => _focusEnd.HasValue && _focusEnd.Value <= DateTimeOffset.Now;
    public TimeSpan FocusDisplayRemaining => _focusEnd is { } end
        ? (end <= DateTimeOffset.Now ? TimeSpan.Zero : end - DateTimeOffset.Now)
        : (_focusPausedRemaining ?? TimeSpan.FromMinutes(FocusMinutes));

    public string? Focus => _focusEnd is { } end
        ? end <= DateTimeOffset.Now ? "Focus complete" : $"Focus {Math.Ceiling((end - DateTimeOffset.Now).TotalMinutes)}m"
        : _focusPausedRemaining is { } rem
            ? $"Focus {Math.Ceiling(rem.TotalMinutes)}m (Paused)"
            : null;

    public void SetFocusMinutes(int minutes)
    {
        FocusMinutes = Math.Clamp(minutes, 1, 180);
        _warnings.Remove("Focus");
        _focusEnd = null;
        _focusPausedRemaining = null;
        Changed?.Invoke();
    }

    public void StartOrTogglePauseFocus()
    {
        _warnings.Remove("Focus");
        if (IsFocusComplete)
        {
            _focusEnd = null;
            _focusPausedRemaining = null;
        }
        else if (IsFocusRunning)
        {
            _focusPausedRemaining = _focusEnd!.Value - DateTimeOffset.Now;
            if (_focusPausedRemaining < TimeSpan.Zero) _focusPausedRemaining = TimeSpan.Zero;
            _focusEnd = null;
        }
        else if (IsFocusPaused)
        {
            _focusEnd = DateTimeOffset.Now + _focusPausedRemaining!.Value;
            _focusPausedRemaining = null;
        }
        else
        {
            _focusEnd = DateTimeOffset.Now.AddMinutes(FocusMinutes);
        }
        Changed?.Invoke();
    }

    public void ResetFocus()
    {
        _warnings.Remove("Focus");
        _focusEnd = null;
        _focusPausedRemaining = null;
        Changed?.Invoke();
    }

    public void ToggleFocus()
    {
        _warnings.Remove("Focus");
        _focusPausedRemaining = null;
        _focusEnd = _focusEnd.HasValue ? null : DateTimeOffset.Now.AddMinutes(FocusMinutes);
        Changed?.Invoke();
    }

    public void Start()
    {
        _windowsNotifications.Changed -= OnWindowsNotificationsChanged;
        _windowsNotifications.Changed += OnWindowsNotificationsChanged;
        if (config.ShowWindowsNotifications)
            _windowsNotifications.SetEnabled(true);
        _timer.Tick += Refresh;
        _timer.Start();
        Refresh();
    }

    private void OnWindowsNotificationsChanged()
    {
        if (_disposed) return;
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            disp.InvokeAsync(() =>
            {
                if (!_disposed) AlertsChanged?.Invoke();
            });
        }
        else
        {
            AlertsChanged?.Invoke();
        }
    }

    public async void Refresh(object? sender = null, EventArgs? args = null)
    {
        if (_reading || _disposed) return;
        _reading = true;
        try
        {
            if (config.IsWidgetEnabled("ai"))
            {
                if (DateTime.UtcNow >= _scanAfter)
                {
                    Tools = await Task.Run(AiDetection.Scan);
                    _scanAfter = DateTime.UtcNow.AddMinutes(1);
                    RefreshQuotas();
                }
                if (AiDetection.ForegroundTool() is string name) _lastForeground[name] = DateTime.UtcNow;
                var since = DateTime.UtcNow.AddMinutes(-config.AiIdleMinutes);
                (Usage, Activity, _recent) = await Task.Run(() => (_reader.ReadLatest(), _activity.Read(), AiDetection.RecentSessions(since)));
            }
            else
            {
                (Usage, Activity) = (null, Array.Empty<AiActivity>());
                _scanAfter = _quotaAfter = DateTime.MinValue;
                Tools = [];
                _reports.Clear();
            }
            CheckWarning("Focus", _focusEnd <= DateTimeOffset.Now, "Your focus session is complete");
            CheckLimits();
            Estimate = _forecast.Estimate(Usage, DateTimeOffset.Now);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Center refresh failed: {ex.Message}"); }
        finally { _reading = false; }
        if (!_disposed) Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _windowsNotifications.Changed -= OnWindowsNotificationsChanged;
        _windowsNotifications.Dispose();
        _shutdown.Cancel();
        _timer.Stop();
        _timer.Tick -= Refresh;
    }
}
