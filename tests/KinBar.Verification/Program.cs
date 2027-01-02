using System.IO;
using System.Windows;
using System.Windows.Threading;
using CoreKin.UI.Tokens;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;
using KinBar.Core.Widgets;
using KinDeckAccess = KinBar.App.Services.KinDeckAccess;

namespace KinBar.Verification;

internal static partial class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--kinbar-review")) return VerifyKinBarReview(args.Contains("--render"));
        if (args.Contains("--silk-bench")) return RunSilkBench();
        if (args.Contains("--folio-themes"))
        {
            VerifyFolioThemes();
            return _failed == 0 ? 0 : 1;
        }
        if (args.Contains("--window-probe"))
        {
            var desktop = new Application();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            timer.Tick += (_, _) => desktop.Shutdown();
            timer.Start();
            new Window { Title = "KinBar test A", Width = 240, Height = 120 }.Show();
            return desktop.Run(new Window { Title = "KinBar test B", Width = 240, Height = 120 });
        }
        if (args.Contains("--window-actions")) return VerifyDesktopWindows();
        if (args.FirstOrDefault() == "--app-index") return VerifyLiveIndex(args.Skip(1));
        if (args.Contains("--drawer-refresh")) return VerifyOpenDrawerRefresh();
        if (args.Contains("--tray-window-state")) return VerifyTrayWindowState();
        if (args.Contains("--quotas"))
        {
            foreach (var tool in AiDetection.Scan().Where(t => t.Name is "Antigravity" or "GitHub Copilot"))
            {
                var report = ProviderQuotas.ReadAsync(tool.Name, CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine($"{tool.Name} {report.Status}");
                foreach (var limit in report.Limits)
                    Console.WriteLine(limit.Current ? $"{limit.Label} {limit.Remaining:0.#}% {limit.ResetText}" :
                        $"{limit.Label} expired {limit.Reset:O} - awaiting update");
            }
            return 0;
        }
        if (args.Contains("--usage"))
        {
            Console.WriteLine($"Currency: {LocalExchange.Currency}. Tools: {string.Join(", ", AiDetection.Scan().Select(x => x.Name))}");
            Console.WriteLine("Recent session files: " + string.Join(", ", AiDetection.RecentSessions(DateTime.UtcNow.AddMinutes(-5))));
            var activity = new AiActivityReader().Read();
            foreach (var provider in activity.GroupBy(x => x.Provider))
                Console.WriteLine($"{provider.Key}: {provider.Count()} local session days, {provider.Sum(x => x.Tokens)} tokens");
            var live = new CodexUsageReader().ReadLatest();
            Console.WriteLine($"Recent usage: {string.Join(", ", activity.Where(x => x.Last > DateTimeOffset.Now.AddMinutes(-5)).Select(x => x.Provider).Distinct())}");
            Console.WriteLine($"Codex remaining: {live?.Primary?.Label} {live?.Primary?.Remaining}% / {live?.Secondary?.Label} {live?.Secondary?.Remaining}%");
            return live == null ? 1 : 0;
        }
        if (args.Contains("--pins"))
        {
            var icons = new IconCacheService();
            var update = Task.Run(() => WindowsTaskbarImportService.CheckForChanges(null)).GetAwaiter().GetResult();
            if (update.Pins == null || WindowsTaskbarImportService.CheckForChanges(update.Stamp).Pins != null) return 1;
            using var tracker = new WindowTrackerService(Dispatcher.CurrentDispatcher, icons);
            tracker.UpdatePinnedApps(update.Pins);
            foreach (var pin in update.Pins)
            {
                var item = tracker.CurrentItems.First(x => x.IsPinned && x.LaunchTarget == pin.LaunchTarget);
                Console.WriteLine($"{pin.DisplayName} | icon={item.Icon?.PixelWidth} | windows={item.Windows.Count}");
            }
            foreach (var item in tracker.CurrentItems.Where(x => !x.IsPinned))
                Console.WriteLine($"Unpinned: {Path.GetFileName(item.ExecutablePath)}");
            return 0;
        }
        Console.WriteLine($"=== KinBar v{typeof(KinBar.App.App).Assembly.GetName().Version?.ToString(3)} Automated Core Verification ===");

        void RunSuite(string suiteName, Action suite)
        {
            try { suite(); }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"  [FAIL] Suite {suiteName} threw: {ex.GetType().Name}: {ex.Message}");
            }
        }

        RunSuite(nameof(VerifyDefaults), VerifyDefaults);
        RunSuite(nameof(VerifyPersistenceRoundTrip), VerifyPersistenceRoundTrip);
        RunSuite(nameof(VerifyMonitorClamping), VerifyMonitorClamping);
        RunSuite(nameof(VerifyIslandLayout), VerifyIslandLayout);
        RunSuite(nameof(VerifySetup), VerifySetup);
        RunSuite(nameof(VerifyTemporaryInstall), VerifyTemporaryInstall);
        RunSuite(nameof(VerifyHub), VerifyHub);
        RunSuite(nameof(VerifyThemesAndCornerMatch), VerifyThemesAndCornerMatch);
        RunSuite(nameof(VerifyFolioThemes), VerifyFolioThemes);
        RunSuite(nameof(VerifyWidgetRegistryAndToggles), VerifyWidgetRegistryAndToggles);
        RunSuite(nameof(VerifyWindowsTaskbarImporter), VerifyWindowsTaskbarImporter);
        RunSuite(nameof(VerifyPinGroups), VerifyPinGroups);
        RunSuite(nameof(VerifyAppIndexRefresh), VerifyAppIndexRefresh);
        RunSuite(nameof(VerifyHardwareDetailsService), VerifyHardwareDetailsService);
        RunSuite(nameof(VerifyResourceCard), VerifyResourceCard);
        RunSuite(nameof(VerifyTrayOverflow), VerifyTrayOverflow);
        RunSuite(nameof(VerifyCommandCenter), VerifyCommandCenter);
        RunSuite(nameof(VerifyPerformance), VerifyPerformance);
        RunSuite(nameof(VerifyCreativeUpgrades), VerifyCreativeUpgrades);
        RunSuite(nameof(VerifyCorinOptInBridge), VerifyCorinOptInBridge);
        RunSuite(nameof(VerifyKinBridgeAndKinDeck), VerifyKinBridgeAndKinDeck);
        RunSuite(nameof(VerifyKinDeckShortcuts), VerifyKinDeckShortcuts);
        RunSuite(nameof(VerifyKinDeckShellAndMoves), VerifyKinDeckShellAndMoves);
        RunSuite(nameof(VerifySecurityAndFeatureAdditions), VerifySecurityAndFeatureAdditions);
        RunSuite(nameof(VerifySilkMotion), VerifySilkMotion);
        RunSuite(nameof(VerifyMaterialsAndMedia), VerifyMaterialsAndMedia);
        RunSuite(nameof(VerifyCombinedNotifications), VerifyCombinedNotifications);
        RunSuite(nameof(VerifyClockAndCalendar), VerifyClockAndCalendar);
        RunSuite(nameof(VerifyStatusPills), VerifyStatusPills);

        Console.WriteLine($"--- Result: {_passed} passed, {_failed} failed ---");
        return _failed == 0 ? 0 : 1;
    }

    private static int VerifyTrayWindowState()
    {
        // Exercise the process fallback on our own window only, without touching the user's apps.
        var window = new Window { Title = "KinBar tray verification", Opacity = 0,
            Width = 360, Height = 220, WindowState = WindowState.Maximized };
        try
        {
            window.Show();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var item = new TrayItemEntry("Test", "", null, null, false, false, Environment.ProcessId, null);
            Assert(NativeMethods.IsZoomed(hwnd), "Probe starts maximized");
            Assert(WindowsTrayService.InvokeTrayItem(item), "Tray process fallback activates probe");
            Assert(NativeMethods.IsZoomed(hwnd), "Tray activation keeps a maximized window maximized");
            window.WindowState = WindowState.Minimized;
            Assert(NativeMethods.IsIconic(hwnd), "Probe minimizes");
            Assert(WindowsTrayService.InvokeTrayItem(item) && !NativeMethods.IsIconic(hwnd),
                "Tray activation restores a minimized window");
            return _failed == 0 ? 0 : 1;
        }
        finally { window.Close(); }
    }

    private static int VerifyDesktopWindows()
    {
        using var tracker = new WindowTrackerService(Dispatcher.CurrentDispatcher, new IconCacheService());
        var pin = new PinnedAppEntry { DisplayName = "KinBar test", ExecutablePath = Environment.ProcessPath!,
            Arguments = "--window-probe" };
        tracker.UpdatePinnedApps([pin]);
        tracker.ActivateOrToggleApp(tracker.CurrentItems.First(i => i.IsPinned));
        for (int i = 0; i < 30; i++)
        {
            Thread.Sleep(150);
            tracker.RefreshNow();
            var group = tracker.CurrentItems.First(item => item.IsPinned);
            if (group.Windows.Count != 2) continue;
            Assert(group.IsRunning, "Launching a pin opens two test windows grouped under the pin");
            var target = group.Windows.First(window => !window.IsActive);
            NativeMethods.ShowWindow(target.Hwnd, NativeMethods.SW_MINIMIZE);
            tracker.ActivateOrToggleApp(target);
            Thread.Sleep(300);
            Assert(!NativeMethods.IsIconic(target.Hwnd), "Switching restores a minimized window");
            Assert(NativeMethods.GetForegroundWindow() == target.Hwnd, "Chosen window receives focus");
            foreach (var window in group.Windows) tracker.CloseWindow(window.Hwnd);
            return _failed == 0 ? 0 : 1;
        }
        Console.WriteLine("Test window group not detected");
        return 1;
    }

    private static void VerifyDefaults()
    {
        KinBarConfig cfg = LayoutPersistenceService.CreateDefaultConfig();
        Assert(cfg.SafePreviewMode, "Default SafePreviewMode must be TRUE");
        Assert(cfg.DiskOnBar && !cfg.DiskOnHover && !cfg.StorageOnBar && cfg.StorageOnHover,
            "Default disk activity belongs on the bar and capacity on hover");
        Assert(!cfg.CorinIntegrationEnabled, "Default CorinIntegrationEnabled must be FALSE");
        Assert(cfg.ActiveTheme == ThemePreset.PremiumGlass, "Premium Glass default for fresh profiles");
        Assert(cfg.FullscreenAutoHide, "Default FullscreenAutoHide must be TRUE");
        Assert(cfg.IsWidgetEnabled("drawer"), "Default widget 'drawer' must be enabled");
        Assert(cfg.IsWidgetEnabled("apps"), "Default widget 'apps' must be enabled");
        Assert(cfg.IsWidgetEnabled("center"), "Default widget 'center' must be enabled");
        Assert(cfg.IsWidgetEnabled("system"), "Default widget 'system' must be enabled");
        Assert(cfg.IsWidgetEnabled("clock"), "Default widget 'clock' must be enabled");
        Assert(!cfg.IsWidgetEnabled("corin"), "Default opt-in widget 'corin' must be disabled");
        Assert(cfg.CenterUtility == "KinDesk", "Default Main Center utility must be KinDesk");
    }

    private static void VerifyPersistenceRoundTrip()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"kinbar-verify-{Guid.NewGuid():N}", "config.json");
        try
        {
            var service = new LayoutPersistenceService(tempPath);
            KinBarConfig cfg = service.Load();
            cfg.ActiveTheme = ThemePreset.StudioMissionControl;
            cfg.ShowClockSeconds = false;
            cfg.ShowLiveStatusDots = true;
            cfg.CpuOnBar = cfg.RamOnHover = cfg.GpuOnBar = cfg.NetOnHover = false;
            cfg.VramOnBar = cfg.ReadOnBar = cfg.WriteOnBar = true;
            cfg.DiskOnBar = cfg.StorageOnHover = false;
            cfg.DiskOnHover = cfg.StorageOnBar = true;
            cfg.CorinIntegrationEnabled = true;
            cfg.SetWidgetEnabled("system", false);
            cfg.DrawerPinnedApps.Add(new PinnedAppEntry { DisplayName = "Test App", ExecutablePath = @"C:\Windows\notepad.exe" });

            var centerState = cfg.GetOrCreateLayoutState(WorkspaceProfile.Personal, WidgetPackRegistry.CapsuleCenter, 2);
            centerState.IsLinked = false;
            centerState.UnlinkedX = 420;
            centerState.UnlinkedY = 260;

            cfg.FloatingLayout = true;
            cfg.IslandSpacing = 16;
            cfg.LayoutLocked = true;
            cfg.SafePreviewMode = false;
            cfg.CenterUtility = "Custom";
            cfg.CenterUtilityCustomCommand = "calc.exe";
            cfg.UserDisplayName = "Alex";
            cfg.HoverPreviews = false;
            cfg.AppLaunchCounts["notepad.exe"] = 5;
            cfg.KinDeskPresets.Add(new KinDeskWorkspacePreset { Name = "Dev", Targets = ["code.exe"], EnableFocus = true });
            cfg.DrawerFolders.Add(new AppDrawerFolder
            {
                Name = "Tools",
                Apps = [new PinnedAppEntry { DisplayName = "Notepad", ExecutablePath = @"C:\Windows\notepad.exe" }]
            });
            service.Save(cfg);

            KinBarConfig reloaded = service.Load();
            Assert(reloaded.CenterUtility == "Custom" && reloaded.CenterUtilityCustomCommand == "calc.exe",
                "Main Center custom utility should round-trip");
            Assert(reloaded.UserDisplayName == "Alex" && !reloaded.HoverPreviews,
                "Greeting name and HoverPreviews toggle should round-trip");
            Assert(reloaded.AppLaunchCounts.TryGetValue("notepad.exe", out int lc) && lc == 5
                && reloaded.KinDeskPresets.Count == 1 && reloaded.KinDeskPresets[0].Name == "Dev",
                "AppLaunchCounts and KinDeskPresets should round-trip");
            Assert(reloaded.DrawerFolders.Count == 1
                && reloaded.DrawerFolders[0].Name == "Tools"
                && reloaded.DrawerFolders[0].Apps.Count == 1,
                "DrawerFolders should round-trip");
            Assert(reloaded.FloatingLayout && reloaded.LayoutLocked && reloaded.IslandSpacing == 16,
                "Floating layout, spacing and position lock survive restart");
            Assert(reloaded.SafePreviewMode, "Replacement Mode is never persisted");
            Assert(System.Text.Json.JsonSerializer.Deserialize<KinBarConfig>("{\"SafePreviewMode\":false}")!.SafePreviewMode,
                "Legacy dock mode cannot hide Windows on upgrade");
            Assert(!reloaded.DiskOnBar && reloaded.DiskOnHover && reloaded.StorageOnBar && !reloaded.StorageOnHover,
                "Independent disk display preferences should round-trip");
            Assert(!reloaded.CpuOnBar && !reloaded.RamOnHover && !reloaded.GpuOnBar && !reloaded.NetOnHover &&
                reloaded.VramOnBar && reloaded.ReadOnBar && reloaded.WriteOnBar, "Metric preferences persist independently");
            Assert(reloaded.ActiveTheme == ThemePreset.StudioMissionControl, "Persisted theme should round-trip");
            Assert(reloaded.ShowClockSeconds == false && reloaded.ShowLiveStatusDots == true,
                "Explicit display preferences should round-trip");
            Assert(reloaded.CorinIntegrationEnabled, "Persisted Corin toggle should round-trip");
            Assert(!reloaded.IsWidgetEnabled("system"), "Disabled widget toggle should round-trip");
            Assert(reloaded.DrawerPinnedApps.Any(p => p.DisplayName == "Test App"), "Drawer pinned apps should round-trip");

            var reloadedCenter = reloaded.GetOrCreateLayoutState(WorkspaceProfile.Personal, WidgetPackRegistry.CapsuleCenter, 2);
            Assert(!reloadedCenter.IsLinked, "Unlinked state should round-trip");
            Assert(Math.Abs(reloadedCenter.UnlinkedX - 420) < 0.01 && Math.Abs(reloadedCenter.UnlinkedY - 260) < 0.01,
                "Unlinked coordinates should round-trip");
        }
        finally
        {
            string? dir = Path.GetDirectoryName(tempPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static void VerifyHub()
    {
        var now = DateTimeOffset.UtcNow;
        var forecast = new UsageForecast();
        var reset = now.AddHours(3);
        CodexUsage Sample(int ago, int left) => new(now.AddMinutes(-ago), new UsageWindow(300, left, reset), null);
        Assert(forecast.Estimate(Sample(10, 100), now).Contains("Estimating"), "Forecast needs history");
        Assert(forecast.Estimate(Sample(0, 90), now).Contains("1h 30m"), "Forecast uses measured decrease");
        Assert(forecast.Estimate(Sample(0, 90), now.AddMinutes(11)).Contains("Waiting"), "Stale forecast suppressed");
        forecast.Estimate(Sample(9, 95), now);
        Assert(forecast.Estimate(new(now, new UsageWindow(300, 85, reset.AddHours(5)), null), now)
            .Contains("Estimating"), "Forecast never crosses reset periods");
        using var clips = new ClipboardHistoryService();
        var pixel = System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,
            System.Windows.Media.PixelFormats.Bgra32, null, new byte[4], 4);
        clips.RecordImage(pixel, "first");
        clips.RecordImage(pixel, "second");
        clips.Remove(clips.Entries[0].Id);
        Assert(clips.Entries.Count == 1 && clips.Entries[0].PreviewText == "first", "Remove a single clip");
        clips.Expire(DateTime.UtcNow.AddDays(1));
        Assert(clips.Entries.Count == 1, "Clip expiry off by default");
        clips.SetRetention(15);
        clips.SetPaused(true);
        clips.Expire(DateTime.UtcNow.AddMinutes(16));
        Assert(clips.Entries.Count == 0, "Clip expiry also runs while paused");
    }

    private static void VerifyTemporaryInstall()
    {
        string root = Directory.CreateTempSubdirectory("KinBarTrial-").FullName;
        try
        {
            string path = Path.Combine(root, "config.json");
            var store = new LayoutPersistenceService(path);
            var config = new KinBarConfig { GlassAccent = "#123456" };
            store.BeginTrial();
            store.Save(config);
            Assert(!File.Exists(path), "Trial does not create a profile");
            store.CommitTrial(config);
            string original = File.ReadAllText(path);
            store.BeginTrial();
            config.GlassAccent = "#654321";
            store.Save(config);
            Assert(File.ReadAllText(path) == original, "Trial autosave preserves existing profile");
            store.CommitTrial(config);
            Assert(!store.IsTemporary && store.Load().GlassAccent == "#654321", "Install saves current trial choices");

            string package = Path.Combine(root, "package");
            string dest = Path.Combine(root, "installed");
            Directory.CreateDirectory(Path.Combine(package, "runtimes"));
            File.WriteAllText(Path.Combine(package, "KinBar.App.deps.json"),
                """{"runtimeTarget":{"name":"test"},"targets":{"test":{"app":{"runtime":{"lib/Core.dll":{}}}}}}""");
            foreach (string file in new[] { "KinBar.App.exe", "KinBar.App.dll", "KinBar.App.runtimeconfig.json", "private.txt", "runtimes/helper.exe" })
                File.WriteAllText(Path.Combine(package, file), "test");
            try
            {
                KinBar.App.Services.UserInstall.Stage(package, dest);
                Assert(false, "Missing dependency must fail installation");
            }
            catch (FileNotFoundException)
            {
                Assert(!Directory.Exists(dest), "Missing dependency leaves no partial install");
            }
            File.WriteAllText(Path.Combine(package, "Core.dll"), "test");
            Assert(KinBar.App.Services.UserInstall.Stage(package, dest) &&
                File.Exists(Path.Combine(dest, "Core.dll")) && File.Exists(Path.Combine(dest, "runtimes/helper.exe")) &&
                !File.Exists(Path.Combine(dest, "private.txt")), "Install copies dependencies and excludes unrelated files");
            Assert(!KinBar.App.Services.UserInstall.Stage(package, dest), "Repeated install reuses package");
            string portable = Path.Combine(root, "Portable KinBar");
            Directory.CreateDirectory(portable);
            File.Copy(Path.Combine(package, "KinBar.App.exe"), Path.Combine(portable, "KinBar.App.exe"));
            Assert(KinBar.App.Services.WindowsStartup.LaunchCommand(Path.Combine(root, "missing"), portable) ==
                $"\"{Path.Combine(portable, "KinBar.App.exe")}\"", "Startup quotes portable paths containing spaces");
            Assert(KinBar.App.Services.WindowsStartup.LaunchCommand(dest, portable) ==
                $"\"{Path.Combine(dest, "KinBar.App.exe")}\"", "Startup prefers installed KinBar after setup");
            string programs = Path.Combine(root, "Start");
            string shortcut = Path.Combine(programs, "KinBar.lnk");
            string copy = Path.Combine(root, "copy");
            try
            {
                KinBar.App.Services.UserInstall.InstallPackage(package, copy, programs,
                    () => throw new IOException("Test save failure"));
            }
            catch (IOException ex) when (ex.Message == "Test save failure")
            {
                Assert(!File.Exists(shortcut) && !Directory.Exists(copy), "Failed profile save rolls back shortcut and package");
            }
            KinBar.App.Services.UserInstall.InstallPackage(package, dest, programs, () => store.CommitTrial(config));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            Assert(File.Exists(shortcut) && string.Equals((string)shell.CreateShortcut(shortcut).TargetPath,
                Path.Combine(dest, "KinBar.App.exe"), StringComparison.OrdinalIgnoreCase), "Start shortcut points to installed KinBar");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void VerifySetup()
    {
        var setup = new KinBar.App.Windows.SetupWindow();
        var config = new KinBarConfig();
        setup.ApplyTo(config);
        Assert(config.UsesIslands && config.SignatureLayout && !config.FreeformLayout &&
            config.ActiveTheme == ThemePreset.PremiumGlass, "Setup defaults to Fusion and Premium Glass");
        void Pick(string name) => ((System.Windows.Controls.RadioButton)setup.FindName(name)).IsChecked = true;
        Pick("Unified");
        Pick("Dark");
        setup.ApplyTo(config);
        Assert(!config.UsesIslands && config.ActiveTheme == ThemePreset.FrostedObsidian, "Unified and Obsidian");
        Pick("Floating");
        Pick("Violet");
        setup.ApplyTo(config);
        Assert(config.FreeformLayout && !config.SignatureLayout && config.ActiveTheme == ThemePreset.PremiumGlass &&
            config.GlassAccent == "#B665FF" && config.SafePreviewMode, "Floating and Violet keep safe preview");
        setup.Close();
    }

    private static void VerifyIslandLayout()
    {
        Assert(IslandLayout.UnifiedSignatureLeft(0, 1920, 405, 222) + 405 + 111 == 960 &&
            IslandLayout.UnifiedSignatureLeft(-1920, 1920, 530, 222) + 530 + 111 == -960,
            "Unified Signature centres the command slot regardless of left-side width");
        Assert(IslandLayout.UnifiedSignatureLeftClamped(0, 1920, 800, 405, 222) == 444 &&
            IslandLayout.UnifiedSignatureLeftClamped(0, 1920, 1600, 1200, 200) == 6 &&
            IslandLayout.UnifiedSignatureLeftClamped(0, 1920, 1600, 100, 200) == 314,
            "Unified Signature clamps bar inside monitor bounds when asymmetric");
        var pinned = IslandLayout.Signature([85, 330, 208, 280, 104, 170, 78], 2, -1920, 1920, 980, 60, 10, false);
        Assert(pinned[2].X + 104 == -960 && pinned[6].X > pinned[5].X, "Signature anchors center on a secondary display and keeps AI last");
        var changed = IslandLayout.Signature([85, 450, 208, 280, 104, 170], 2, -1920, 1920, 980, 60, 10, false);
        Assert(changed[2] == pinned[2] && changed[3] == pinned[3], "Apps and AI can change without shifting Main Center");
        var expanded = IslandLayout.Signature([85, 450, 400, 280, 104, 170], 2, 0, 1280, 10, 60, 10, true);
        Assert(expanded[2].X == 440 && expanded[0].Y > 10 && expanded[^1].Y > 10, "Expanded center stays pinned while overflow wraps inward");
        var row = IslandLayout.Arrange([70, 360, 160, 245, 140], 0, 1920, 990, 50, 10, false);
        Assert(row[0].X == 452 && row[^1].X == 1327, "Five islands are centred as one group");
        Assert(row[1].X - row[0].X == 80 && row.All(s => s.Y == 990), "Uniform island gap and baseline");
        var wide = IslandLayout.Arrange([70, 460, 160, 245, 140], 0, 1920, 990, 50, 10, false);
        Assert(wide[0].X == row[0].X - 50 && wide[^1].X == row[^1].X + 50, "Changing app count recentres both ends");
        var small = IslandLayout.Arrange([240, 250, 190], -500, 500, 400, 50, 10, false);
        Assert(small[0].X == -500 && small[1].Y == 400 && small[2].Y == 340 && small[2].X == -345,
            "Overflow wraps inward on a left-hand display");
        var top = IslandLayout.Arrange([240, 250, 190], 0, 500, 10, 50, 12, true);
        Assert(top[1].Y == 72 && top[2].Y == 72, "Top dock wraps down");
        Assert(IslandLayout.Arrange([], 0, 500, 0, 50, 10, true).Length == 0, "Empty rail has no islands");

        // Laptop native-screen fit checks: shift anchor / tighten gap instead of wrapping Clock onto row 2
        var laptop1366 = IslandLayout.Signature([72, 260, 210, 290, 120, 160], 2, 6, 1354, 700, 52, 10, false);
        Assert(laptop1366.All(s => s.Y == 700) && laptop1366[0].X >= 6 && laptop1366[^1].X + 160 <= 1360,
            "1366px laptop Signature stays on one single row without wrapping Clock");
        var laptop1280Tight = IslandLayout.Signature([72, 310, 220, 300, 120, 210], 2, 6, 1268, 700, 52, 10, false);
        Assert(laptop1280Tight.All(s => s.Y == 700) && laptop1280Tight[0].X >= 6 && laptop1280Tight[^1].X + 210 <= 1274,
            "1280px laptop Signature tightens gap to stay on one single row");
    }

    private static void VerifyMonitorClamping()
    {
        MonitorBounds primary = new(
            new IntPtr(1),
            "DISPLAY1",
            true,
            new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 });

        var left = new MonitorBounds(2, "DISPLAY2", false,
            new NativeMethods.RECT { Left = -1280, Top = 0, Right = 0, Bottom = 1024 },
            new NativeMethods.RECT { Left = -1280, Top = 0, Right = 0, Bottom = 976 });
        Assert(DwmGlassHelper.SelectDisplay([primary, left], "DISPLAY2") == left, "Preferred secondary display selected");
        Assert(DwmGlassHelper.SelectDisplay([primary], "DISPLAY2") == primary, "Disconnected monitor falls back to primary");
        Assert(LayoutPersistenceService.ClampToAvailableMonitors(-800, 100, 240, 50, [left, primary]).X == -800,
            "Left-hand monitor keeps negative desktop coordinates");
        (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(5000, -400, 200, 50, [primary]);
        Assert(cx >= 0 && cx <= 1720, $"Clamped X out of bounds: {cx}");
        Assert(cy >= 0 && cy <= 982, $"Clamped Y out of bounds: {cy}");
    }

    private static void VerifyThemesAndCornerMatch()
    {
        var manager = new ThemeManager();
        var dict = new ResourceDictionary();

        foreach (ThemePreset preset in ThemeManager.AllPresets)
        {
            ThemeTokens tokens = manager.ApplyTheme(preset, dict);
            Assert(!string.IsNullOrWhiteSpace(tokens.DisplayName), $"{preset} DisplayName must be populated");
            double expectedRadius = preset is ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass ? 26 : 8;
            Assert(Math.Abs(tokens.CapsuleCornerRadius - expectedRadius) < 0.01, $"{preset} capsule radius is {expectedRadius}");
            Assert(dict["Kin.SurfaceBrush"] is not null, $"{preset} must populate Kin.SurfaceBrush");
            Assert(dict["Kin.DividerBrush"] is not null, $"{preset} must populate Kin.DividerBrush");
            Assert(dict["Kin.AccentBrush"] is not null, $"{preset} must populate Kin.AccentBrush");
            Assert(dict["Kin.RimLightBrush"] is not null, $"{preset} must populate Kin.RimLightBrush");
            Assert(dict["Kin.CorinPulseBrush"] is not null, $"{preset} must populate Kin.CorinPulseBrush");
        }

        var preferences = new KinBarConfig { ShowClockSeconds = true, ShowLiveStatusDots = false };
        preferences.ApplyGlassOptions(manager);
        foreach (var preset in ThemeManager.AllPresets)
        {
            var applied = manager.ApplyTheme(preset, dict);
            Assert(applied.ShowClockSeconds && !applied.ShowLiveStatusDots, $"{preset} respects display preferences");
            Assert(((CornerRadius)dict["Kin.DockRadius"]).TopLeft == applied.DockCornerRadius, $"{preset} dock radius");
            Assert(dict["Kin.FocusRingBrush"] is System.Windows.Media.SolidColorBrush { IsFrozen: true }, $"{preset} focus ring");
        }

        var options = new KinBarConfig { GlassOpacity = 80, WallpaperEdges = false, ReactiveLight = false };
        options.ApplyGlassOptions(manager);
        Assert(manager.ApplyTheme(ThemePreset.StudioMissionControl, dict).ShowLiveStatusDots, "Restore theme status dots");
        Assert(!manager.ApplyTheme(ThemePreset.FrostedObsidian, dict).ShowClockSeconds, "Restore theme clock");
        var glass = manager.ApplyTheme(ThemePreset.PremiumGlass, dict);
        Assert(glass.SurfaceColor.A == 204 && glass.SurfaceFallbackColor.A == 255, "Opacity and solid fallback");
        Assert(dict["Kin.WallpaperEdges"] is false && dict["Kin.ReactiveLight"] is false, "Glass effects can be disabled");
        Assert(((CornerRadius)dict["Kin.DockRadius"]).TopLeft == 24, "Premium dock uses rounded ends");
        manager.ApplyTheme(ThemePreset.FrostedObsidian, dict);
        Assert(dict["Kin.LivingGlass"] is false && ((CornerRadius)dict["Kin.DockRadius"]).TopLeft == 8,
            "Switching presets restores native geometry");
        var sampled = WallpaperAccentSampler.Sample();
        Assert(!string.IsNullOrWhiteSpace(sampled.Source), $"Wallpaper sampler must report source (got: {sampled.Source})");
    }

    private static void VerifyWidgetRegistryAndToggles()
    {
        var registry = new WidgetPackRegistry();
        var cfg = new KinBarConfig();

        var defaultIds = registry.ResolveActiveWidgets(cfg).Select(c => c.Id).ToList();
        Assert(defaultIds.SequenceEqual(["drawer", "apps", "center", "system", "network", "clock"]),
            $"Unexpected default widgets: {string.Join(",", defaultIds)}");

        cfg.SetWidgetEnabled("system", false);
        cfg.SetWidgetEnabled("ai", true);
        cfg.SetWidgetEnabled("weather", true);
        cfg.SetWidgetEnabled("center", false);
        cfg.CorinIntegrationEnabled = true;

        var customIds = registry.ResolveActiveWidgets(cfg).Select(c => c.Id).ToList();
        Assert(customIds.SequenceEqual(["drawer", "ai", "apps", "network", "weather", "clock", "corin"]),
            $"Unexpected toggled widgets: {string.Join(",", customIds)}");
    }

    private static void VerifyWindowsTaskbarImporter()
    {
        var imported = WindowsTaskbarImportService.ImportPinnedApps();
        Assert(imported is not null, "WindowsTaskbarImportService must return a non-null list");
        Console.WriteLine($"  [INFO] Imported {imported!.Count} pinned taskbar shortcut(s) from Windows.");
    }

    private static void VerifyPinGroups()
    {
        var browser = new PinnedAppEntry { DisplayName = "Browser", ExecutablePath = "msedge.exe", ShortcutPath = "Browser.lnk" };
        var music = new PinnedAppEntry { DisplayName = "Music", ExecutablePath = "msedge.exe",
            ShortcutPath = "Music.lnk", Arguments = "--app-id=test" };
        const string id = "Sample_1234567890123!App";
        byte[] data = [1, .. System.Text.Encoding.Unicode.GetBytes($"Music.lnk\0{id}\0{id}\0Browser.lnk\0")];
        var pins = WindowsTaskbarImportService.OrderPins([browser, music], data, key => key == id ? "Store app" : null);
        Assert(pins.Select(p => p.DisplayName).SequenceEqual(["Music", "Store app", "Browser"]),
            "Odd-byte alignment, duplicate package IDs and mixed pin types retain Explorer order");
        Assert(WindowsTaskbarImportService.OrderPins([browser, music], [], _ => null).SequenceEqual([browser, music]),
            "Missing order data retains shortcut fallback");
        var local = new PinnedAppEntry { DisplayName = "Local", ExecutablePath = "local.exe" };
        var config = new KinBarConfig { HasImportedWindowsTaskbar = true, PinnedApps = [browser, local] };
        WindowsTaskbarImportService.ApplyWindowsPins(config, [music, browser]);
        Assert(config.PinnedApps.SequenceEqual([music, browser, local]), "Existing installs pick up missing Windows pins");
        config.PinnedApps.Remove(music);
        Assert(!WindowsTaskbarImportService.ApplyWindowsPins(config, [music, browser]) &&
            config.PinnedApps.SequenceEqual([browser, local]), "Unchanged Windows pins preserve a local unpin");
        WindowsTaskbarImportService.ApplyWindowsPins(config, [pins[1], music]);
        Assert(config.PinnedApps.SequenceEqual([pins[1], local]), "Windows add/remove preserves local pins and unpins");
        WindowsTaskbarImportService.ApplyWindowsPins(config, [browser, pins[1]]);
        WindowsTaskbarImportService.ApplyWindowsPins(config, [pins[1], browser]);
        Assert(config.PinnedApps.SequenceEqual([pins[1], browser, local]), "Windows order updates automatically");
        WindowsTaskbarImportService.ApplyWindowsPins(config, []);
        Assert(config.PinnedApps.SequenceEqual([local]), "Removing all Windows pins retains local apps");
        var first = new RunningAppItem { Key = "1", Hwnd = 1, Title = "Page", ExecutablePath = "msedge.exe", IsRunning = true };
        var active = first with { Key = "2", Hwnd = 2, IsActive = true };
        var explorer = new PinnedAppEntry { DisplayName = "File Explorer", ShortcutPath = "File Explorer.lnk" };
        var downloads = first with { Title = "Downloads", ExecutablePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Explorer.EXE") };
        var docs = downloads with { Title = "Documents", Hwnd = 2, IsActive = true };
        var folderGroup = WindowTrackerService.Merge([explorer], [downloads, docs], new IconCacheService()).Single();
        Assert(folderGroup.IsPinned && folderGroup.IsRunning && folderGroup.IsActive && folderGroup.Hwnd == 2 &&
            folderGroup.Windows.Count == 2, "Explorer folder windows share the active pinned icon");
        Assert(!WindowTrackerService.Merge([explorer], [], new IconCacheService()).Single().IsRunning,
            "Explorer pin returns to idle after the last folder closes");
        var web = first with { Key = "3", Hwnd = 3, Title = "Music" };
        var groups = WindowTrackerService.Merge([browser, music], [first, active, web], new IconCacheService());
        Assert(groups.Count == 2 && groups[0].Windows.Count == 2 && groups[0].Hwnd == 2,
            "Active browser window represents its group");
        Assert(groups[1].Hwnd == 3 && groups[1].LaunchTarget == "Music.lnk", "Web app retains its shortcut");
        Assert(WindowTrackerService.Merge([], [first, active], new IconCacheService()).Single().Windows.Count == 2,
            "Unpinned windows group by executable");
    }

    private static int VerifyOpenDrawerRefresh()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/CoreKin.UI.Tokens;component/Themes/KinGlassStyles.xaml")
        });
        new ThemeManager().ApplyTheme(ThemePreset.FrostedObsidian, app.Resources);
        var root = Directory.CreateTempSubdirectory("KinBar-Drawer-");
        var icons = new IconCacheService();
        var index = new StartMenuIndexService(icons, [root.FullName], () => []);
        var drawer = new KinBar.App.Windows.AppDrawerWindow(new KinBarConfig(), index, icons, () => {}, _ => {}, () => {})
            { ShowActivated = false, Opacity = 0, Topmost = false, IsHitTestVisible = false };
        var search = (System.Windows.Controls.TextBox)drawer.FindName("SearchBox");
        var results = (System.Windows.Controls.ItemsControl)drawer.FindName("SearchResultsList");
        void WaitForCount(int count, int seconds)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (results.Items.Count == count || watch.Elapsed.TotalSeconds >= seconds) frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        try
        {
            index.GetAllApps();
            var link = Path.Combine(root.FullName, "KinProbe.lnk");
            File.WriteAllText(link, "");
            drawer.Show();
            search.Text = "KinProbe";
            WaitForCount(1, 3);
            Assert(results.Items.Count == 1, "Opening the drawer discovers an install after warm-up");
            File.WriteAllText(Path.Combine(root.FullName, "KinProbe Two.lnk"), "");
            WaitForCount(2, 13);
            Assert(results.Items.Count == 2 && search.Text == "KinProbe", "An open drawer updates the current search after install");
            drawer.Hide();
            File.Delete(link);
            drawer.Show();
            WaitForCount(1, 3);
            Console.WriteLine($"Reopen: indexed {index.GetAllIndexed().Count}, displayed {results.Items.Count}, visible={drawer.IsVisible}");
            Assert(results.Items.Count == 1, "Reopening the drawer discovers an uninstall");
        }
        finally
        {
            drawer.ForceClose();
            root.Delete(recursive: true);
        }
        return _failed == 0 ? 0 : 1;
    }

    private static int VerifyLiveIndex(IEnumerable<string> expected)
    {
        var icons = new IconCacheService();
        var index = new StartMenuIndexService(icons);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var apps = index.WarmUpAsync().GetAwaiter().GetResult();
        Console.WriteLine($"{apps.Count} apps, {apps.Count(a => a.ShortcutPath.StartsWith("shell:"))} packaged, {watch.ElapsedMilliseconds} ms");
        watch.Restart();
        var refreshed = index.WarmUpAsync(forceRefresh: true).GetAwaiter().GetResult();
        Console.WriteLine($"Refresh {watch.ElapsedMilliseconds} ms, unchanged={ReferenceEquals(apps, refreshed)}");
        var packageIds = expected.Where(value => value.Contains('!')).ToArray();
        if (packageIds.Length > 0)
        {
            var missing = packageIds.Where(id => !refreshed.Any(app =>
                app.ExecutablePath.EndsWith("\\" + id, StringComparison.OrdinalIgnoreCase))).ToArray();
            Assert(missing.Length == 0, $"Checked {packageIds.Length} Start package IDs, {missing.Length} missing");
        }
        foreach (var name in expected.Where(value => !value.Contains('!')))
        {
            var app = index.Search(name).FirstOrDefault(a => a.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase));
            Assert(app?.Icon != null && app.ShortcutPath.Length > 0, $"{name} searchable with launch target and icon");
        }
        Assert(index.Search("Skydive").All(a => !a.ShortcutPath.EndsWith("!Skydive")),
            "Hidden Skydive activation entry is absent from Start results");
        using var tracker = new WindowTrackerService(Dispatcher.CurrentDispatcher, icons);
        tracker.RefreshNow();
        Assert(!tracker.CurrentItems.SelectMany(g => g.Windows).Any(w =>
            NativeMethods.GetWindowClassName(w.Hwnd).StartsWith("OpenAI.Skydive.Taskbar.")),
            "No Skydive taskbar proxy in the live window list");
        return _failed == 0 ? 0 : 1;
    }

    private static void VerifyAppIndexRefresh()
    {
        Assert(WindowTrackerService.IsExcludedWindowClass("OpenAI.Skydive.Taskbar.1234") &&
            !WindowTrackerService.IsExcludedWindowClass("Chrome_WidgetWin_1") &&
            !WindowTrackerService.IsExcludedWindowClass("OpenAI.Skydive.Main"),
            "Only the Skydive taskbar proxy is excluded, not real app windows");
        var root = Directory.CreateTempSubdirectory("KinBar-Start-");
        try
        {
            var packages = new List<(string, string)> { ("ChatGPT", "Example_123!Chat") };
            var index = new StartMenuIndexService(new IconCacheService(), [root.FullName], () => packages);
            var first = index.WarmUpAsync().GetAwaiter().GetResult();
            Assert(index.Search("chat").Single().ShortcutPath == @"shell:AppsFolder\Example_123!Chat",
                "Packaged apps without shortcuts can be found and launched by app ID");
            string link = Path.Combine(root.FullName, "New app.lnk");
            File.WriteAllText(link, "");
            packages.Add(("Claude", "Example_123!Claude"));
            packages.Add(("New app", "Example_123!Other"));
            packages.Add(("New app", "Example_123!Other"));
            var updated = index.WarmUpAsync(forceRefresh: true).GetAwaiter().GetResult();
            Assert(first.Count == 1 && updated.Count == 4 && index.Search("claude").Single().ExecutablePath ==
                @"shell:AppsFolder\Example_123!Claude" && index.Search("New app").Any(app => app.ShortcutPath == link),
                "Refresh discovers a new package and shortcut during the same session");
            Assert(index.Search("New app").Select(app => app.ShortcutPath).ToHashSet()
                .SetEquals([link, @"shell:AppsFolder\Example_123!Other"]),
                "Same-name apps survive refresh and duplicate launch targets collapse");
            Assert(ReferenceEquals(updated, index.GetAllApps(forceRefresh: true)),
                "An unchanged refresh leaves the drawer selection and list intact");
            File.Delete(link);
            packages.Clear();
            Assert(index.GetAllApps(forceRefresh: true).Count == 0 && index.Search("ChatGPT").Count == 0,
                "Removed packages and shortcuts disappear without restarting");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void VerifyCommandCenter()
    {
        const string sample = """
            {"timestamp":"2026-12-28T20:00:00Z","type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"codex","primary":{"used_percent":22,"window_minutes":300,"resets_at":1798509851},"secondary":{"used_percent":16,"window_minutes":10080,"resets_at":1799074371}}}}
            """;
        var usage = CodexUsage.Parse(sample)!;
        Assert(usage.Primary?.Remaining == 78 && usage.Secondary?.Remaining == 84, "Codex shows remaining percentages");
        Assert(usage.Lowest(usage.Recorded) == usage.Primary && usage.Lowest(usage.Primary!.Reset) == usage.Secondary,
            "Expired windows are excluded at reset");
        Assert(usage.Lowest(usage.Secondary!.Reset) == null, "Expired readings do not imply a full allowance");
        Assert(CodexUsage.Parse(sample.Replace("codex", "other")) == null && CodexUsage.Parse("{") == null,
            "Ignore unrelated limits and partial writes");
        string home = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var day = Directory.CreateDirectory(Path.Combine(home, "sessions", DateTime.UtcNow.ToString("yyyy/MM/dd",
            System.Globalization.CultureInfo.InvariantCulture)));
        var path = Path.Combine(day.FullName, "sample.jsonl");
        try
        {
            var activity = new AiActivityReader(home, home);
            var projects = Directory.CreateDirectory(Path.Combine(home, "projects"));
            var stamp = DateTimeOffset.Now.ToString("O");
            string turn = """{"timestamp":"TIME","payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":70},"last_token_usage":{"total_tokens":30}}}}""".Replace("TIME", stamp);
            string message = """{"timestamp":"TIME","type":"assistant","message":{"id":"m1","usage":{"input_tokens":20,"output_tokens":10,"cache_read_input_tokens":12}}}""".Replace("TIME", stamp);
            File.WriteAllText(path, turn + "\n" + turn + "\n");
            File.WriteAllText(Path.Combine(projects.FullName, "a.jsonl"), message + "\n" + message + "\n");
            Assert(activity.Read().Single(x => x.Provider == "Codex").Tokens == 30, "Deduplicate Codex token records");
            Assert(activity.Read().Single(x => x.Provider == "Claude Code").Tokens == 42, "Deduplicate Claude events and include cached input");
            File.AppendAllText(path, turn.Replace(":70", ":100") + "\n");
            Assert(activity.Read().Single(x => x.Provider == "Codex").Tokens == 60, "Incremental AI event scan");
            var reader = new CodexUsageReader(home);
            File.WriteAllText(path, sample + "\n{");
            Assert(reader.ReadLatest() == usage, "Reader skips unfinished session records");
            File.AppendAllText(path, "\n" + sample.Replace("22,", "31,") + "\n");
            Assert(reader.ReadLatest()?.Primary?.Remaining == 69, "Reader refreshes after new events");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(home, true);
        }

        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/CoreKin.UI.Tokens;component/Themes/KinGlassStyles.xaml")
        });
        if (Environment.GetEnvironmentVariable("KIN_STACK_PREVIEW") != null) VerifyNativeGlass(app);
        new ThemeManager().ApplyTheme(ThemePreset.FrostedObsidian, app.Resources);
        using var state = new KinBar.App.Services.CenterState(new KinBarConfig());
        using var media = new SmtcMediaService();
        using var clips = new ClipboardHistoryService();
        var today = DateOnly.FromDateTime(DateTime.Today);
        Assert(AiSpending.Total(state.Config, today, today) == null, "Unreported costs are not zero");
        var quote = LocalExchange.Parse("<rates><day time='2026-12-28'><r currency='USD' rate='1.1'/><r currency='ZAR' rate='19.8'/></day></rates>", "ZAR");
        Assert(quote?.PerDollar == 18m, "ECB cross rate from USD to rand");
        var ledger = new KinBarConfig();
        var costKey = AiSpending.Key("Codex", today);
        ledger.AiDailySpendUsd[costKey] = 2;
        Assert(AiSpending.Total(AiSpending.InCurrency(ledger, "ZAR", quote?.PerDollar), today, today) == 36, "Convert legacy USD costs");
        Assert(AiSpending.Total(AiSpending.InCurrency(ledger, "ZAR", null), today, today) == null, "Missing FX never relabels dollars");
        ledger.AiLocalAmounts["ZAR/" + costKey] = 42;
        Assert(AiSpending.Total(AiSpending.InCurrency(ledger, "ZAR", 20), today, today) == 42, "Rand entries stay fixed");
        var dashboard = new KinBar.App.Windows.AiDashboard(state, new StartMenuIndexService(new IconCacheService()), () => {});
        Assert(dashboard.WindowStyle == WindowStyle.None && dashboard.AllowsTransparency &&
               dashboard.Width <= 480 && dashboard.MaxHeight <= 540 &&
               dashboard.FindName("ShellBorder") is KinBar.App.Windows.GlassFrame &&
               dashboard.FindName("QuotaCards") is System.Windows.Controls.StackPanel,
            "AiDashboard uses compact frameless layered GlassFrame window with visual QuotaCards");
        dashboard.Measure(new Size(460, 520));
        dashboard.Arrange(new Rect(0, 0, 460, 520));
        Assert(((System.Windows.Controls.Panel)dashboard.FindName("Rows")).Children.Count == 7, "Dashboard renders seven providers");
        var instant = DateTimeOffset.Now;
        var antigravity = ProviderQuotas.ParseAgy("""
            {"command":{"data":{"groups":[{"name":"Gemini","buckets":[{"window":"5h","remaining_fraction":0.35},{"window":"weekly","remaining_fraction":0.8,"reset_time":"2020-01-01T00:00:00Z"}]}]}}}
            """);
        Assert(antigravity.Limits[0].Remaining == 35 && antigravity.Limits[0].Reset == null &&
            antigravity.Limits[0].Label == "Gemini / 5-hour", "Antigravity uses provider fractions without inventing a reset");
        Assert(!antigravity.Limits[1].Current, "Expired Antigravity buckets do not contribute to the ring");
        var claude = ProviderQuotas.ParseClaude("""
            {"five_hour":{"used_percentage":36,"resets_at":2000000000},"seven_day":{"used_percentage":80,"resets_at":2000000100}}
            """);
        Assert(claude.Limits[0].Remaining == 64 && claude.Limits[1].Remaining == 20, "Claude used percentages become remaining allowances");
        var sampleLimits = new CodexUsage(instant, new UsageWindow(300, 55, instant.AddHours(1)),
            new UsageWindow(10080, 82, instant.AddDays(2)));
        state.GetType().GetProperty("Tools")!.SetValue(state, new AiTool[] { new("Codex", true), new("GitHub Copilot", false) });
        state.GetType().GetProperty("Usage")!.SetValue(state, sampleLimits);
        var pill = new KinBar.App.Capsules.AiMonitorView(state, _ => {}, () => {}, () => {});
        pill.Measure(new Size(180, 40));
        Assert(pill.DesiredSize.Width > 0, "AI pill measures independently of Center");
        int aiHoverCount = 0;
        var aiHoverProbe = new KinBar.App.Capsules.AiMonitorView(state, _ => aiHoverCount++, () => {}, () => {});
        aiHoverProbe.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
        Assert(aiHoverCount == 1, "AI pill triggers hover preview callback");
        Assert(((System.Windows.Controls.Panel)pill.Content).Children.Count == 1, "Only active AI tools appear on the bar");
        state.GetType().GetProperty("Activity")!.SetValue(state, new AiActivity[] { new("GitHub Copilot", today, 1, instant, "session") });
        Assert(state.ActiveTools.Length == 2, "Two recent providers show together");
        state.GetType().GetProperty("Activity")!.SetValue(state, Array.Empty<AiActivity>());
        state.GetType().GetProperty("Usage")!.SetValue(state, sampleLimits with { Recorded = instant.AddMinutes(-6) });
        Assert(state.ActiveTools.Length == 0, "Idle agents disappear despite open processes");
        state.GetType().GetProperty("Usage")!.SetValue(state, sampleLimits);
        bool opened = false;
        var preview = KinBar.App.Windows.AiDashboard.Preview(state, () => opened = true);
        static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }
        var labels = Descendants(preview).OfType<System.Windows.Controls.TextBlock>().Select(x => x.Text).ToArray();
        Assert(labels.Any(x => x.Contains("5-hour")) && labels.Any(x => x.Contains("Weekly")) &&
            labels.Count(x => x.StartsWith("Resets")) == 2, "Preview shows both allowance windows and reset times");
        Assert(labels.Contains("Limits unavailable") && !labels.Contains("Installed"), "Distinguish missing quota data from installation status");
        Assert(!((System.Windows.Controls.ComboBox)dashboard.FindName("Provider")).Items.Contains("Ollama"), "Ollama excluded from spending choices");
        Assert(!labels.Any(x => x.Contains("Claude")), "Undetected tools stay out of hover");
        Descendants(preview).OfType<System.Windows.Controls.Button>().Single()
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(opened, "Details button opens the full monitor");
        preview.Measure(new Size(380, 600));
        Assert(preview.DesiredSize.Height > 0, "AI hover preview renders");
        var spendTab = (System.Windows.Controls.Button)dashboard.FindName("SpendTab");
        spendTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(((FrameworkElement)dashboard.FindName("SpendPanel")).Visibility == Visibility.Visible &&
            ((FrameworkElement)dashboard.FindName("UsagePanel")).Visibility == Visibility.Collapsed, "Spending has a separate tab");
        dashboard.Close();
        state.Config.AiRatesUsdPerMillion["Codex"] = 2m;
        AiActivity[] records = [new("Codex", today, 100_000, DateTimeOffset.Now, "abc")];
        Assert(AiSpending.Estimate(state.Config, records, today) == 0.2m, "AI blended rate estimate");
        state.Config.AiDailySpendUsd[AiSpending.Key("Codex", today)] = 1.50m;
        Assert(AiSpending.Estimate(state.Config, records, today) == null, "Recorded spending replaces estimates");
        state.Config.AiDailySpendUsd[AiSpending.Key("Cursor", today.AddDays(-1))] = 2.25m;
        Assert(AiSpending.Total(state.Config, today.AddDays(-6), today) == 3.75m &&
            AiSpending.Total(state.Config, today, today) == 1.50m, "Recorded AI spend uses local date ranges");
        using var demoBridge = new CorinBridgeService("kinbar-preview-" + Guid.NewGuid().ToString("N"));
        var control = new KinBar.App.Windows.SettingsFlyoutWindow(state.Config, new ThemeManager(), demoBridge,
            _ => {}, _ => {}, _ => {}, (_, _) => {}, () => {}, () => {}, _ => {}, _ => {}, _ => {}, () => {}, () => {}, () => {});
        control.Measure(new Size(372, 700));
        Assert(control.Title == "KinBar Control Center" && control.FindName("WidgetNetworkCheck") != null,
            "Control Center renders the independent Network toggle");
        void ClickLayout(string name) => ((System.Windows.Controls.Primitives.ButtonBase)control.FindName(name))
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var unified = (System.Windows.Controls.CheckBox)control.FindName("Unified");
        ClickLayout("SignatureBtn");
        unified.IsChecked = true;
        ClickLayout("Unified");
        Assert(state.Config.SignatureLayout && !state.Config.UsesIslands, "Signature supports Unified");
        ClickLayout("FreeformBtn");
        Assert(state.Config.UsesIslands && !unified.IsEnabled && unified.IsChecked == false, "Freeform disables Unified");
        ClickLayout("FloatingBtn");
        Assert(!state.Config.SignatureLayout && !state.Config.UsesIslands && unified.IsEnabled && unified.IsChecked == true,
            "Balanced restores Unified after Freeform");
        control.Close();
        var hub = new KinBar.App.Capsules.CenterHubWidgetView(state, media, clips, _ => {}, () => {}, _ => {}, _ => {}, _ => {});
        hub.Measure(new Size(500, 50));
        Assert(((System.Windows.Controls.TextBlock)hub.FindName("PrimaryLabel")).Text == "" &&
            ((System.Windows.Controls.TextBlock)hub.FindName("SubLabel")).Text == "", "Idle center has no greeting or date");
        using var sampleService = new SystemStatusService(Dispatcher.CurrentDispatcher);
        hub.SetFeatured(true);
        hub.Measure(new Size(double.PositiveInfinity, 60));
        hub.Arrange(new Rect(hub.DesiredSize));
        hub.UpdateLayout();
        var symbol = (FrameworkElement)hub.FindName("ArtFrame");
        var point = symbol.TranslatePoint(new Point(symbol.ActualWidth / 2, 0), hub);
        Assert(Math.Abs(point.X - hub.ActualWidth / 2) <= 1 && symbol.ActualWidth == 40,
            $"Signature symbol is centred in the pill ({point.X:0.0} vs {hub.ActualWidth / 2:0.0})");
        var networkPanel = KinBar.App.Capsules.NetworkView.Card(sampleService, true);
        Assert(networkPanel.Width <= 265, $"Network card uses compact width ({networkPanel.Width})");
        networkPanel.Measure(new Size(265, 450));
        Assert(networkPanel.DesiredSize.Height > 0, "Network panel measures with controls");
        using var weatherSvc = new WeatherService(state.Config, () => {});
        var weatherPill = new KinBar.App.Capsules.WeatherView(weatherSvc, state.Config, _ => {}, () => {}, _ => {});
        weatherPill.Measure(new Size(200, 50));
        Assert(weatherPill.DesiredSize.Width > 0, "Weather pill measures cleanly");
        var weatherCard = KinBar.App.Capsules.WeatherView.Card(weatherSvc, state.Config, interactive: true);
        weatherCard.Measure(new Size(296, 400));
        Assert(weatherCard.DesiredSize.Height > 0, "Weather card measures cleanly");
        var menuIndex = new StartMenuIndexService(new IconCacheService());
        menuIndex.WarmUpAsync().GetAwaiter().GetResult();
        Assert(menuIndex.IsIndexed, "StartMenuIndexService pre-warms asynchronously");
        var drawerWin = new KinBar.App.Windows.AppDrawerWindow(state.Config, menuIndex, new IconCacheService(), () => {}, _ => {}, () => {});
        drawerWin.Measure(new Size(484, 560));
        Assert(drawerWin.FindName("AlphabetRail") is System.Windows.Controls.StackPanel rail && rail.Children.Count == 27,
            "AppDrawer renders # + A-Z alphabet rail");
        Assert(drawerWin.FindName("FrequentSection") != null && drawerWin.FindName("SmartActionsList") != null,
            "AppDrawer exposes FrequentSection and SmartActionsList");
        Assert(drawerWin.FindName("NewFolderBtn") != null && drawerWin.FindName("CustomFoldersList") != null,
            "AppDrawer exposes custom folder creation button and folder list");
        var placeholder = (System.Windows.Controls.TextBlock)drawerWin.FindName("SearchPlaceholder");
        Assert(!placeholder.Text.Contains("24*18", StringComparison.Ordinal),
            "AppDrawer search placeholder stays clean without calculation examples");
        drawerWin.ForceClose();

        var grouped = StartMenuIndexService.GroupApps(
        [
            new InstalledAppEntry { DisplayName = "Adobe Acrobat", ShortcutPath = "1", FolderName = "" },
            new InstalledAppEntry { DisplayName = "Adobe Distiller", ShortcutPath = "2", FolderName = "" },
            new InstalledAppEntry { DisplayName = "Visual Studio", ShortcutPath = "3", FolderName = "Dev Tools" },
            new InstalledAppEntry { DisplayName = "VS Code", ShortcutPath = "4", FolderName = "Dev Tools" },
            new InstalledAppEntry { DisplayName = "7-Zip", ShortcutPath = "5", FolderName = "" }
        ]);
        Assert(grouped.Count == 3
            && grouped.Any(g => g.IsFolder && g.Name == "Adobe" && g.Apps.Count == 2)
            && grouped.Any(g => g.IsFolder && g.Name == "Dev Tools" && g.Apps.Count == 2)
            && grouped.Any(g => !g.IsFolder && g.Name == "7-Zip"),
            "StartMenuIndexService groups folders and brand prefixes while keeping single apps flat");

        var drawerCapsule = new KinBar.App.Capsules.DrawerWidgetView(_ => {});
        var winX = drawerCapsule.BuildStartContextMenu();
        var winXLabels = winX.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();
        Assert(winXLabels.Contains("Device Manager")
            && winXLabels.Contains("Terminal")
            && winXLabels.Contains("Task Manager")
            && winXLabels.Contains("Settings")
            && winXLabels.Contains("Shut down or sign out")
            && winXLabels.Contains("Desktop"),
            "App Drawer right-click exposes Windows Start (Win+X) options");

        Assert(AppDrawerSmartSearch.TryEvaluateMath("24*18", out string math1) && math1 == "432"
            && AppDrawerSmartSearch.TryEvaluateMath("(10 + 5) * 2", out string math2) && math2 == "30"
            && AppDrawerSmartSearch.TryEvaluateMath("2^10", out string math3) && math3 == "1024"
            && !AppDrawerSmartSearch.TryEvaluateMath("chrome", out _),
            "AppDrawerSmartSearch evaluates math expressions safely");
        Assert(AppDrawerSmartSearch.MatchSettingsShortcuts("bluetooth").Any(s => s.Payload == "ms-settings:bluetooth"),
            "AppDrawerSmartSearch matches Windows Settings shortcuts");

        var devices = SystemVolumeService.GetOutputDevices();
        Assert(devices != null && devices.All(d => d.ToString() == d.Name),
            $"Audio output devices display friendly names ({devices?.Count ?? 0})");

        using var overviewTracker = new WindowTrackerService(Dispatcher.CurrentDispatcher, new IconCacheService());
        var overviewWin = new KinBar.App.Windows.HomeOverviewWindow(
            state.Config, menuIndex, new IconCacheService(), overviewTracker, media, clips, state, () => {}, sampleService);
        overviewWin.Measure(new Size(1440, 900));
        Assert(overviewWin.FindName("TopVitalsText") != null
            && overviewWin.FindName("DesktopStrip") != null
            && overviewWin.FindName("PresetsPanel") != null
            && overviewWin.FindName("WindowsList") != null,
            "HomeOverview exposes vitals, desktop strip, presets, and thumbnail window list");
        overviewWin.ForceClose();

        var card = new KinBar.App.HoverCards.CenterDeckCard(media, clips, state, () => {}, () => {}, () => {}, telemetry: sampleService);
        int banners = 0;
        state.PreviewAlert += _ => banners++;
        state.Config.QuietAlerts = true;
        state.Notify("Network", "Offline");
        Assert(banners == 0, "Quiet mode retains alerts without previews");
        state.Config.QuietAlerts = false;
        state.Notify("Battery", "Low battery");
        Assert(state.Unread == 2, "Alert badge counts new alerts");
        var tabs = (System.Windows.Controls.Panel)card.FindName("Tabs");
        Assert(tabs.Children.Count == 5 && ((FrameworkElement)card.FindName("MediaPanel")).Visibility == Visibility.Collapsed,
            "Dynamic Center opens at rest with five views and no duplicate player");
        var playing = new MediaState { HasSession = true, IsPlaying = true };
        Assert(KinBar.App.HoverCards.CenterDeckCard.OpeningActivity(state, playing) == "Media" &&
            KinBar.App.HoverCards.CenterDeckCard.OpeningActivity(state, playing with { IsPlaying = false }) == "Overview",
            "Playing media leads on opening, paused media leaves the center at rest");
        Assert(state.Unread == 2 && ((System.Windows.Controls.ItemsControl)card.FindName("ClipboardList")).Items.Count == 0,
            "Idle center never opens alerts or previews clipboard contents");
        new ThemeManager { CardTabs = true, GlassOpacity = 22 }.ApplyTheme(ThemePreset.ClearGlass, card.Resources);
        var commandStack = (GlassStack)card.FindName("CommandCards");
        Assert(commandStack.Visibility == Visibility.Visible && commandStack.Selected == 0, "Hub opens at front of Command stack");
        void LayoutCommand()
        {
            card.Measure(new Size(456, double.PositiveInfinity));
            card.Arrange(new Rect(card.DesiredSize));
            card.UpdateLayout();
        }
        LayoutCommand();
        ((System.Windows.Controls.Button)tabs.Children[3]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(commandStack.Selected == 3 && ((FrameworkElement)card.FindName("ClipboardPanel")).Visibility == Visibility.Visible,
            "Clips comes to front in Dynamic Center");
        LayoutCommand();
        Assert(System.Windows.Media.VisualTreeHelper.GetDrawing(commandStack)?.Bounds.Height > 40,
            "Center Command draws a full sheet behind the selected tab");
        foreach (int index in new[] { 0, 1, 2, 3, 0 })
        {
            ((System.Windows.Controls.Button)tabs.Children[index]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            LayoutCommand();
            Assert(commandStack.Selected == index && System.Windows.Media.VisualTreeHelper.GetDrawing(commandStack)?.Bounds.Height > 40,
                $"Command stack remains drawn after switching to tab {index}");
        }
        CaptureStack(card, "command");
        card.Resources["Kin.CardTabs"] = false;
        Assert(commandStack.Visibility == Visibility.Collapsed, "Center Command respects pill preference");
        var alertsCard = new KinBar.App.HoverCards.CenterDeckCard(media, clips, state, () => {}, () => {}, () => {}, initialTab: "Alerts");
        Assert(((FrameworkElement)alertsCard.FindName("AlertsPanel")).Visibility == Visibility.Visible &&
            ((FrameworkElement)alertsCard.FindName("TabBar")).Visibility == Visibility.Visible,
            "Bell opens Alerts with the persistent shortcuts");
        state.Config.QuietAlerts = true;
        state.Refresh();
        var dndBannerCard = new KinBar.App.HoverCards.CenterDeckCard(media, clips, state, () => {}, () => {}, () => {}, initialTab: "Alerts");
        Assert(((FrameworkElement)dndBannerCard.FindName("DndBanner")).Visibility == Visibility.Visible,
            "DND banner stays visible atop Alerts panel when Do Not Disturb is on");
        state.Config.QuietAlerts = false;
        var player = new KinBar.App.HoverCards.CenterDeckCard(media, clips, state, () => {}, () => {}, () => {}, initialTab: "Media");
        Assert(((FrameworkElement)player.FindName("MediaPanel")).Visibility == Visibility.Visible &&
            ((FrameworkElement)player.FindName("TabBar")).Visibility == Visibility.Visible, "Player keeps shortcuts");
        Assert(player.FindName("MediaVolumeSlider") != null
            && player.FindName("MediaOutputCombo") != null
            && player.FindName("MediaAlbumMeta") != null
            && player.FindName("ShuffleBtn") != null
            && player.FindName("RepeatBtn") != null
            && player.FindName("ControlsButton") != null,
            "Media player exposes volume, output device, album metadata, shuffle/repeat, and system controls");
        foreach (System.Windows.Controls.Button tab in tabs.Children)
        {
            Assert(tab.Focusable && tab.IsTabStop && !string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(tab)),
                $"Dynamic Center has a keyboard-accessible {tab.Tag} shortcut");
            tab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            card.Measure(new Size(424, double.PositiveInfinity));
            card.Arrange(new Rect(card.DesiredSize));
            card.UpdateLayout();
            var panel = (FrameworkElement)card.FindName(tab.Tag.ToString() == "Overview" ? "QuickActions" : $"{tab.Tag}Panel");
            Assert(panel.ActualHeight > 0 && panel.Visibility == Visibility.Visible, $"Dynamic Center renders {tab.Tag}");
        }
        state.ToggleFocus();
        Assert(KinBar.App.HoverCards.CenterDeckCard.OpeningActivity(state, playing) == "Focus",
            "An active focus session outranks media on the next opening");
        Assert(((FrameworkElement)card.FindName("AlertsPanel")).Visibility == Visibility.Visible,
            "Starting focus does not replace the open Alerts view");
        Assert(state.Unread == 0 && state.Alerts.Count == 2, "Viewing alerts marks them read without clearing history");
        state.Dismiss(state.Alerts[0]);
        Assert(state.Alerts.Count == 1, "Dismiss one notification");
        state.Dismiss(null);
        Assert(state.Alerts.Count == 0, "Clear notifications");
        Assert(state.Focus != null, "Focus timer starts");
        state.ToggleFocus();
        Assert(state.Focus == null, "Focus timer stops");
    }

    private static void EnsureAppResources()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.Contains("KinPillButtonStyle")) return;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/CoreKin.UI.Tokens;component/Themes/KinGlassStyles.xaml")
        });
        new ThemeManager().ApplyTheme(ThemePreset.FrostedObsidian, app.Resources);
    }

    private static void VerifyResourceCard()
    {
        EnsureAppResources();
        using var telemetry = new SystemStatusService(Dispatcher.CurrentDispatcher);
        using var hardware = new HardwareDetailsService(telemetry);
        var card = new KinBar.App.HoverCards.HardwareMonitorCard(hardware, new ThemeManager(), new KinBarConfig(), ResourceKind.Drives);
        Assert(card.Width <= 340, $"HardwareMonitorCard uses compact width ({card.Width})");
        Assert(card.FindName("ResourceTabs") == null, "Resource diagnostics card has no tab bar");
        var cpuCard = new KinBar.App.HoverCards.HardwareMonitorCard(hardware, new ThemeManager(), new KinBarConfig(), ResourceKind.Cpu);
        Assert(((FrameworkElement)cpuCard.FindName("CpuTabPanel")).Visibility == Visibility.Visible
            && ((FrameworkElement)cpuCard.FindName("RamTabPanel")).Visibility == Visibility.Collapsed
            && ((FrameworkElement)cpuCard.FindName("GpuTabPanel")).Visibility == Visibility.Collapsed
            && ((FrameworkElement)cpuCard.FindName("DrivesTabPanel")).Visibility == Visibility.Collapsed,
            "CPU diagnostics card shows only CPU panel");
        var drives = (System.Windows.Controls.ItemsControl)card.FindName("DrivesList");
        var config = new KinBarConfig { StorageOnBar = true, StorageOnHover = true };
        var pill = new KinBar.App.Capsules.SystemStatusCapsuleView(config, telemetry, _ => {}, () => {}, _ => {});
        Assert(((FrameworkElement)pill.FindName("CpuBlock")).ToolTip == null
            && ((FrameworkElement)pill.FindName("RamBlock")).ToolTip == null
            && ((FrameworkElement)pill.FindName("GpuBlock")).ToolTip == null
            && ((FrameworkElement)pill.FindName("DriveBlock")).ToolTip == null,
            "Resource rings suppress redundant WPF tooltips");
        pill.Measure(new Size(double.PositiveInfinity, 52));
        pill.Arrange(new Rect(pill.DesiredSize));
        pill.UpdateLayout();
        var ready = DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady).Select(x => x.Name[..2]).ToArray();
        card.Refresh();
        Assert(drives.Items.Count == ready.Length, "Drives tab lists every ready fixed drive");
        card.Measure(new Size(396, 540));
        card.Arrange(new Rect(card.DesiredSize));
        card.UpdateLayout();
        var row = drives.ItemContainerGenerator.ContainerFromIndex(0) as System.Windows.Controls.ContentPresenter;
        Assert(row != null && row.ActualHeight > 0, "Resource inspector renders a read-only storage row");
        var ramTop = ResourceConsumersService.SampleTopConsumers(ResourceKind.Ram, null, 5);
        Assert(ramTop.Count > 0, $"Top 5 RAM consumers sampled ({ramTop.Count})");
    }

    private static void VerifyTrayOverflow()
    {
        EnsureAppResources();
        string resolved = WindowsTrayService.ResolveKnownFolderPath(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Demo\App.exe");
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Demo", "App.exe");
        Assert(string.Equals(resolved, expected, StringComparison.OrdinalIgnoreCase),
            $"Known folder path resolved ({resolved})");
        Assert(WindowsTrayService.ResolveKnownFolderPath(@"C:\Tools\App.exe") == @"C:\Tools\App.exe",
            "Plain executable path stays unchanged");

        Assert(WindowsTrayService.IsSystemChromeButton("Start", null)
            && WindowsTrayService.IsSystemChromeButton("Show Hidden Icons", null)
            && WindowsTrayService.IsSystemChromeButton("System Clock", null)
            && WindowsTrayService.IsSystemChromeButton("Quick Settings", null),
            "System chrome buttons are excluded from tray overflow");
        Assert(!WindowsTrayService.IsSystemChromeButton("Discord", "NotifyItemIcon")
            && !WindowsTrayService.IsSystemChromeButton("Steam", null)
            && !WindowsTrayService.IsSystemChromeButton("NVIDIA Broadcast", null),
            "Real tray app buttons pass overflow filter");

        // Synthetic SHELLTRAYDATA parser verification
        byte[] packet = new byte[0x08 + 0x3B8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x00, 4), 0x34753423);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x04, 4), 0); // NIM_ADD
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x00, 4), 0x3B8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x04, 4), 0x1234);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x08, 4), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x0C, 4), 0x0F); // MESSAGE|ICON|TIP|STATE
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x10, 4), 0x8123);
        byte[] tipBytes = System.Text.Encoding.Unicode.GetBytes("Sample Tray\0");
        tipBytes.CopyTo(packet.AsSpan(0x08 + 0x18));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x118, 4), 1); // NIS_HIDDEN
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0x08 + 0x11C, 4), 1);
        Assert(TrayHostService.TryParseShellTrayData(packet, out var parsed)
            && parsed.IconId == 42
            && parsed.CallbackMessage == 0x8123
            && parsed.Tooltip == "Sample Tray"
            && (parsed.State & 1) == 1,
            "SHELLTRAYDATA parser decodes NOTIFYICONDATA32 fields");

        // Live end-to-end Win32 Shell_NotifyIconW round-trip test
        var iconCache = new IconCacheService();
        using var host = new TrayHostService(iconCache) { IncludeSelfForTesting = true };
        host.Start(broadcastOnStart: false);
        Assert(host.IsRunning, "TrayHostService starts hidden Shell_TrayWnd host");

        const uint cbMsg = 0x8000 + 77;
        bool gotRightUp = false;
        using var callbackWin = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("KinBarTrayProbe")
        {
            ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0
        });
        callbackWin.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if ((uint)msg == cbMsg && (l.ToInt64() & 0xFFFF) == 0x0205) // WM_RBUTTONUP
                gotRightUp = true;
            return IntPtr.Zero;
        });

        var nid = new TrayProbeNid
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TrayProbeNid>(),
            hWnd = callbackWin.Handle,
            uID = 9001,
            uFlags = 0x07, // NIF_MESSAGE | NIF_ICON | NIF_TIP
            uCallbackMessage = cbMsg,
            hIcon = System.Drawing.SystemIcons.Information.Handle,
            szTip = "KinBar Live Tray Probe"
        };
        bool added = Shell_NotifyIconW(0, ref nid);
        if (added)
        {
            Thread.Sleep(120);
            var active = host.GetActiveIcons();
            var match = active.FirstOrDefault(i => i.Tooltip == "KinBar Live Tray Probe");
            Assert(match != null, "TrayHostService intercepts live Shell_NotifyIconW NIM_ADD");
            if (match != null)
            {
                Assert(match.Icon != null, "TrayHostService snapshots live frozen HICON bitmap");
                TrayHostService.SendIconClick(match, TrayMouseAction.RightClick, new Point(100, 100));
                var frame = new DispatcherFrame();
                var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                wait.Tick += (_, _) => { wait.Stop(); frame.Continue = false; };
                wait.Start();
                Dispatcher.PushFrame(frame);
                Assert(gotRightUp, "TrayHostService dispatches right-click WM_RBUTTONUP to app");
            }
            Shell_NotifyIconW(2, ref nid); // NIM_DELETE
            Thread.Sleep(80);
            Assert(host.GetActiveIcons().All(i => i.Tooltip != "KinBar Live Tray Probe"),
                "TrayHostService removes icon on NIM_DELETE");
        }
        else
        {
            Console.WriteLine("  [INFO] Shell_NotifyIconW returned false inside sandbox (expected without Explorer tray).");
        }

        var discovery = WindowsTrayService.DiscoverTrayIcons(iconCache, host);
        Assert(discovery.Items != null, $"Tray discovery completed cleanly ({discovery.Items?.Count ?? 0} items)");

        Assert(WindowsTrayService.IsProcessRunning(Environment.ProcessId),
            "IsProcessRunning returns true for current process");
        Assert(!WindowsTrayService.IsProcessRunning(int.MaxValue),
            "IsProcessRunning returns false for invalid PID");

        Assert(string.Equals(
                WindowsTrayService.ExtractImagePathExecutable("\"C:\\Program Files (x86)\\AnyDesk\\AnyDesk.exe\" --service"),
                @"C:\Program Files (x86)\AnyDesk\AnyDesk.exe",
                StringComparison.OrdinalIgnoreCase),
            "ExtractImagePathExecutable parses quoted service ImagePath with args");
        Assert(string.Equals(
                WindowsTrayService.ExtractImagePathExecutable(@"C:\Program Files\Demo\App.exe --run"),
                @"C:\Program Files\Demo\App.exe",
                StringComparison.OrdinalIgnoreCase),
            "ExtractImagePathExecutable parses unquoted service ImagePath with spaces and args");

        var deadIcon = new HostedTrayIcon(
            "dead", IntPtr.Zero, 0, 1, 0x8001, 0, Guid.Empty, "Dead", null, null, false);
        Assert(!TrayHostService.SendIconClick(deadIcon, TrayMouseAction.RightClick),
            "SendIconClick returns false for dead/zero OwnerHwnd");

        bool osdLifecycleOk = false;
        try
        {
            NativeVolumeOsdSuppressor.Start();
            NativeVolumeOsdSuppressor.Stop();
            osdLifecycleOk = true;
        }
        catch { }
        Assert(osdLifecycleOk, "NativeVolumeOsdSuppressor Start/Stop lifecycle completes without throwing");

        var card = new KinBar.App.HoverCards.TrayOverflowCard(iconCache, host, () => { });
        Assert(card.FindName("WindowsTrayButton") == null, "TrayOverflowCard has no Windows Tray button");
        Assert(card.Width <= 185 && card.FindName("FooterText") == null, $"TrayOverflowCard uses compact icon-only layout (width={card.Width})");
        card.ApplyResult(new TrayDiscoveryResult(
            [
                new TrayItemEntry("Discord", "Discord - Connected", @"C:\Discord\Discord.exe", null, false, true, null, null),
                new TrayItemEntry("Steam", "Steam", @"C:\Steam\Steam.exe", null, false, true, null, null)
            ],
            LiveHostedCount: 0,
            FallbackCount: 2));
        card.Measure(new Size(226, 300));
        card.Arrange(new Rect(card.DesiredSize));
        card.UpdateLayout();
        var list = (System.Windows.Controls.ItemsControl)card.FindName("TrayItemsList");
        Assert(list.Items.Count == 2, "TrayOverflowCard renders discovered tray entries");

        using var verifyMedia = new SmtcMediaService();
        using var verifyClip = new ClipboardHistoryService();
        var hub = new KinBar.App.Capsules.CenterHubWidgetView(
            new KinBar.App.Services.CenterState(new KinBarConfig()), verifyMedia, verifyClip,
            _ => { }, () => { }, _ => { }, _ => { }, _ => { });
        Assert(hub.FindName("PrevMediaBtn") != null
            && hub.FindName("PlayPauseMediaBtn") != null
            && hub.FindName("NextMediaBtn") != null
            && hub.FindName("InlineMediaControls") != null,
            "Main Center includes inline media transport controls");
        var utilBtn = (System.Windows.Controls.Button)hub.FindName("UtilityShortcut");
        Assert(System.Windows.Automation.AutomationProperties.GetName(utilBtn) == "KinDesk",
            "Main Center utility slot defaults to KinDesk");

        var clock = new KinBar.App.Capsules.ClockWidgetView(new ThemeManager(), true, _ => { }, () => { }, () => { }, _ => { }, () => { });
        Assert(clock.FindName("TrayOverflowButton") != null, "Clock pill exposes Hidden Icons chevron button");

        var sysMenu = new KinBar.App.HoverCards.SystemPowerMenuCard(() => { }, () => { }, () => { }, () => { }, () => { }, () => { });
        sysMenu.Measure(new Size(276, 400));
        sysMenu.Arrange(new Rect(sysMenu.DesiredSize));
        Assert(sysMenu.FindName("ControlCenterBtn") != null
            && sysMenu.FindName("WinSettingsBtn") != null
            && sysMenu.FindName("PowerLockBtn") != null
            && sysMenu.FindName("PowerSleepBtn") != null
            && sysMenu.FindName("PowerRestartBtn") != null
            && sysMenu.FindName("PowerShutdownBtn") != null,
            "Unified System & Power menu exposes KinBar and Windows PC power controls");
        Assert(((FrameworkElement)sysMenu.FindName("AiMonitorBtn")).Visibility == Visibility.Collapsed,
            "System & Power menu hides AI Monitor button when callback is null");
        var sysMenuWithAi = new KinBar.App.HoverCards.SystemPowerMenuCard(() => { }, () => { }, () => { }, () => { }, () => { }, () => { }, openAiMonitor: () => { });
        Assert(((FrameworkElement)sysMenuWithAi.FindName("AiMonitorBtn")).Visibility == Visibility.Visible,
            "System & Power menu shows AI Monitor button when enabled");

        // CenterDeckCard keeps AiPulseBar visible when AI is enabled even with zero active tools
        var aiOnCfg = new KinBarConfig();
        aiOnCfg.SetWidgetEnabled("ai", true);
        using var aiOnState = new KinBar.App.Services.CenterState(aiOnCfg);
        var deckAiOn = new KinBar.App.HoverCards.CenterDeckCard(verifyMedia, verifyClip, aiOnState, () => { }, () => { }, () => { }, initialTab: "Overview");
        Assert(((FrameworkElement)deckAiOn.FindName("AiPulseBar")).Visibility == Visibility.Visible,
            "CenterDeckCard keeps AiPulseBar visible while idle when AI Monitor is enabled");
        var aiOffCfg = new KinBarConfig();
        aiOffCfg.SetWidgetEnabled("ai", false);
        using var aiOffState = new KinBar.App.Services.CenterState(aiOffCfg);
        var deckAiOff = new KinBar.App.HoverCards.CenterDeckCard(verifyMedia, verifyClip, aiOffState, () => { }, () => { }, () => { }, initialTab: "Overview");
        Assert(((FrameworkElement)deckAiOff.FindName("AiPulseBar")).Visibility == Visibility.Collapsed,
            "CenterDeckCard hides AiPulseBar when AI Monitor is disabled");
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct TrayProbeNid
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref TrayProbeNid lpData);

    private static void VerifyPerformance()
    {
        Assert(PerformanceSampler.BusiestEngine([]) == null, "Unavailable GPU data is distinct from idle");
        Assert(PerformanceSampler.BusiestEngine([("pid_4_luid_a_eng_0", 30), ("pid_8_luid_a_eng_0", 35),
            ("pid_8_luid_b_eng_0", 42), ("pid_4_luid_a_eng_1", 50)]) == 65,
            "GPU sums processes on one engine without combining adapters or engines");
        Assert(PerformanceSampler.BusiestEngine([("pid_1_luid_a_eng_0", 103)]) == 100,
            "GPU reading stays within range");
        using var sampler = new PerformanceSampler();
        sampler.Sample();
        Thread.Sleep(1100);
        var reading = sampler.Sample();
        Console.WriteLine($"  [INFO] {reading}");
        Assert(reading.DiskPercent is null or >= 0 and <= 100 && reading.GpuPercent is null or >= 0 and <= 100,
            "Device percentages are valid or unavailable");
        Assert(reading.ReadKBps is null or >= 0 && reading.WriteKBps is null or >= 0 && reading.VramGb is null or >= 0,
            "Disk rates and dedicated memory are non-negative or unavailable");
    }

    private static void VerifyHardwareDetailsService()
    {
        using var sys = new SystemStatusService(Dispatcher.CurrentDispatcher);
        using var hw = new HardwareDetailsService(sys);
        HardwareDetailsSnapshot snap = hw.SampleDetailedSnapshot();

        Assert(!string.IsNullOrWhiteSpace(snap.CpuName), $"CPU name must be populated (got: {snap.CpuName})");
        Assert(snap.LogicalCores > 0, $"Logical cores must be > 0 (got: {snap.LogicalCores})");
        Assert(snap.RamTotalGb > 0, $"Total RAM must be > 0 (got: {snap.RamTotalGb:F1} GB)");
        Assert(snap.Drives.Count > 0, $"At least one fixed drive expected (got: {snap.Drives.Count})");
        Console.WriteLine($"  [INFO] Hardware: {snap.CpuName} | {snap.RamTotalGb:F1} GB RAM | GPU: {snap.Gpus.FirstOrDefault()?.Name} | Drives: {snap.Drives.Count}");
    }

    private static void VerifyCreativeUpgrades()
    {
        var defaults = LayoutPersistenceService.CreateDefaultConfig();
        Assert(!defaults.CircadianGlass, "Default CircadianGlass must be FALSE");
        Assert(!defaults.PanelTilt, "Default PanelTilt must be FALSE (crisp 2D depth default)");

        var (_, _, morning) = ThemeManager.ComputeCircadianPalette(new DateTime(2026, 12, 29, 8, 30, 0));
        var (_, _, day) = ThemeManager.ComputeCircadianPalette(new DateTime(2026, 12, 29, 14, 0, 0));
        var (duskAccent, _, dusk) = ThemeManager.ComputeCircadianPalette(new DateTime(2026, 12, 29, 18, 30, 0));
        var (_, _, midnight) = ThemeManager.ComputeCircadianPalette(new DateTime(2026, 12, 29, 23, 30, 0));
        Assert(morning == "Morning" && day == "Day" && dusk == "Dusk" && midnight == "Midnight",
            $"Circadian phases must resolve cleanly ({morning}/{day}/{dusk}/{midnight})");
        Assert(duskAccent.R > duskAccent.B, "Dusk palette should carry a warm horizon tint");

        var wb = new System.Windows.Media.Imaging.WriteableBitmap(8, 8, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
        byte[] px = new byte[8 * 8 * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = 220;     // B
            px[i + 1] = 100; // G
            px[i + 2] = 240; // R
            px[i + 3] = 255; // A
        }
        wb.WritePixels(new Int32Rect(0, 0, 8, 8), px, 8 * 4, 0);
        wb.Freeze();
        var sampled = WallpaperAccentSampler.SampleBitmapAccent(wb);
        Assert(sampled.HasValue, "SampleBitmapAccent must extract an accent from valid album art bitmap");

        VolumeSnapshot? vol = SystemVolumeService.GetVolume();
        Assert(vol is null || (vol.Value.Percent is >= 0 and <= 100),
            $"SystemVolumeService.GetVolume() returned safe result ({vol?.Percent}%)");

        WindowsQuickState quickState = WindowsQuickControlsService.GetQuickStateAsync().GetAwaiter().GetResult();
        Assert(!string.IsNullOrWhiteSpace(quickState.NetworkLabel),
            $"WindowsQuickControlsService resolved network safely ({quickState.NetworkLabel}, WiFi={quickState.WifiAvailable}, BT={quickState.BluetoothAvailable})");

        using var quickCenter = new KinBar.App.Services.CenterState(new KinBarConfig());
        var quickCard = new KinBar.App.HoverCards.QuickControlsCard(
            new KinBarConfig(), quickCenter, new ThemeManager(), () => { }, () => { }, () => { });
        quickCard.Measure(new Size(328, double.PositiveInfinity));
        Assert(quickCard.DesiredSize.Height > 0, "QuickControlsCard renders on-bar quick controls cleanly");

        var sessions = SystemVolumeService.GetActiveAudioSessions();
        Assert(sessions is not null, $"SystemVolumeService.GetActiveAudioSessions() succeeded ({sessions?.Count} sessions)");

        var tm = new ThemeManager { GlassOpacity = 32, GlassAccent = "#7CF2C8", CircadianGlass = true };
        tm.ApplyTheme(ThemePreset.PremiumGlass);
        string exportedJson = tm.ExportThemeJson(ThemePreset.PremiumGlass);
        bool parsedOk = ThemeManager.TryParseThemeJson(exportedJson, out var dto);
        Assert(parsedOk && dto is not null && dto.GlassOpacity == 32 && dto.GlassAccent == "#7CF2C8",
            "Theme JSON export/import round-trips cleanly");

        string notesPath = Path.Combine(Path.GetTempPath(), $"kinbar-notes-{Guid.NewGuid():N}", "notes.json");
        try
        {
            var notes = new QuickNotesService(notesPath);
            var added = notes.Add("Polish glass");
            notes.ToggleDone(added.Id);
            var reloadedNotes = new QuickNotesService(notesPath);
            Assert(reloadedNotes.Items.Count == 1 && reloadedNotes.Items[0].IsDone,
                "QuickNotesService persists notes and completion state");
            reloadedNotes.ClearCompleted();
            Assert(reloadedNotes.Items.Count == 0, "QuickNotesService clears completed notes");
        }
        finally
        {
            string? ndir = Path.GetDirectoryName(notesPath);
            if (!string.IsNullOrEmpty(ndir) && Directory.Exists(ndir)) Directory.Delete(ndir, recursive: true);
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"kinbar-creative-{Guid.NewGuid():N}", "config.json");
        try
        {
            var svc = new LayoutPersistenceService(tempPath);
            var cfg = svc.Load();
            cfg.CircadianGlass = true;
            cfg.PanelTilt = true;
            svc.Save(cfg);
            var reloaded = svc.Load();
            Assert(reloaded.CircadianGlass && reloaded.PanelTilt, "CircadianGlass and PanelTilt must round-trip in JSON");
        }
        finally
        {
            string? dir = Path.GetDirectoryName(tempPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static void VerifyCorinOptInBridge()
    {
        string testPipe = $"CoreKin.KinBar.Verify.{Guid.NewGuid():N}";
        using var bridge = new CorinBridgeService(testPipe);

        Assert(!bridge.IsEnabled, "CorinBridgeService must start disabled");
        Assert(bridge.CurrentStatus.State == CorinConnectionState.Disabled, "Initial Corin state must be Disabled");

        bridge.SetEnabled(true);
        Assert(bridge.IsEnabled, "CorinBridgeService should report enabled");
        Assert(bridge.CurrentStatus.State == CorinConnectionState.Listening, "Enabled Corin bridge should transition to Listening");

        bridge.SetEnabled(false);
        Assert(!bridge.IsEnabled, "CorinBridgeService should disable cleanly");
        Assert(bridge.CurrentStatus.State == CorinConnectionState.Disabled, "Disabled Corin bridge should transition to Disabled");
    }

    private static void VerifyKinDeckShortcuts()
    {
        string root = Directory.CreateTempSubdirectory("KinDeck-shortcuts-").FullName;
        try
        {
            string barDir = Directory.CreateDirectory(Path.Combine(root, "bar")).FullName;
            string deckDir = Path.Combine(root, "Programs", "KinDeck");
            string? Locate() => KinDeckAccess.FindExecutable(barDir, root);
            string Place(string directory)
            {
                string exe = Path.Combine(Directory.CreateDirectory(directory).FullName, "KinDeck.App.exe");
                File.WriteAllText(exe, "test fixture");
                return exe;
            }

            Assert(Locate() == null && !KinDeckAccess.CanSend(null), "Standalone KinBar needs no KinDeck installation");
            Assert(Place(Path.Combine(deckDir, "Standalone")) == Locate(), "Legacy standalone KinDeck is discoverable");
            Assert(Place(Path.Combine(deckDir, "KinBridge")) == Locate(), "Legacy managed KinDeck is discoverable");
            Assert(Place(deckDir) == Locate(), "Current KinDeck install takes priority over legacy folders");
            Assert(Place(barDir) == Locate(), "An adjacent portable KinDeck takes priority");

            string layout = Path.Combine(root, "fences.json");
            File.WriteAllText(layout, """
                {"fences":[
                    {"Id":"single","Title":"Games"},
                    {"id":"portal","title":"Files","portalFolderPath":"Downloads"},
                    {"id":"multi","title":"Studio","activeTabIndex":1,"tabs":[{"portalFolderPath":"Art"},{}]},
                    {"id":"hidden","title":"Work","activeTabIndex":1,"tabs":[{},{"portalFolderPath":"Docs"}]}
                ]}
                """);
            Assert(KinDeckAccess.ReadDestinations(layout).SequenceEqual([("single", "Games"), ("multi", "Studio")]),
                "Shortcut destinations exclude folder portals and check the active tab of multi-tab fences");
            File.WriteAllText(layout, "{");
            Assert(KinDeckAccess.ReadDestinations(layout).Count == 0 && File.ReadAllText(layout) == "{",
                "An unreadable KinDeck layout is left intact");

            string prefix = $"CoreKin.Shortcuts.Test.{Guid.NewGuid():N}";
            using var bar = new KinBridge.KinBridgeNode("kinbar", "KinBar", "1", baseDirectory: root, pipePrefix: prefix);
            var item = new KinBridge.KinFenceAddItemPayload("studio", "Notes", "Notes.exe", "--new");
            var absent = KinDeckAccess.SendShortcutAsync(bar, item, () => false).GetAwaiter().GetResult();
            Assert(absent == KinDeckAccess.SendResult.Unavailable, "Failed KinDeck launch cannot report a successful send");
            using (var old = new KinBridge.KinBridgeNode("kindeck", "KinDeck", "1", ["fences.manage"],
                baseDirectory: root, pipePrefix: prefix))
            {
                old.Start();
                var unsupported = KinDeckAccess.SendShortcutAsync(bar, item, () => throw new InvalidOperationException())
                    .GetAwaiter().GetResult();
                Assert(!KinDeckAccess.CanSend(bar) && unsupported == KinDeckAccess.SendResult.Unsupported,
                    "An older running KinDeck cannot be sent an unsupported shortcut command");
            }

            using var deck = new KinBridge.KinBridgeNode("kindeck", "KinDeck", "2", ["fences.add-item"],
                baseDirectory: root, pipePrefix: prefix);
            using var received = new AutoResetEvent(false);
            KinBridge.KinFenceAddItemPayload? delivered = null;
            deck.MessageReceived += (_, message) =>
            {
                if (message.Topic != KinBridge.KinBridgeTopics.FencesAddItem) return;
                delivered = KinBridge.KinBridgeNode.DeserializePayload<KinBridge.KinFenceAddItemPayload>(message);
                received.Set();
            };
            int launches = 0;
            bool Launch() { launches++; deck.Start(); return true; }
            var sent = KinDeckAccess.SendShortcutAsync(bar, item, Launch).GetAwaiter().GetResult();
            Assert(sent == KinDeckAccess.SendResult.Sent && received.WaitOne(3000) && delivered == item && launches == 1,
                "KinBar starts a stopped KinDeck and delivers the fence ID and shortcut arguments");
            var create = item with { TargetFenceId = null, NewFenceTitle = "Notes" };
            sent = KinDeckAccess.SendShortcutAsync(bar, create, Launch).GetAwaiter().GetResult();
            Assert(KinDeckAccess.CanSend(bar) && sent == KinDeckAccess.SendResult.Sent && received.WaitOne(3000) &&
                delivered == create && launches == 1, "A running KinDeck receives a new fence request without relaunch");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void VerifyKinDeckShellAndMoves()
    {
        const string recycleRaw = "::" + KinDeck.App.Services.DesktopShellHelper.RecycleBinClsid;
        const string recycleShell = "shell:::" + KinDeck.App.Services.DesktopShellHelper.RecycleBinClsid;
        const string thisPcShell = "shell:::" + KinDeck.App.Services.DesktopShellHelper.ThisPcClsid;

        Assert(KinDeck.App.Services.DesktopShellHelper.IsVirtualShellPath(recycleRaw)
            && KinDeck.App.Services.DesktopShellHelper.IsVirtualShellPath(recycleShell)
            && !KinDeck.App.Services.DesktopShellHelper.IsVirtualShellPath(@"C:\Windows\notepad.exe"),
            "IsVirtualShellPath detects Recycle Bin shell paths and ignores plain file paths");
        Assert(string.Equals(
                KinDeck.App.Services.DesktopShellHelper.NormalizeShellPath(recycleRaw),
                recycleShell,
                StringComparison.OrdinalIgnoreCase),
            "NormalizeShellPath converts ::{CLSID} to shell:::{CLSID}");
        Assert(string.Equals(
                KinDeck.App.Services.DesktopShellHelper.ExtractClsidFromShellPath(recycleRaw),
                KinDeck.App.Services.DesktopShellHelper.RecycleBinClsid,
                StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                KinDeck.App.Services.DesktopShellHelper.ExtractClsidFromShellPath(thisPcShell),
                KinDeck.App.Services.DesktopShellHelper.ThisPcClsid,
                StringComparison.OrdinalIgnoreCase)
            && KinDeck.App.Services.DesktopShellHelper.ExtractClsidFromShellPath("shell:::{00000000-0000-0000-0000-000000000000}") == null,
            "ExtractClsidFromShellPath returns only whitelisted desktop system CLSIDs");

        string tempDir = Directory.CreateTempSubdirectory("KinDeck-shell-").FullName;
        try
        {
            bool created = KinDeck.App.Services.DesktopShellHelper.TryCreateShellShortcut(
                recycleShell, tempDir, "Recycle Bin", out string lnkPath);
            Assert(created && File.Exists(lnkPath),
                $"TryCreateShellShortcut creates Recycle Bin .lnk ({lnkPath})");
            if (created)
            {
                string? extracted = KinDeck.App.Services.DesktopShellHelper.TryExtractDesktopClsid(lnkPath);
                Assert(string.Equals(extracted, KinDeck.App.Services.DesktopShellHelper.RecycleBinClsid, StringComparison.OrdinalIgnoreCase),
                    $"TryExtractDesktopClsid round-trips Recycle Bin .lnk ({extracted})");
            }

            var icon = KinDeck.App.Services.DesktopShellHelper.ExtractShellItemIcon(recycleShell);
            Assert(icon is not null && icon.IsFrozen,
                "ExtractShellItemIcon returns a frozen BitmapSource for Recycle Bin");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void VerifyKinBridgeAndKinDeck()
    {
        EnsureAppResources();
        string tempDir = Path.Combine(Path.GetTempPath(), $"kinbridge-verify-{Guid.NewGuid():N}");
        string pipePrefix = $"CoreKin.KinBridge.Test.{Guid.NewGuid():N}";
        try
        {
            using var barNode = new KinBridge.KinBridgeNode(
                KinBridge.KinBridgeAppIds.KinBar,
                "KinBar",
                "0.5.2",
                ["theme.publish", "fences.control"],
                baseDirectory: tempDir,
                pipePrefix: pipePrefix);
            using var deckNode = new KinBridge.KinBridgeNode(
                KinBridge.KinBridgeAppIds.KinDeck,
                "KinDeck",
                "0.5.2",
                ["fences.manage", "theme.receive"],
                baseDirectory: tempDir,
                pipePrefix: pipePrefix);

            KinBridge.KinSharedThemeState? receivedTheme = null;
            bool receivedToggle = false;
            var themeEvent = new ManualResetEventSlim(false);
            var toggleEvent = new ManualResetEventSlim(false);

            deckNode.MessageReceived += (_, msg) =>
            {
                if (msg.Topic == KinBridge.KinBridgeTopics.ThemeSync)
                {
                    receivedTheme = KinBridge.KinBridgeNode.DeserializePayload<KinBridge.KinSharedThemeState>(msg);
                    themeEvent.Set();
                }
                else if (msg.Topic == KinBridge.KinBridgeTopics.FencesToggle)
                {
                    receivedToggle = true;
                    toggleEvent.Set();
                }
            };

            barNode.Start();
            deckNode.Start();

            var peers = barNode.DiscoverPeers();
            Assert(peers.Any(p => p.AppId == KinBridge.KinBridgeAppIds.KinDeck), "KinBridge discovers live KinDeck peer manifest");

            var theme = new KinBridge.KinSharedThemeState(
                ActiveTheme: "PremiumGlass",
                GlassOpacity: 18,
                GlassAccent: "#A88BFF",
                WallpaperEdges: true,
                ReactiveLight: true,
                CircadianGlass: false,
                UpdatedByApp: KinBridge.KinBridgeAppIds.KinBar,
                UpdatedUtc: DateTimeOffset.UtcNow);

            barNode.PublishSharedThemeAsync(theme).GetAwaiter().GetResult();
            var loadedTheme = deckNode.LoadSharedTheme();
            Assert(loadedTheme != null && loadedTheme.GlassAccent == "#A88BFF" && loadedTheme.GlassOpacity == 18,
                "KinBridge shared-theme.json round-trips cleanly");

            bool themeArrived = themeEvent.Wait(TimeSpan.FromSeconds(3));
            Assert(themeArrived && receivedTheme?.GlassAccent == "#A88BFF",
                "KinBridge delivers theme.sync over live local named pipe");

            bool sentToggle = barNode.SendAsync(KinBridge.KinBridgeAppIds.KinDeck, KinBridge.KinBridgeTopics.FencesToggle).GetAwaiter().GetResult();
            bool toggleArrived = toggleEvent.Wait(TimeSpan.FromSeconds(3));
            Assert(sentToggle && toggleArrived && receivedToggle,
                "KinBridge delivers fences.toggle over live local named pipe");

            // KinDeck persistence round-trip
            string fencesPath = Path.Combine(tempDir, "fences.json");
            var deckPersist = new KinDeck.App.Services.KinDeckPersistenceService(fencesPath);
            var cfg = deckPersist.Load();
            Assert(cfg.Fences.Count >= 2, "KinDeck seeds default starter fences");

            var customFence = new KinDeck.App.Models.FenceConfig
            {
                Title = "Games",
                Left = 100,
                Top = 120,
                Width = 360,
                Height = 260,
                IsRolledUp = true,
                IsLocked = true,
                PortalFolderPath = tempDir,
                AccentHex = "#80E6FF",
                Items = [new KinDeck.App.Models.FenceItemEntry { Label = "Demo", TargetPath = @"C:\Windows\notepad.exe" }]
            };
            cfg.Fences.Add(customFence);
            deckPersist.Save(cfg);

            var reloaded = deckPersist.Load();
            var found = reloaded.Fences.FirstOrDefault(f => f.Title == "Games");
            Assert(found != null && found.IsRolledUp && found.IsLocked && found.PortalFolderPath == tempDir && found.Items.Count == 1,
                "KinDeckPersistenceService round-trips custom fences, portal path, and state");

            // FenceWindow WPF instantiation, measure, roll-up collapse & expand
            var winCfg = new KinDeck.App.Models.FenceConfig
            {
                Title = "Prototype",
                Width = 316,
                Height = 236,
                IsRolledUp = false,
                Items = [new KinDeck.App.Models.FenceItemEntry { Label = "Notepad", TargetPath = @"C:\Windows\notepad.exe" }]
            };
            var fenceWin = new KinDeck.App.Windows.FenceWindow(
                winCfg,
                () => true,
                () => 12,
                () => { },
                () => { },
                () => { },
                () => true,
                () => { },
                () => true,
                () => { },
                _ => [],
                _ => { });
            Assert(fenceWin.AllowsTransparency, "FenceWindow uses layered transparency with no DWM corner ears");
            var fenceFrame = (FrameworkElement)fenceWin.FindName("FenceFrame");
            fenceFrame.Measure(new Size(316, 236));
            Assert(fenceWin.Width >= 200 && fenceWin.Height == 236 && fenceFrame.DesiredSize.Height > 0,
                "FenceWindow instantiates and measures cleanly");

            // Snapshot rotation & undo history (max 3 newest-first, identical save skipped)
            string snapDir = Path.Combine(tempDir, "snaps");
            var snapPersist = new KinDeck.App.Services.KinDeckPersistenceService(Path.Combine(snapDir, "fences.json"));
            var s0 = new KinDeck.App.Models.KinDeckConfig { Fences = [new KinDeck.App.Models.FenceConfig { Title = "S0" }] };
            snapPersist.Save(s0);
            snapPersist.Save(new KinDeck.App.Models.KinDeckConfig { Fences = [new KinDeck.App.Models.FenceConfig { Title = "S1" }] });
            snapPersist.Save(new KinDeck.App.Models.KinDeckConfig { Fences = [new KinDeck.App.Models.FenceConfig { Title = "S2" }] });
            var s3 = new KinDeck.App.Models.KinDeckConfig { Fences = [new KinDeck.App.Models.FenceConfig { Title = "S3" }] };
            snapPersist.Save(s3);
            snapPersist.Save(s3);
            var snapList = snapPersist.ListSnapshots();
            Assert(snapList.Count == 3, $"KinDeck retains up to 3 layout snapshots ({snapList.Count})");
            var u1 = snapPersist.RestoreSnapshot(1);
            var u2 = snapPersist.RestoreSnapshot(1);
            var u3 = snapPersist.RestoreSnapshot(1);
            Assert(u1?.Fences[0].Title == "S2" && u2?.Fences[0].Title == "S1" && u3?.Fences[0].Title == "S0",
                "Consecutive Undo restores snapshots newest-first (S2 -> S1 -> S0)");
            Assert(snapPersist.ListSnapshots().Count == 0, "All snapshots consumed after 3 consecutive undos");

            new ThemeManager { CardTabs = true, GlassOpacity = 22 }.ApplyTheme(ThemePreset.ClearGlass, fenceWin.Resources);
            winCfg.Tabs.Add(new KinDeck.App.Models.FenceTabConfig { Title = "Launchers" });
            fenceWin.SetAppearance(18, true, true);
            var cards = (FrameworkElement)fenceWin.FindName("Cards");
            var frame = (System.Windows.Controls.Border)fenceFrame;
            Assert(cards.Visibility == Visibility.Collapsed && frame.CornerRadius.TopLeft == 18,
                "Single-tab fence uses studio shape without a stack");
            winCfg.Tabs.Add(new KinDeck.App.Models.FenceTabConfig { Title = "Software" });
            fenceWin.ApplyRollUpState();
            fenceFrame.Measure(new Size(316, 236));
            Assert(cards.Visibility == Visibility.Visible, "Card Stack appears for multiple tabs");
            fenceFrame.Arrange(new Rect(0, 0, 316, 236));
            fenceFrame.UpdateLayout();
            Assert(System.Windows.Media.VisualTreeHelper.GetDrawing(cards)?.Bounds.Height > 40,
                "Fence draws the glass outline after arranging its headers");
            CaptureStack(fenceFrame, "fence");
            winCfg.ActiveTabIndex = 1;
            fenceWin.ApplyRollUpState();
            Assert(cards.Visibility == Visibility.Visible && winCfg.Tabs[winCfg.ActiveTabIndex].Title == "Software",
                "Stack stays visible after switching to Software");
            winCfg.RadiusOverride = 0;
            winCfg.CardTabsOverride = false;
            fenceWin.ApplyRollUpState();
            Assert(cards.Visibility == Visibility.Collapsed && frame.CornerRadius.TopLeft == 0,
                "Square and pill overrides take priority over Clear Glass");
            winCfg.RadiusOverride = null;
            winCfg.CardTabsOverride = null;
            winCfg.IsRolledUp = true;
            fenceWin.ApplyRollUpState();
            Assert(fenceWin.Height <= 42, $"FenceWindow collapses cleanly on roll-up ({fenceWin.Height})");

            winCfg.IsRolledUp = false;
            fenceWin.ApplyRollUpState();
            Assert(fenceWin.Height == 236, $"FenceWindow restores saved height on expand ({fenceWin.Height})");

            for (int cycle = 0; cycle < 3; cycle++)
            {
                foreach (bool rolled in new[] { true, false })
                {
                    winCfg.IsRolledUp = rolled;
                    fenceWin.ApplyRollUpState();
                    fenceFrame.Measure(new Size(316, fenceWin.Height));
                    fenceFrame.Arrange(new Rect(0, 0, 316, fenceWin.Height));
                    fenceFrame.UpdateLayout();
                }
                Assert(System.Windows.Media.VisualTreeHelper.GetDrawing(cards)?.Bounds.Height > 40,
                    $"Fence stack redraws after roll-up cycle {cycle + 1}");
            }
            CaptureStack(fenceFrame, "expanded");
            fenceWin.ForceClose();

            // KinBridge power mode persistence & SystemPowerProfile checks
            var powerNode = new KinBridge.KinBridgeNode("powertest", "Power Test", "1.0.2", baseDirectory: Path.Combine(tempDir, "power"));
            var pm = new KinBridge.KinPowerModeState(true, false, true, true, true, DateTimeOffset.UtcNow);
            powerNode.PublishPowerModeAsync(pm).GetAwaiter().GetResult();
            var pmLoaded = powerNode.LoadPowerMode();
            Assert(pmLoaded != null && pmLoaded.GamingModeForced && pmLoaded.LowRamMode && pmLoaded.LowRamExplicit,
                "KinBridge power-mode.json round-trips cleanly");
            Assert(KinBridge.SystemPowerProfile.GetTotalMemoryGb() > 0, "SystemPowerProfile detects system RAM");
            Assert(KinBridge.SystemPowerProfile.IsBatterySaverActive(new(false, true, false, false, false, DateTimeOffset.UtcNow)) &&
                   !KinBridge.SystemPowerProfile.IsBatterySaverActive(new(false, false, false, false, false, DateTimeOffset.UtcNow)),
                "IsBatterySaverActive respects forced/auto settings");
            Assert(KinBridge.SystemPowerProfile.IsLowRamActive(new(true, false, false, true, true, DateTimeOffset.UtcNow)) &&
                   !KinBridge.SystemPowerProfile.IsLowRamActive(new(true, false, false, false, true, DateTimeOffset.UtcNow)),
                "IsLowRamActive respects explicit override");
            powerNode.Dispose();

            // Telemetry interval & clipboard low-RAM cap checks
            using var statusSvc = new SystemStatusService(Dispatcher.CurrentDispatcher);
            statusSvc.SetInterval(TimeSpan.FromSeconds(5));
            Assert(statusSvc.SampleInterval == TimeSpan.FromSeconds(5), "SystemStatusService updates sample interval");
            using var clipCap = new ClipboardHistoryService();
            for (int i = 0; i < 12; i++) clipCap.RecordText($"Clip entry {i}");
            clipCap.SetMaxEntries(8);
            Assert(clipCap.Entries.Count == 8 && clipCap.MaxEntryLimit == 8, "ClipboardHistoryService trims to low-RAM cap");

            // Smooth fence snapping: true work.Top = 0 clamp & bypassSnap check
            var aboveTop = new KinDeck.App.Services.DesktopLayerHelper.RECT { Left = 100, Top = -25, Right = 400, Bottom = 175 };
            var (clampedTopRect, _) = KinDeck.App.Services.DesktopLayerHelper.ComputeSnappedBounds(IntPtr.Zero, aboveTop, [], bypassSnap: false);
            Assert(clampedTopRect.Top == 0, $"Fence drag clamps cleanly to true monitor top ({clampedTopRect.Top})");
            var altRect = new KinDeck.App.Services.DesktopLayerHelper.RECT { Left = 4, Top = 4, Right = 304, Bottom = 204 };
            var (unsnappedRect, unsnappedState) = KinDeck.App.Services.DesktopLayerHelper.ComputeSnappedBounds(IntPtr.Zero, altRect, [], bypassSnap: true);
            Assert(unsnappedRect.Left == 4 && unsnappedRect.Top == 4 && unsnappedState.ScreenEdges == KinDeck.App.Services.DesktopLayerHelper.SnapEdges.None,
                "Alt bypass disables fence magnetic snapping");

            // KinDeck resize measurement & sibling size-matching checks
            var resizeSiblings = new List<(string Title, double Width, double Height)> { ("Quick Launch", 340, 260) };
            var startBounds = new Rect(100, 100, 300, 220);
            var matched = KinDeck.App.Services.DesktopLayerHelper.ComputeResizedBounds(
                startBounds, dx: 35, dy: 44, resizeTag: "BR", minWidth: 200, minHeight: 120,
                siblings: resizeSiblings, bypassSnap: false);
            Assert(matched.MatchedWidth && matched.MatchedHeight && matched.Width == 340 && matched.Height == 260 &&
                   matched.WidthMatchTitle == "Quick Launch" && matched.HeightMatchTitle == "Quick Launch",
                $"Fence resize snaps width/height to sibling within 8 DIPs ({matched.Width}x{matched.Height})");
            var bypassed = KinDeck.App.Services.DesktopLayerHelper.ComputeResizedBounds(
                startBounds, dx: 35, dy: 44, resizeTag: "BR", minWidth: 200, minHeight: 120,
                siblings: resizeSiblings, bypassSnap: true);
            Assert(!bypassed.MatchedWidth && !bypassed.MatchedHeight && bypassed.Width == 335 && bypassed.Height == 264,
                $"Alt bypass disables fence resize sibling matching ({bypassed.Width}x{bypassed.Height})");
            var floored = KinDeck.App.Services.DesktopLayerHelper.ComputeResizedBounds(
                startBounds, dx: -250, dy: -200, resizeTag: "BR", minWidth: 200, minHeight: 120,
                siblings: resizeSiblings, bypassSnap: false);
            Assert(floored.Width == 200 && floored.Height == 120,
                $"Fence resize enforces minimum dimensions ({floored.Width}x{floored.Height})");

            // AI pill default OFF + Schema v2 -> v3 migration check
            var freshAiCfg = LayoutPersistenceService.CreateDefaultConfig();
            Assert(freshAiCfg.SchemaVersion == 3 && !freshAiCfg.IsWidgetEnabled("ai"),
                $"Fresh config defaults AI pill OFF at SchemaVersion 3 (v{freshAiCfg.SchemaVersion}, ai={freshAiCfg.IsWidgetEnabled("ai")})");
            string aiMigratePath = Path.Combine(tempDir, "ai-migrate-config.json");
            File.WriteAllText(aiMigratePath, "{\"SchemaVersion\":2,\"HasImportedWindowsTaskbar\":true,\"EnabledWidgets\":{\"ai\":true,\"clock\":true}}");
            var aiSvc = new LayoutPersistenceService(aiMigratePath);
            var migratedAi = aiSvc.Load();
            Assert(migratedAi.SchemaVersion == 3 && !migratedAi.IsWidgetEnabled("ai"),
                "Schema v2 -> v3 migration disables AI pill by default");
            migratedAi.SetWidgetEnabled("ai", true);
            aiSvc.Save(migratedAi);
            var persistedAi = aiSvc.Load();
            Assert(persistedAi.IsWidgetEnabled("ai"),
                "AI pill toggle persists ON after Schema v3 migration");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowRgnBox(IntPtr hwnd, out KinBar.Core.Interop.NativeMethods.RECT rect);

    private static void VerifyNativeGlass(Application app)
    {
        var oldMode = app.ShutdownMode;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        new ThemeManager { StudioRadius = 24, GlassOpacity = 22 }.ApplyTheme(ThemePreset.ClearGlass, app.Resources);
        var window = new KinBar.App.Windows.CapsuleWindow("test", "Glass test",
            new System.Windows.Controls.Border { Width = 180 }) { Left = -30000, Top = -30000 };
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var frame = (FrameworkElement)window.FindName("ShellBorder");
            var region = GetWindowRgnBox(window.Hwnd, out _);
            Assert(window.AllowsTransparency && region == 0,
                $"Layered KinBar capsule uses per-pixel alpha without a native region ({region})");
            Assert(((System.Windows.Controls.Border)frame).CornerRadius.TopLeft == 24,
                "Clear Glass KinBar applies StudioRadius 24");
            CaptureStack(frame, "kinbar");
            window.Hide();
            window.Show();
            window.MovePhysical(-29000, -29000);
            typeof(KinBar.App.Windows.GlassFrame)
                .GetMethod("UpdateTint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(frame, [window.Hwnd, 0x10101B2Bu]);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert(GetWindowRgnBox(window.Hwnd, out _) == 0, "Layered KinBar stays free of native clipping after docking and retinting");

            var hover = new KinBar.App.Windows.HoverDeckWindow(nativePreview: false, layered: true)
            {
                SizeToContent = SizeToContent.Manual, Width = 490, Height = 510,
                Opacity = 0, Left = -30000, Top = -30000
            };
            try
            {
                hover.Show();
                hover.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert(hover.AllowsTransparency && GetWindowRgnBox(hover.Hwnd, out _) == 0,
                    "Layered Prism/hover host uses per-pixel alpha without a native region");
                hover.Hide();
                hover.Height = 370;
                hover.Show();
                hover.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert(hover.AllowsTransparency && GetWindowRgnBox(hover.Hwnd, out _) == 0,
                    "Layered Prism/hover host stays free of native region after reopening and resizing");
            }
            finally { hover.Close(); }

            var previewDeck = new KinBar.App.Windows.HoverDeckWindow(nativePreview: true, layered: false);
            try
            {
                var cardBorder = (System.Windows.Controls.Border)previewDeck.FindName("CardBorder");
                Assert(cardBorder.CornerRadius.TopLeft == 8,
                    "Native thumbnail preview host matches Windows 11 8px corner radius");
            }
            finally { previewDeck.Close(); }

            // Right-side tilted HoverDeckWindow with WallpaperEdges enabled must not throw PointToScreen exception
            // and must auto-resize cleanly when async content expands inside Viewport2DVisual3D
            new ThemeManager { WallpaperEdges = true, GlassOpacity = 35 }.ApplyTheme(ThemePreset.RoseQuartz, app.Resources);
            var tiltedDeck = new KinBar.App.Windows.HoverDeckWindow(nativePreview: false, usePanelTilt: () => true, layered: true);
            try
            {
                var rightAnchor = new KinBar.Core.Interop.NativeMethods.RECT { Left = 1500, Top = 1020, Right = 1700, Bottom = 1070 };
                var dynamicContent = new System.Windows.Controls.StackPanel { Width = 180 };
                dynamicContent.Children.Add(new System.Windows.Controls.Border { Height = 40 });
                bool tiltOk = true;
                double initialH = 0;
                double expandedH = 0;
                double popoverRadius = 99;
                try
                {
                    tiltedDeck.ShowCard(dynamicContent, rightAnchor, DockEdge.Bottom);
                    tiltedDeck.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    initialH = tiltedDeck.ActualHeight;
                    popoverRadius = ((System.Windows.Controls.Border)tiltedDeck.FindName("CardBorder")).CornerRadius.TopLeft;
                    for (int r = 0; r < 5; r++)
                        dynamicContent.Children.Add(new System.Windows.Controls.Border { Height = 32 });
                    tiltedDeck.UpdateLayout();
                    tiltedDeck.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    expandedH = tiltedDeck.ActualHeight;
                }
                catch (Exception ex)
                {
                    tiltOk = false;
                    Console.WriteLine($"  [ERR] Tilted HoverDeck exception: {ex.Message}");
                }
                Assert(tiltOk && tiltedDeck.IsVisible,
                    "Tilted layered HoverDeck renders cleanly with WallpaperEdges on right-side pill");
                Assert(tiltOk && expandedH >= initialH + 120,
                    $"Tilted HoverDeck auto-resizes with async content ({initialH:0} -> {expandedH:0})");
                Assert(tiltOk && popoverRadius <= 16,
                    $"Compact layered popover caps corner radius at 16px ({popoverRadius:0})");
            }
            finally { tiltedDeck.Close(); }
            app.Resources["Kin.CapsuleCornerRadius"] = new CornerRadius(0);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert(((System.Windows.Controls.Border)frame).CornerRadius.TopLeft == 0,
                "Square KinBar applies zero corner radius");
        }
        finally
        {
            window.Close();
            app.ShutdownMode = oldMode;
        }
    }

    private static void VerifySecurityAndFeatureAdditions()
    {
        Console.WriteLine("[Security & New Features Verification]");

        // 1. Core Audio COM interfaces must declare [PreserveSig] on every int-returning method.
        var nestedIfaces = typeof(SystemVolumeService)
            .GetNestedTypes(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            .Where(t => t.IsInterface && t.GetCustomAttributes(typeof(System.Runtime.InteropServices.ComImportAttribute), false).Length > 0)
            .ToList();
        bool allPreserveSig = nestedIfaces.Count >= 9 && nestedIfaces.All(iface =>
            iface.GetMethods()
                .Where(m => m.ReturnType == typeof(int))
                .All(m => m.GetCustomAttributes(typeof(System.Runtime.InteropServices.PreserveSigAttribute), false).Length > 0));
        Assert(allPreserveSig, $"Core Audio COM interfaces ({nestedIfaces.Count}) all use [PreserveSig]");

        // 2. AppDrawerSmartSearch must safely reject deeply nested expressions without StackOverflowException.
        string deepExpr = new string('(', 2500) + "1" + new string(')', 2500);
        Assert(!AppDrawerSmartSearch.TryEvaluateMath(deepExpr, out _), "MathParser rejects 2500-deep nested expression safely");

        // 3. Sensor pipe name must match between KinBridge and KinBar.Core (SID-scoped).
        string bridgeSensorPipe = KinBridge.KinBridgePaths.SensorPipeName();
        string coreSensorPipe = HardwareTemperatureService.ResolveSensorPipeName();
        Assert(string.Equals(bridgeSensorPipe, coreSensorPipe, StringComparison.Ordinal) &&
               bridgeSensorPipe.StartsWith("CoreKin.KinPulse.SensorV1", StringComparison.Ordinal),
            $"SID-scoped sensor pipe matches ({bridgeSensorPipe})");

        // 4. WindowsNotificationService toast XML parser (normal, multi-text, malformed, XXE/DTD rejection).
        var parsedOk = WindowsNotificationService.ParseToastPayload(
            "<toast><visual><binding template=\"ToastGeneric\"><text>Hello</text><text>World</text><text>More</text></binding></visual></toast>");
        Assert(parsedOk.Title == "Hello" && parsedOk.Body == "World · More", "Toast XML parser extracts title and body");
        var parsedBad = WindowsNotificationService.ParseToastPayload("<toast><unclosed>");
        Assert(parsedBad.Title == string.Empty && parsedBad.Body == string.Empty, "Toast XML parser handles malformed XML");
        var parsedXxe = WindowsNotificationService.ParseToastPayload("<!DOCTYPE foo [<!ENTITY x \"bad\">]><toast><text>&x;</text></toast>");
        Assert(parsedXxe.Title == string.Empty, "Toast XML parser blocks DTD / XXE payloads");
        Assert(WindowsNotificationService.FormatAppDisplayName("Microsoft.WindowsStore_8wekyb3d8bbwe!App") == "WindowsStore",
            "FormatAppDisplayName cleans packaged AUMIDs");
        Assert(WindowsNotificationService.FormatAppDisplayName(@"C:\Apps\Slack\slack.exe") == "slack",
            "FormatAppDisplayName cleans exe paths");

        // 5. CalendarReminderService grid math & persistence round-trip.
        var leapFeb2024 = CalendarReminderService.BuildMonthGrid(2024, 2, DayOfWeek.Monday);
        Assert(leapFeb2024.Count == 42 && leapFeb2024.Contains(new DateOnly(2024, 2, 29)) && leapFeb2024[0].DayOfWeek == DayOfWeek.Monday,
            "BuildMonthGrid handles leap year 2024 with Monday start");
        var sunDec2026 = CalendarReminderService.BuildMonthGrid(2026, 12, DayOfWeek.Sunday);
        Assert(sunDec2026.Count == 42 && sunDec2026[0].DayOfWeek == DayOfWeek.Sunday && sunDec2026.Contains(new DateOnly(2027, 1, 1)),
            "BuildMonthGrid handles Dec->Jan boundary with Sunday start");

        string remFile = Path.Combine(Path.GetTempPath(), $"kinbar-rem-test-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new CalendarReminderService(remFile);
            var added = svc.Add(new DateOnly(2026, 12, 31), "Ship pre-ecosystem fixes");
            Assert(added is not null && svc.GetForDate(new DateOnly(2026, 12, 31)).Count == 1, "CalendarReminderService adds reminder");
            var reloaded = new CalendarReminderService(remFile);
            Assert(reloaded.GetDatesWithReminders(2026, 12).Contains(new DateOnly(2026, 12, 31)), "CalendarReminderService persists across reload");
            Assert(reloaded.Remove(added!.Id) && reloaded.GetForDate(new DateOnly(2026, 12, 31)).Count == 0, "CalendarReminderService removes reminder");
        }
        finally
        {
            try { if (File.Exists(remFile)) File.Delete(remFile); } catch { }
        }

        // 6. KinDeck PIDL bounds validation, AutoSort Pause/Reload, and layout diff helper.
        byte[] truncatedPidl = [0x04, 0x00]; // missing terminator
        Assert(!KinDeck.App.Services.DesktopShellHelper.IsValidPidl(truncatedPidl, 0), "IsValidPidl rejects truncated PIDL");
        byte[] validPidl = [0x04, 0x00, 0xAA, 0xBB, 0x00, 0x00];
        Assert(KinDeck.App.Services.DesktopShellHelper.IsValidPidl(validPidl, 0), "IsValidPidl accepts valid terminated PIDL");
        Assert(!KinDeck.App.Services.DesktopShellHelper.IsAllowedElevatedResultPath(@"C:\Windows\System32\evil.out"),
            "IsAllowedElevatedResultPath blocks non-TEMP paths");

        using (var autoSort = new KinDeck.App.Services.AutoSortRulesService(
            () => new KinDeck.App.Models.KinDeckConfig(),
            (_, _, _, _) => false,
            () => { }))
        {
            autoSort.Pause();
            autoSort.ReloadWatchers();
            Assert(true, "AutoSortRulesService Pause() followed by ReloadWatchers() succeeds without disposing");
        }

        var beforeCfg = new KinDeck.App.Models.KinDeckConfig
        {
            Fences =
            [
                new KinDeck.App.Models.FenceConfig
                {
                    Id = "f1",
                    Title = "Work",
                    Items = [new KinDeck.App.Models.FenceItemEntry { Label = "Doc", TargetPath = @"C:\Temp\doc.txt" }]
                }
            ]
        };
        var afterCfg = new KinDeck.App.Models.KinDeckConfig();
        var removed = KinDeck.App.Coordination.FenceCoordinator.DiffRemovedManagedPaths(beforeCfg, afterCfg);
        Assert(removed.Count == 1 && removed[0] == @"C:\Temp\doc.txt", "DiffRemovedManagedPaths detects removed managed items on Undo");

        // 7. KinBarConfig defaults for new features.
        var freshCfg = new KinBarConfig();
        Assert(freshCfg.ShowFullscreenVolumeHud && !freshCfg.ShowWindowsNotifications,
            "New config defaults: Fullscreen Volume OSD ON, Windows Notifications opt-in OFF");
    }

    private static void CaptureStack(FrameworkElement element, string name)
    {
        if (Environment.GetEnvironmentVariable("KIN_STACK_PREVIEW") is not { } folder) return;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }

    private static void Assert(bool condition, string message)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"  [PASS] {message}");
        }
        else
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {message}");
        }
    }
}
