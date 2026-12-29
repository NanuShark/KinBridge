using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KinDeck.App.Models;
using KinDeck.App.Services;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Windows;

public partial class FenceWindow : Window
{
    private const double RolledUpHeight = 38;

    private sealed record FenceTileVm(
        string Id,
        string Label,
        string TargetPath,
        string? Arguments,
        BitmapSource? Icon,
        string Monogram,
        Visibility IconVisibility,
        Visibility MonogramVisibility,
        Visibility RemoveVisibility,
        bool IsPortalItem);

    public FenceConfig Config { get; }

    private readonly Func<bool> _snapToGrid;
    private readonly Func<int> _gridSize;
    private readonly Action _save;
    private readonly Action _createFence;
    private readonly Action<FenceWindow> _deleteFence;
    private readonly DispatcherTimer _portalDebounce;
    private FileSystemWatcher? _portalWatcher;
    private IntPtr _hwnd;
    private uint _currentTint = 0x08101B2Bu;
    private bool _allowClose;

    public FenceWindow(
        FenceConfig config,
        Func<bool> snapToGrid,
        Func<int> gridSize,
        Action save,
        Action createFence,
        Action<FenceWindow> deleteFence)
    {
        InitializeComponent();
        Config = config;
        _snapToGrid = snapToGrid;
        _gridSize = gridSize;
        _save = save;
        _createFence = createFence;
        _deleteFence = deleteFence;

        _portalDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _portalDebounce.Tick += (_, _) =>
        {
            _portalDebounce.Stop();
            RefreshItems();
        };

        Left = config.Left;
        Top = config.Top;
        Width = Math.Max(200, config.Width);
        Height = config.IsRolledUp ? RolledUpHeight : Math.Max(120, config.Height);

        ApplyAccentBrush();
        TitleText.Text = config.Title;
        Title = config.Title;

        AttachPortalWatcher();
        ApplyRollUpState();
        RefreshItems();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        bool glass = DesktopLayerHelper.ApplyGlassChrome(_hwnd, _currentTint);
        FenceFrame.SetResourceReference(
            Border.BackgroundProperty,
            glass ? "Kin.SurfaceElevatedBrush" : "Kin.SurfaceFallbackBrush");
        DesktopLayerHelper.AttachDesktopBottomHook(_hwnd);
    }

    public void UpdateGlassTint(uint tintAbgr)
    {
        _currentTint = tintAbgr;
        if (_hwnd != IntPtr.Zero)
            DesktopLayerHelper.UpdateGlassTint(_hwnd, tintAbgr);
    }

    public void ForceClose()
    {
        _allowClose = true;
        DisposeWatcher();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        DisposeWatcher();
        base.OnClosing(e);
    }

    public void ApplyRollUpState()
    {
        LockBadge.Visibility = Config.IsLocked ? Visibility.Visible : Visibility.Collapsed;
        bool isPortal = !string.IsNullOrWhiteSpace(Config.PortalFolderPath);
        PortalBadge.Visibility = isPortal ? Visibility.Visible : Visibility.Collapsed;
        AddItemBtn.ToolTip = isPortal ? "Open portal folder" : "Add file or app";

        if (Config.IsRolledUp)
        {
            BodyHost.Visibility = Visibility.Collapsed;
            ResizeThumb.Visibility = Visibility.Collapsed;
            Height = RolledUpHeight;
            RollUpGlyph.Text = "\u2304";
        }
        else
        {
            BodyHost.Visibility = Visibility.Visible;
            ResizeThumb.Visibility = Config.IsLocked ? Visibility.Collapsed : Visibility.Visible;
            Height = Math.Max(120, Config.Height);
            RollUpGlyph.Text = "\u2303";
        }
    }

    public void RefreshItems()
    {
        var tiles = new List<FenceTileVm>();
        bool isPortal = !string.IsNullOrWhiteSpace(Config.PortalFolderPath);

        if (isPortal && Directory.Exists(Config.PortalFolderPath))
        {
            try
            {
                var entries = Directory.EnumerateFileSystemEntries(Config.PortalFolderPath!)
                    .Where(p =>
                    {
                        string name = Path.GetFileName(p);
                        return !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(p => !Directory.Exists(p))
                    .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .Take(120);

                foreach (string entry in entries)
                {
                    string label = Directory.Exists(entry)
                        ? Path.GetFileName(entry)
                        : Path.GetFileNameWithoutExtension(entry);
                    if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(entry);
                    tiles.Add(CreateTileVm(entry, label, entry, null, isPortalItem: true));
                }
            }
            catch { }
        }
        else
        {
            foreach (var item in Config.Items)
            {
                string label = string.IsNullOrWhiteSpace(item.Label)
                    ? Path.GetFileNameWithoutExtension(item.TargetPath)
                    : item.Label;
                tiles.Add(CreateTileVm(item.Id, label, item.TargetPath, item.Arguments, isPortalItem: false));
            }
        }

        ItemsList.ItemsSource = tiles;
        CountText.Text = tiles.Count.ToString();
        EmptyHint.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = isPortal ? "Portal folder is empty" : "Drop files, folders, or apps here";
    }

    private static FenceTileVm CreateTileVm(string id, string label, string targetPath, string? args, bool isPortalItem)
    {
        var icon = DesktopLayerHelper.ExtractIcon(targetPath);
        string mono = string.IsNullOrWhiteSpace(label) ? "?" : label.Trim()[..1].ToUpperInvariant();
        return new FenceTileVm(
            Id: id,
            Label: label,
            TargetPath: targetPath,
            Arguments: args,
            Icon: icon,
            Monogram: mono,
            IconVisibility: icon is not null ? Visibility.Visible : Visibility.Collapsed,
            MonogramVisibility: icon is null ? Visibility.Visible : Visibility.Collapsed,
            RemoveVisibility: isPortalItem ? Visibility.Collapsed : Visibility.Visible,
            IsPortalItem: isPortalItem);
    }

    private void ApplyAccentBrush()
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(Config.AccentHex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            AccentBar.Background = brush;
        }
        catch { }
    }

    private void AttachPortalWatcher()
    {
        DisposeWatcher();
        if (string.IsNullOrWhiteSpace(Config.PortalFolderPath) || !Directory.Exists(Config.PortalFolderPath))
            return;

        try
        {
            _portalWatcher = new FileSystemWatcher(Config.PortalFolderPath!)
            {
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler handler = (_, _) => Dispatcher.InvokeAsync(() =>
            {
                _portalDebounce.Stop();
                _portalDebounce.Start();
            });
            RenamedEventHandler renamed = (_, _) => Dispatcher.InvokeAsync(() =>
            {
                _portalDebounce.Stop();
                _portalDebounce.Start();
            });
            _portalWatcher.Created += handler;
            _portalWatcher.Deleted += handler;
            _portalWatcher.Renamed += renamed;
        }
        catch
        {
            DisposeWatcher();
        }
    }

    private void DisposeWatcher()
    {
        if (_portalWatcher is null) return;
        try
        {
            _portalWatcher.EnableRaisingEvents = false;
            _portalWatcher.Dispose();
        }
        catch { }
        _portalWatcher = null;
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            BeginRename();
            return;
        }
        if (Config.IsLocked) return;

        try
        {
            DragMove();
            if (_snapToGrid())
            {
                int g = Math.Max(4, _gridSize());
                Left = Math.Round(Left / g) * g;
                Top = Math.Round(Top / g) * g;
            }
            Config.Left = Left;
            Config.Top = Top;
            _save();
            DesktopLayerHelper.SendToDesktopBottom(_hwnd);
        }
        catch { }
    }

    private void OnHeaderMouseRightButtonUp(object sender, MouseButtonEventArgs e) => OpenFenceMenu();

    private void OnMenuBtnClick(object sender, RoutedEventArgs e) => OpenFenceMenu();

    private void OpenFenceMenu()
    {
        var menu = new ContextMenu();
        AddMenuItem(menu, "Rename Fence", BeginRename);
        AddMenuItem(menu, Config.IsRolledUp ? "Expand Fence" : "Roll Up Fence", ToggleRollUp);
        AddMenuItem(menu, Config.IsLocked ? "Unlock Fence" : "Lock Fence", () =>
        {
            Config.IsLocked = !Config.IsLocked;
            ApplyRollUpState();
            _save();
        });
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Link Folder Portal…", ChoosePortalFolder);
        if (!string.IsNullOrWhiteSpace(Config.PortalFolderPath))
        {
            AddMenuItem(menu, "Unlink Folder Portal", () =>
            {
                Config.PortalFolderPath = null;
                AttachPortalWatcher();
                ApplyRollUpState();
                RefreshItems();
                _save();
            });
        }
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "New Fence", _createFence);
        AddMenuItem(menu, "Delete Fence", () => _deleteFence(this));
        menu.IsOpen = true;
    }

    private static void AddMenuItem(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void BeginRename()
    {
        TitleEditBox.Text = Config.Title;
        TitleText.Visibility = Visibility.Collapsed;
        TitleEditBox.Visibility = Visibility.Visible;
        TitleEditBox.SelectAll();
        TitleEditBox.Focus();
    }

    private void CommitRename()
    {
        if (TitleEditBox.Visibility != Visibility.Visible) return;
        string trimmed = (TitleEditBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            Config.Title = trimmed;
            TitleText.Text = trimmed;
            Title = trimmed;
            _save();
        }
        TitleEditBox.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
    }

    private void OnTitleEditKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitRename();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TitleEditBox.Visibility = Visibility.Collapsed;
            TitleText.Visibility = Visibility.Visible;
        }
    }

    private void OnTitleEditLostFocus(object sender, RoutedEventArgs e) => CommitRename();

    private void OnRollUpClick(object sender, RoutedEventArgs e) => ToggleRollUp();

    private void ToggleRollUp()
    {
        if (!Config.IsRolledUp)
            Config.Height = Math.Max(120, Height);
        Config.IsRolledUp = !Config.IsRolledUp;
        ApplyRollUpState();
        _save();
    }

    private void OnAddItemClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Config.PortalFolderPath))
        {
            DesktopLayerHelper.LaunchTarget(Config.PortalFolderPath!);
            return;
        }

        using var dlg = new WinForms.OpenFileDialog
        {
            Title = $"Add item to {Config.Title}",
            Filter = "All files (*.*)|*.*|Programs & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk"
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            AddPath(dlg.FileName);
            RefreshItems();
            _save();
        }
    }

    private void ChoosePortalFolder()
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Choose a folder to mirror inside this fence"
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
        {
            Config.PortalFolderPath = dlg.SelectedPath;
            AttachPortalWatcher();
            ApplyRollUpState();
            RefreshItems();
            _save();
        }
    }

    private void OnBodyDragOver(object sender, DragEventArgs e)
    {
        if (!Config.IsLocked && string.IsNullOrWhiteSpace(Config.PortalFolderPath) && e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Link;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnBodyDrop(object sender, DragEventArgs e)
    {
        if (Config.IsLocked || !string.IsNullOrWhiteSpace(Config.PortalFolderPath)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        bool changed = false;
        foreach (string path in paths)
        {
            if (AddPath(path)) changed = true;
        }
        if (changed)
        {
            RefreshItems();
            _save();
        }
    }

    private bool AddPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Config.Items.Any(i => string.Equals(i.TargetPath, path, StringComparison.OrdinalIgnoreCase)))
            return false;

        string label = Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(path);

        Config.Items.Add(new FenceItemEntry
        {
            Label = label,
            TargetPath = path
        });
        return true;
    }

    private void OnTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { Tag: FenceTileVm vm })
        {
            DesktopLayerHelper.LaunchTarget(vm.TargetPath, vm.Arguments);
            e.Handled = true;
        }
    }

    private void OnTileOpenClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FenceTileVm vm } })
            DesktopLayerHelper.LaunchTarget(vm.TargetPath, vm.Arguments);
    }

    private void OnTileRunAdminClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FenceTileVm vm } })
            DesktopLayerHelper.LaunchTarget(vm.TargetPath, vm.Arguments, asAdmin: true);
    }

    private void OnTileRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FenceTileVm vm } })
            DesktopLayerHelper.RevealInExplorer(vm.TargetPath);
    }

    private void OnTileRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FenceTileVm vm } } && !vm.IsPortalItem)
        {
            Config.Items.RemoveAll(i => i.Id == vm.Id);
            RefreshItems();
            _save();
        }
    }

    private void OnResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (Config.IsLocked || Config.IsRolledUp) return;
        Width = Math.Max(200, Width + e.HorizontalChange);
        Height = Math.Max(120, Height + e.VerticalChange);
    }

    private void OnResizeDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (Config.IsLocked || Config.IsRolledUp) return;
        if (_snapToGrid())
        {
            int g = Math.Max(4, _gridSize());
            Width = Math.Max(200, Math.Round(Width / g) * g);
            Height = Math.Max(120, Math.Round(Height / g) * g);
        }
        Config.Width = Width;
        Config.Height = Height;
        _save();
        DesktopLayerHelper.SendToDesktopBottom(_hwnd);
    }
}
