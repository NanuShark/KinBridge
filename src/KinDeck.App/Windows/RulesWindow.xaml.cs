using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KinDeck.App.Models;
using KinDeck.App.Services;

namespace KinDeck.App.Windows;

public partial class RulesWindow : Window
{
    private sealed record RuleRowVm(string Id, string Name, bool Enabled, string Summary);

    private readonly KinDeckConfig _config;
    private readonly AutoSortRulesService _rulesService;
    private readonly Action _save;
    private readonly Func<FenceConfig> _ensureDefaultFence;

    public RulesWindow(
        KinDeckConfig config,
        AutoSortRulesService rulesService,
        Action save,
        Func<FenceConfig> ensureDefaultFence)
    {
        InitializeComponent();
        _config = config;
        _rulesService = rulesService;
        _save = save;
        _ensureDefaultFence = ensureDefaultFence;

        RefreshTargetFences();
        RefreshRulesList();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        _ = DesktopLayerHelper.ApplyGlassChrome(hwnd, 0x22101B2Bu);
    }

    public void RefreshAll()
    {
        RefreshTargetFences();
        RefreshRulesList();
    }

    public void RefreshTargetFences()
    {
        var previous = TargetFenceCombo.SelectedValue as string;
        TargetFenceCombo.ItemsSource = _config.Fences.ToList();
        if (!string.IsNullOrEmpty(previous) && _config.Fences.Any(f => f.Id == previous))
            TargetFenceCombo.SelectedValue = previous;
        else if (_config.Fences.Count > 0)
            TargetFenceCombo.SelectedIndex = 0;
    }

    private void RefreshRulesList()
    {
        var rows = _config.SortRules.Select(r =>
        {
            string targetTitle = _config.Fences.FirstOrDefault(f => f.Id == r.TargetFenceId)?.Title ?? "(deleted fence)";
            var matchParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(r.Extensions)) matchParts.Add(r.Extensions.Trim());
            if (!string.IsNullOrWhiteSpace(r.NameContains)) matchParts.Add($"\"{r.NameContains.Trim()}\"");
            string matcher = matchParts.Count > 0 ? string.Join(" & ", matchParts) : "(no filter)";
            string action = r.MoveIntoPortal ? " [Move]" : string.Empty;
            return new RuleRowVm(r.Id, r.Name, r.Enabled, $"{r.SourceFolder}  •  {matcher}  →  {targetTitle}{action}");
        }).ToList();

        RulesList.ItemsSource = rows;
        EmptyRulesHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void OnRuleEnabledToggle(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: string id } cb)
        {
            var rule = _config.SortRules.FirstOrDefault(r => r.Id == id);
            if (rule is not null)
            {
                rule.Enabled = cb.IsChecked == true;
                _save();
                _rulesService.ReloadWatchers();
                StatusText.Text = rule.Enabled ? $"Enabled \"{rule.Name}\"" : $"Paused \"{rule.Name}\"";
            }
        }
    }

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _config.SortRules.RemoveAll(r => r.Id == id);
            _save();
            _rulesService.ReloadWatchers();
            RefreshRulesList();
            StatusText.Text = "Rule deleted";
        }
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e)
    {
        string exts = (ExtensionsBox.Text ?? string.Empty).Trim();
        string contains = (NameContainsBox.Text ?? string.Empty).Trim();
        if (exts.Length == 0 && contains.Length == 0)
        {
            StatusText.Text = "Enter at least an extension or filename filter.";
            return;
        }

        string? targetId = TargetFenceCombo.SelectedValue as string;
        if (string.IsNullOrWhiteSpace(targetId))
        {
            var created = _ensureDefaultFence();
            RefreshTargetFences();
            targetId = created.Id;
        }

        string source = (SourceCombo.SelectedItem as ComboBoxItem)?.Content as string ?? "Desktop";
        string name = (RuleNameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = exts.Length > 0 ? exts : contains;

        _config.SortRules.Add(new FenceSortRule
        {
            Name = name,
            Enabled = true,
            SourceFolder = source,
            Extensions = exts,
            NameContains = contains,
            TargetFenceId = targetId,
            MoveIntoPortal = MovePortalCheck.IsChecked == true
        });

        RuleNameBox.Clear();
        ExtensionsBox.Clear();
        NameContainsBox.Clear();
        MovePortalCheck.IsChecked = false;

        _save();
        _rulesService.ReloadWatchers();
        RefreshRulesList();
        StatusText.Text = $"Added \"{name}\"";
    }

    private void OnAddPresetsClick(object sender, RoutedEventArgs e)
    {
        string targetId = _config.Fences.FirstOrDefault()?.Id ?? _ensureDefaultFence().Id;
        RefreshTargetFences();

        var presets = new[]
        {
            new FenceSortRule
            {
                Name = "Images",
                SourceFolder = "Downloads",
                Extensions = ".png,.jpg,.jpeg,.webp,.gif,.svg",
                TargetFenceId = targetId
            },
            new FenceSortRule
            {
                Name = "Documents",
                SourceFolder = "Downloads",
                Extensions = ".pdf,.docx,.xlsx,.pptx,.txt,.md",
                TargetFenceId = targetId
            },
            new FenceSortRule
            {
                Name = "Archives & Installers",
                SourceFolder = "Downloads",
                Extensions = ".zip,.7z,.rar,.exe,.msi",
                TargetFenceId = targetId
            }
        };

        int added = 0;
        foreach (var preset in presets)
        {
            if (_config.SortRules.Any(r => string.Equals(r.Name, preset.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            _config.SortRules.Add(preset);
            added++;
        }

        if (added > 0)
        {
            _save();
            _rulesService.ReloadWatchers();
            RefreshRulesList();
            StatusText.Text = $"Added {added} starter rule(s)";
        }
        else
        {
            StatusText.Text = "Starter presets already exist";
        }
    }

    private void OnRunNowClick(object sender, RoutedEventArgs e)
    {
        int routed = _rulesService.ApplyAllRulesNow();
        StatusText.Text = routed > 0 ? $"Routed {routed} item(s)" : "No new matching files";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
