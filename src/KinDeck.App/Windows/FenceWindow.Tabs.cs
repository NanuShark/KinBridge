using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KinDeck.App.Models;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Windows;

public partial class FenceWindow
{
    private FenceTabConfig? ActiveTab
    {
        get
        {
            if (Config.Tabs.Count == 0) return null;
            int idx = Math.Clamp(Config.ActiveTabIndex, 0, Config.Tabs.Count - 1);
            Config.ActiveTabIndex = idx;
            return Config.Tabs[idx];
        }
    }

    private string? ActivePortalFolderPath
    {
        get => ActiveTab is { } t ? t.PortalFolderPath : Config.PortalFolderPath;
        set
        {
            if (ActiveTab is { } t) t.PortalFolderPath = value;
            else Config.PortalFolderPath = value;
        }
    }

    private List<FenceItemEntry> ActiveItems => ActiveTab is { } t ? t.Items : Config.Items;

    private void EnsureTabsInitialized()
    {
        if (Config.Tabs.Count > 0) return;
        Config.Tabs.Add(new FenceTabConfig
        {
            Title = Config.Title,
            PortalFolderPath = Config.PortalFolderPath,
            Items = Config.Items.ToList()
        });
        Config.PortalFolderPath = null;
        Config.Items.Clear();
        Config.ActiveTabIndex = 0;
    }

    private void CollapseSingleTabIfNeeded()
    {
        if (Config.Tabs.Count != 1) return;
        var only = Config.Tabs[0];
        Config.PortalFolderPath = only.PortalFolderPath;
        Config.Items = only.Items.ToList();
        Config.Tabs.Clear();
        Config.ActiveTabIndex = 0;
    }

    private void RefreshTabs()
    {
        if (Config.Tabs.Count <= 1)
        {
            TabsList.ItemsSource = null;
            return;
        }
        int active = Math.Clamp(Config.ActiveTabIndex, 0, Config.Tabs.Count - 1);
        Config.ActiveTabIndex = active;
        Cards.Selected = active;
        Cards.Refresh();
        TabsList.ItemsSource = Config.Tabs
            .Select((t, i) =>
            {
                bool isPortal = !string.IsNullOrWhiteSpace(t.PortalFolderPath);
                string count = isPortal ? "·" : t.Items.Count.ToString();
                return new FenceTabVm(t.Id, t.Title, i == active, isPortal, isPortal ? Visibility.Visible : Visibility.Collapsed, UseCards, count);
            })
            .ToList();
    }

    private void SelectTab(int index)
    {
        if (Config.Tabs.Count == 0) return;
        var previous = Config.ActiveTabIndex;
        Config.ActiveTabIndex = Math.Clamp(index, 0, Config.Tabs.Count - 1);
        if (UseCards && previous != Config.ActiveTabIndex) Shuffle(previous < index ? 1 : -1);
        AttachPortalWatcher();
        ApplyRollUpState();
        RefreshItems();
        _save();
    }

    private void AddNewTab(string? portalFolderPath = null)
    {
        EnsureTabsInitialized();
        var tab = new FenceTabConfig
        {
            Title = string.IsNullOrWhiteSpace(portalFolderPath)
                ? $"Tab {Config.Tabs.Count + 1}"
                : Path.GetFileName(portalFolderPath),
            PortalFolderPath = portalFolderPath
        };
        Config.Tabs.Add(tab);
        SelectTab(Config.Tabs.Count - 1);
    }

    public void AbsorbFenceAsTabs(FenceConfig other)
    {
        EnsureTabsInitialized();
        int firstNew = Config.Tabs.Count;
        if (other.Tabs.Count > 0)
        {
            foreach (var t in other.Tabs)
            {
                Config.Tabs.Add(new FenceTabConfig
                {
                    Title = t.Title,
                    PortalFolderPath = t.PortalFolderPath,
                    Items = t.Items.ToList()
                });
            }
        }
        else
        {
            Config.Tabs.Add(new FenceTabConfig
            {
                Title = other.Title,
                PortalFolderPath = other.PortalFolderPath,
                Items = other.Items.ToList()
            });
        }
        SelectTab(firstNew);
    }

    private void DetachTab(FenceTabConfig tab)
    {
        if (!Config.Tabs.Remove(tab)) return;
        CollapseSingleTabIfNeeded();
        AttachPortalWatcher();
        ApplyRollUpState();
        RefreshItems();
        _save();
        _detachTab?.Invoke(this, tab);
    }

    private void CloseTab(FenceTabConfig tab)
    {
        int count = string.IsNullOrWhiteSpace(tab.PortalFolderPath) ? tab.Items.Count : 0;
        if (count > 0 && MessageBox.Show(
            this,
            $"Close tab \"{tab.Title}\" ({count} shortcut(s))?\n\nNo files or folders on disk will be deleted.",
            "Close Tab",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(tab.PortalFolderPath))
        {
            bool anyFailed = false;
            foreach (var item in tab.Items.ToList())
            {
                if (RestoreManagedItemToDesktop(item.TargetPath))
                    tab.Items.Remove(item);
                else
                    anyFailed = true;
            }
            CleanupEmptyManagedFolder();
            if (anyFailed)
            {
                RefreshItems();
                _save();
                MessageBox.Show(
                    this,
                    "One or more files in this tab could not be moved back to the Desktop because they are open or in use.",
                    "KinDeck",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
        }

        Config.Tabs.Remove(tab);
        CollapseSingleTabIfNeeded();
        AttachPortalWatcher();
        ApplyRollUpState();
        RefreshItems();
        _save();
    }

    private void OnAddTabClick(object sender, RoutedEventArgs e) => AddNewTab();

    private void OnInlineTabCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FenceTabVm vm })
        {
            var tab = Config.Tabs.FirstOrDefault(t => t.Id == vm.Id);
            if (tab is not null) CloseTab(tab);
        }
        e.Handled = true;
    }

    private void OnTabPillMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FenceTabVm vm })
        {
            int idx = Config.Tabs.FindIndex(t => t.Id == vm.Id);
            if (idx >= 0) SelectTab(idx);
            e.Handled = true;
        }
    }

    private FenceTabConfig? ResolveTabFromMenu(object sender)
    {
        if (sender is MenuItem { Parent: ContextMenu menu } &&
            (menu.PlacementTarget as FrameworkElement)?.Tag is FenceTabVm vm)
        {
            return Config.Tabs.FirstOrDefault(t => t.Id == vm.Id);
        }
        return ActiveTab;
    }

    private void OnTabRenameClick(object sender, RoutedEventArgs e)
    {
        var tab = ResolveTabFromMenu(sender);
        if (tab is null) return;
        _renamingTab = tab;
        BeginRename();
    }

    private void OnTabLinkPortalClick(object sender, RoutedEventArgs e)
    {
        var tab = ResolveTabFromMenu(sender);
        if (tab is null) return;
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = $"Choose a folder portal for tab \"{tab.Title}\""
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
        {
            tab.PortalFolderPath = dlg.SelectedPath;
            AttachPortalWatcher();
            ApplyRollUpState();
            RefreshItems();
            _save();
        }
    }

    private void OnTabDetachClick(object sender, RoutedEventArgs e)
    {
        var tab = ResolveTabFromMenu(sender);
        if (tab is not null) DetachTab(tab);
    }

    private void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        var tab = ResolveTabFromMenu(sender);
        if (tab is not null) CloseTab(tab);
    }

    public bool AddShortcutItem(string label, string targetPath, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return false;
        var list = ActiveItems;
        if (list.Any(i => string.Equals(i.TargetPath, targetPath, StringComparison.OrdinalIgnoreCase)))
            return false;

        string safeLabel = string.IsNullOrWhiteSpace(label)
            ? Path.GetFileNameWithoutExtension(targetPath)
            : label.Trim();
        if (string.IsNullOrWhiteSpace(safeLabel)) safeLabel = Path.GetFileName(targetPath);

        list.Add(new FenceItemEntry
        {
            Label = safeLabel,
            TargetPath = targetPath,
            Arguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments
        });
        RefreshItems();
        return true;
    }

    public bool RouteFile(string filePath, string? targetTabTitle, bool moveIntoPortal)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        FenceTabConfig? tab = null;
        if (!string.IsNullOrWhiteSpace(targetTabTitle) && Config.Tabs.Count > 0)
            tab = Config.Tabs.FirstOrDefault(t => string.Equals(t.Title, targetTabTitle, StringComparison.OrdinalIgnoreCase));
        tab ??= ActiveTab;

        string? portalDir = tab is not null ? tab.PortalFolderPath : Config.PortalFolderPath;
        if (moveIntoPortal && !string.IsNullOrWhiteSpace(portalDir) && Directory.Exists(portalDir))
        {
            try
            {
                string srcDir = Path.GetDirectoryName(filePath) ?? string.Empty;
                if (string.Equals(srcDir, portalDir, StringComparison.OrdinalIgnoreCase))
                    return false;

                string dest = GetUniqueDestinationPath(portalDir, Path.GetFileName(filePath));
                File.Move(filePath, dest);
                Services.DesktopShellHelper.NotifyFileMoved(filePath, dest, isDirectory: false);
                return true;
            }
            catch
            {
                return false;
            }
        }

        var list = tab is not null ? tab.Items : Config.Items;
        if (list.Any(i => string.Equals(i.TargetPath, filePath, StringComparison.OrdinalIgnoreCase)))
            return false;

        string label = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(filePath);
        list.Add(new FenceItemEntry { Label = label, TargetPath = filePath });
        RefreshItems();
        return true;
    }

    private static string GetUniqueDestinationPath(string dir, string fileName)
    {
        string candidate = Path.Combine(dir, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }
}
