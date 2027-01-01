using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CoreKin.UI.Tokens;
using KinBar.App.Capsules;
using KinBar.App.HoverCards;
using KinBar.App.Services;
using KinBar.Core.Models;
using KinBar.Core.Services;
using KinBar.Core.Widgets;

namespace KinBar.Verification;

internal static partial class Program
{
    private static void VerifyStatusPills()
    {
        Console.WriteLine("[Phase 5c — Status Pills / R10 Verification]");
        EnsureAppResources();

        // 1. Opt-in default & pinning persistence
        var cfg = new KinBarConfig();
        Assert(!cfg.IsWidgetEnabled(WidgetPackRegistry.CapsuleDevices), "Devices pill is opt-in (default OFF)");
        var registry = new WidgetPackRegistry();
        Assert(!registry.ResolveActiveWidgets(cfg).Any(c => c.Id == WidgetPackRegistry.CapsuleDevices),
            "Default active widgets exclude Devices");

        var tempDir = Directory.CreateTempSubdirectory("KinBar-Phase5c-");
        try
        {
            var store = new LayoutPersistenceService(Path.Combine(tempDir.FullName, "config.json"));
            cfg.SetWidgetEnabled(WidgetPackRegistry.CapsuleDevices, true);
            store.Save(cfg);
            var reloaded = store.Load();
            Assert(reloaded.IsWidgetEnabled(WidgetPackRegistry.CapsuleDevices), "Devices pill pin persists across restart");
            Assert(registry.ResolveActiveWidgets(reloaded).Any(c => c.Id == WidgetPackRegistry.CapsuleDevices),
                "Enabled Devices pill appears in ResolveActiveWidgets");
        }
        finally
        {
            try { tempDir.Delete(true); } catch { }
        }

        // 2. R10 — Stable Center & narrow-dock overflow with all optional pills active
        int[] withoutDevices = [50, 128, 220, 308, 128, 88, 96, 110];
        int[] withDevices = [50, 128, 220, 308, 128, 88, 96, 62, 110];
        var wideWithout = IslandLayout.Signature(withoutDevices, center: 3, left: 0, available: 1920, railY: 1020, height: 52, gap: 10, top: false);
        var wideWith = IslandLayout.Signature(withDevices, center: 3, left: 0, available: 1920, railY: 1020, height: 52, gap: 10, top: false);
        Assert(wideWith[3].X == wideWithout[3].X && wideWith[3].X == (1920 - 308) / 2,
            $"Pinning Devices moves Center by 0 px on 1920px desktop ({wideWithout[3].X} vs {wideWith[3].X})");

        foreach (int width in new[] { 1024, 800 })
        {
            var slots = IslandLayout.Signature(withDevices, center: 3, left: 0, available: width, railY: 1000, height: 52, gap: 10, top: false);
            Assert(slots[3].X == (width - 308) / 2 && slots[3].Y == 1000,
                $"Center stays anchored at midpoint on {width}px narrow dock (X={slots[3].X}, Y={slots[3].Y})");
            Assert(slots.Any(s => s.Y != 1000), $"Overflowing pills wrap inward on {width}px dock");
            bool allInBounds = true;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].X < 0 || slots[i].X + withDevices[i] > width)
                    allInBounds = false;
            }
            Assert(allInBounds, $"All islands stay inside [0, {width}] bounds");
            bool noOverlap = true;
            for (int i = 0; i < slots.Length; i++)
            for (int j = i + 1; j < slots.Length; j++)
            {
                if (slots[i].Y != slots[j].Y) continue;
                bool separate = slots[i].X + withDevices[i] <= slots[j].X || slots[j].X + withDevices[j] <= slots[i].X;
                if (!separate) noOverlap = false;
            }
            Assert(noOverlap, $"Zero same-row overlap across {width}px narrow dock with all optional pills active");
        }

        // 3. Internet session totals & missing data
        Assert(SystemStatusService.FormatDataVolume(0) == "0 B", "FormatDataVolume formats 0 B");
        Assert(SystemStatusService.FormatDataVolume(512 * 1024) == "512 KB", "FormatDataVolume formats KB");
        Assert(SystemStatusService.FormatDataVolume((long)(24.8 * 1024 * 1024)) == "24,8 MB" ||
               SystemStatusService.FormatDataVolume((long)(24.8 * 1024 * 1024)) == "24.8 MB", "FormatDataVolume formats MB");
        Assert(SystemStatusService.FormatDataVolume((long)(1.26 * 1024 * 1024 * 1024)) == "1,26 GB" ||
               SystemStatusService.FormatDataVolume((long)(1.26 * 1024 * 1024 * 1024)) == "1.26 GB", "FormatDataVolume formats GB");

        using var status = new SystemStatusService(Dispatcher.CurrentDispatcher);
        var netCard = NetworkView.Card(status, controls: true);
        var netText = string.Join(" | ", CollectTextBlocks(netCard).Select(t => t.Text));
        Assert(netText.Contains("Session", StringComparison.Ordinal) && netText.Contains("Waiting for network data", StringComparison.Ordinal),
            "NetworkView card displays session totals and missing-data state");

        // 4. AI Monitor empty/unknown state
        using var centerState = new CenterState(new KinBarConfig());
        var aiPill = new AiMonitorView(centerState, _ => { }, () => { }, () => { });
        Assert(aiPill.Visibility == Visibility.Collapsed, "AiMonitorView collapses with zero active tools");
        var unknownRing = AiMonitorView.Indicator(centerState, new AiTool("Codex", false));
        Assert(unknownRing.Children.Count >= 2, "AiMonitorView indicator renders cleanly when quota is unknown");

        // 5. Weather missing data + Retry button
        using var weather = new WeatherService(new KinBarConfig(), () => { });
        var weatherCard = WeatherView.Card(weather, new KinBarConfig(), interactive: true);
        Assert(CollectButtons(weatherCard).Any(b => b.Content?.ToString() == "Retry"),
            "WeatherView card exposes Retry button when forecast is missing");

        // 6. Audio output selector + mixer under QuickControlsCard
        var quickCard = new QuickControlsCard(new KinBarConfig(), centerState, new ThemeManager(), () => { }, () => { }, () => { });
        Assert(quickCard.FindName("OutputDeviceCombo") is ComboBox && quickCard.FindName("OutputDeviceRow") is FrameworkElement,
            "QuickControlsCard includes audio output device selector alongside mixer");

        // 7. Devices battery parsing & panel states (present, missing, empty, dark/light)
        Assert(WindowsQuickControlsService.ParseBatteryPercent((byte)82) == 82, "ParseBatteryPercent handles byte 82");
        Assert(WindowsQuickControlsService.ParseBatteryPercent(100) == 100, "ParseBatteryPercent handles int 100");
        Assert(WindowsQuickControlsService.ParseBatteryPercent(null) == null, "ParseBatteryPercent handles null");
        Assert(WindowsQuickControlsService.ParseBatteryPercent(150) == null, "ParseBatteryPercent rejects >100");
        Assert(WindowsQuickControlsService.ParseBatteryPercent(-1) == null, "ParseBatteryPercent rejects negative");

        var sampleDevices = new List<BluetoothDeviceInfo>
        {
            new("id1", "Studio Headset", IsConnected: true, IsPaired: true, Category: "Audio", IsLowEnergy: false, BatteryPercent: 82),
            new("id2", "Desk Keyboard", IsConnected: true, IsPaired: true, Category: "Input", IsLowEnergy: true, BatteryPercent: null)
        };
        var devicesCard = DevicesView.BuildCardFromDevices(sampleDevices);
        var devText = string.Join(" | ", CollectTextBlocks(devicesCard).Select(t => t.Text));
        Assert(devText.Contains("Studio Headset", StringComparison.Ordinal) && devText.Contains("82%", StringComparison.Ordinal),
            "Devices card displays reported battery percentage");
        Assert(devText.Contains("Desk Keyboard", StringComparison.Ordinal) && devText.Contains("Battery not reported", StringComparison.Ordinal),
            "Devices card indicates when battery charge is not reported");

        var emptyDevicesCard = DevicesView.BuildCardFromDevices([]);
        var emptyDevText = string.Join(" | ", CollectTextBlocks(emptyDevicesCard).Select(t => t.Text));
        Assert(emptyDevText.Contains("No connected accessories", StringComparison.Ordinal),
            "Devices card shows clean empty state");

        var tm = new ThemeManager { WallpaperEdges = false, GlassOpacity = 86 };
        foreach (var preset in new[] { ThemePreset.BlackPearl, ThemePreset.Porcelain })
        {
            tm.ApplyTheme(preset, devicesCard.Resources);
            devicesCard.Measure(new Size(284, double.PositiveInfinity));
            devicesCard.Arrange(new Rect(0, 0, 284, Math.Max(200, devicesCard.DesiredSize.Height)));
            devicesCard.UpdateLayout();
            Assert(((FrameworkElement)devicesCard).ActualWidth >= 280, $"Devices card renders cleanly under {preset}");
        }
    }
}
