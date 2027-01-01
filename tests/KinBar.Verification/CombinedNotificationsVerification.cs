using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using KinBar.App.HoverCards;
using KinBar.App.Services;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.Verification;

internal static partial class Program
{
    private static void VerifyCombinedNotifications()
    {
        Console.WriteLine("[Phase 5a — Combined Notifications / R07 Verification]");
        EnsureAppResources();

        // 1. Opt-in default & zero pre-consent reads
        var config = new KinBarConfig();
        using var media = new SmtcMediaService();
        using var clips = new ClipboardHistoryService();
        using var state = new CenterState(config);
        Assert(!config.ShowWindowsNotifications, "ShowWindowsNotifications defaults to false (opt-in)");
        Assert(state.WindowsAccessState == WindowsNotificationAccessState.Disabled, "WindowsAccessState starts Disabled");
        Assert(state.WindowsNotifications.Count == 0, "Zero Windows notifications before opt-in");
        Assert(!WindowsNotificationService.IsPackagedBuild, "Setup/portable Win32 build reports IsPackagedBuild == false");

        // 2. Time-ordered merge & source badges
        config.ShowWindowsNotifications = true;
        var now = DateTimeOffset.Now;
        state.Notify("KinBar", "Kin alert oldest");
        Thread.Sleep(25);
        var winNew = new WindowsNotificationItem("db:10:1", null, "Mail", "New message", "Lunch at 12:30", now.AddSeconds(20));
        var winOld = new WindowsNotificationItem("db:11:2", null, "Teams", "Standup", "Starting soon", now.AddSeconds(1));
        state.SetWindowsSnapshotForTesting([winOld, winNew], WindowsNotificationAccessState.ConnectedDatabase);
        state.Notify("Focus", "Kin alert mid");

        // Normalize Kin timestamps order by checking card rows
        var card = new CenterDeckCard(media, clips, state, () => { }, () => { }, () => { }, initialTab: "Alerts");
        var rowsPanel = (StackPanel)card.FindName("AlertRows");
        var rowTexts = rowsPanel.Children.OfType<Border>()
            .Select(b => string.Join(" | ", CollectTextBlocks(b).Select(t => t.Text)))
            .ToList();
        Assert(rowTexts.Count == 4, $"All filter renders 4 combined rows (got {rowTexts.Count})");
        Assert(rowTexts[0].Contains("Windows") && rowTexts[0].Contains("Mail") && rowTexts[0].Contains("New message"),
            "Newest Windows notification appears first with source badge");
        Assert(rowTexts.Any(r => r.Contains("Kin") && r.Contains("Kin alert mid")),
            "Kin alert row carries Kin badge");

        // 3. All / Kin / Windows filters
        var filters = (StackPanel)card.FindName("AlertFilters");
        void SelectFilter(string tag) => filters.Children.OfType<Button>()
            .Single(b => b.Tag as string == tag).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        SelectFilter("Kin");
        var kinOnly = rowsPanel.Children.OfType<Border>()
            .Select(b => string.Join(" | ", CollectTextBlocks(b).Select(t => t.Text))).ToList();
        Assert(kinOnly.Count == 2 && kinOnly.All(r => r.Contains("Kin") && !r.Contains("New message")),
            "Kin filter shows only Kin alerts");

        SelectFilter("Windows");
        var winOnly = rowsPanel.Children.OfType<Border>()
            .Select(b => string.Join(" | ", CollectTextBlocks(b).Select(t => t.Text))).ToList();
        Assert(winOnly.Count == 2 && winOnly.All(r => r.Contains("Windows")),
            "Windows filter shows only Windows notifications");

        SelectFilter("All");
        Assert(rowsPanel.Children.OfType<Border>().Count() == 4, "All filter restores all 4 rows");

        // 4. Redaction toggle (Hide details)
        var hideBtn = (Button)card.FindName("HideDetailsAlertsBtn");
        hideBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(config.HideAlertDetails, "HideDetailsAlertsBtn enables HideAlertDetails");
        var redactedRows = rowsPanel.Children.OfType<Border>()
            .Select(b => string.Join(" | ", CollectTextBlocks(b).Select(t => t.Text))).ToList();
        Assert(redactedRows.All(r => !r.Contains("Lunch at 12:30") && !r.Contains("Kin alert mid")),
            "Redaction hides both Kin and Windows message details");
        Assert(redactedRows.Any(r => r.Contains("Mail") && r.Contains("Windows")) &&
               redactedRows.Any(r => r.Contains("Focus") && r.Contains("Kin")),
            "Redaction preserves app/source names and badges");
        hideBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(!config.HideAlertDetails, "HideDetailsAlertsBtn disables HideAlertDetails on second click");

        // 5. Dismissal isolation & Clear Kin isolation
        state.DismissWindowsNotification("db:10:1");
        Assert(state.WindowsNotifications.Count == 1, "Dismissing Windows notification removes it from memory");
        state.SetWindowsSnapshotForTesting([winOld, winNew], WindowsNotificationAccessState.ConnectedDatabase);
        Assert(state.WindowsNotifications.Count == 1, "Dismissed Windows notification stays suppressed on refresh");

        state.Dismiss(null); // Clear Kin only
        Assert(state.Alerts.Count == 0 && state.WindowsNotifications.Count == 1,
            "Clear Kin removes only Kin alerts and preserves Windows notifications");

        // 6. Mute / DND isolation
        int previews = 0;
        state.PreviewAlert += _ => previews++;
        config.QuietAlerts = true;
        state.Notify("KinBar", "Silenced alert");
        Assert(previews == 0 && state.WindowsNotifications.Count == 1,
            "QuietAlerts mutes Kin preview popups without touching Windows notifications");
        config.QuietAlerts = false;

        // 7. Duplicate event suppression
        var baseTime = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var deduped = WindowsNotificationService.DeduplicateItems([
            new WindowsNotificationItem("a", null, "Mail", "Subject", "Body", baseTime),
            new WindowsNotificationItem("a", null, "Mail", "Subject", "Body", baseTime.AddSeconds(1)),
            new WindowsNotificationItem("b", null, "Mail", "Subject", "Body", baseTime.AddSeconds(2)),
            new WindowsNotificationItem("c", null, "Mail", "Subject", "Body", baseTime.AddSeconds(10)),
            new WindowsNotificationItem("d", null, "Chat", "Subject", "Body", baseTime.AddSeconds(2))
        ]);
        Assert(deduped.Count == 3 && deduped.Any(i => i.Id == "b") && deduped.Any(i => i.Id == "c") && deduped.Any(i => i.Id == "d"),
            $"DeduplicateItems collapses same-ID and 5s duplicates (got {deduped.Count})");

        // 8. Denial / Revocation / Disable fallback + UI card
        state.SetWindowsSnapshotForTesting([], WindowsNotificationAccessState.Denied);
        Assert(state.WindowsNotifications.Count == 0 && state.Alerts.Count == 1,
            "Denied state clears Windows items immediately and retains Kin alerts");
        SelectFilter("Windows");
        var deniedText = string.Join(" | ", CollectTextBlocks(rowsPanel).Select(t => t.Text));
        Assert(deniedText.Contains("access denied", StringComparison.OrdinalIgnoreCase),
            "Windows filter displays explicit Denied fallback card");
        Assert(CollectButtons(rowsPanel).Any(b => b.Content?.ToString() == "Open Windows"),
            "Denied fallback card exposes Open Windows button");

        state.SetWindowsSnapshotForTesting([winOld], WindowsNotificationAccessState.ConnectedDatabase);
        state.SetWindowsNotificationsEnabled(false);
        Assert(state.WindowsAccessState == WindowsNotificationAccessState.Disabled && state.WindowsNotifications.Count == 0,
            "Disabling Windows access clears all Windows entries from memory");

        // 9. Unpackaged DB snapshot (System32\winsqlite3.dll) end-to-end
        var tempDir = Directory.CreateTempSubdirectory("KinBar-WpnTest-");
        try
        {
            string missingPath = Path.Combine(tempDir.FullName, "does-not-exist.db");
            Assert(WindowsNotificationService.ReadDatabaseSnapshotFromPath(missingPath) == null,
                "Missing wpndatabase.db returns null (Unavailable fallback)");

            string dbPath = Path.Combine(tempDir.FullName, "wpndatabase.db");
            CreateSyntheticWpnDatabase(dbPath);
            var raw = WindowsNotificationService.ReadDatabaseSnapshotFromPath(dbPath);
            Assert(raw is not null, "System32 winsqlite3.dll snapshot reader succeeds on synthetic DB");
            var clean = WindowsNotificationService.DeduplicateItems(raw ?? []);
            Assert(clean.Count == 2, $"Snapshot + dedupe yields 2 clean toasts, filtering malformed/XXE/dup (got {clean.Count})");
            Assert(clean.Any(x => x.AppName == "Mail" && x.Title == "Hello"), "Snapshot parses Mail toast");
            Assert(clean.Any(x => x.AppName == "Calendar" && x.Title == "Standup"), "Snapshot parses Calendar toast");
            var leftovers = Directory.GetFiles(Path.GetTempPath(), "kinbar-wpn-*.db*");
            Assert(leftovers.Length == 0, $"Snapshot leaves zero temp DB files (found {leftovers.Length})");

            // 10. In-memory only persistence check
            state.SetWindowsSnapshotForTesting(clean, WindowsNotificationAccessState.ConnectedDatabase);
            config.ShowWindowsNotifications = true;
            string cfgPath = Path.Combine(tempDir.FullName, "config.json");
            new LayoutPersistenceService(cfgPath).Save(config);
            string json = File.ReadAllText(cfgPath);
            Assert(json.Contains("ShowWindowsNotifications", StringComparison.Ordinal) &&
                   !json.Contains("Hello", StringComparison.Ordinal) &&
                   !json.Contains("Standup", StringComparison.Ordinal),
                "Persisted config stores only opt-in flag and zero Windows notification content");
        }
        finally
        {
            try { tempDir.Delete(true); } catch { }
        }
    }

    private static IEnumerable<TextBlock> CollectTextBlocks(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        if (count == 0 && root is ContentControl { Content: DependencyObject content })
        {
            if (content is TextBlock tb) yield return tb;
            foreach (var inner in CollectTextBlocks(content)) yield return inner;
            yield break;
        }
        if (root is Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                if (child is TextBlock tb) yield return tb;
                foreach (var inner in CollectTextBlocks(child)) yield return inner;
            }
            yield break;
        }
        if (root is Decorator dec && dec.Child is not null)
        {
            if (dec.Child is TextBlock tb) yield return tb;
            foreach (var inner in CollectTextBlocks(dec.Child)) yield return inner;
        }
    }

    private static IEnumerable<Button> CollectButtons(DependencyObject root)
    {
        if (root is Button btn) yield return btn;
        if (root is Panel panel)
        {
            foreach (UIElement child in panel.Children)
                foreach (var inner in CollectButtons(child)) yield return inner;
        }
        else if (root is Decorator dec && dec.Child is not null)
        {
            foreach (var inner in CollectButtons(dec.Child)) yield return inner;
        }
    }

    private static void CreateSyntheticWpnDatabase(string dbPath)
    {
        const int SQLITE_OPEN_READWRITE = 0x00000002;
        const int SQLITE_OPEN_CREATE = 0x00000004;
        if (TestSqliteOpen(dbPath, out IntPtr db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero) != 0 || db == IntPtr.Zero)
            throw new InvalidOperationException("Failed to create synthetic SQLite DB via winsqlite3.dll");
        try
        {
            long ft1 = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero).ToFileTime();
            long ftDup = new DateTimeOffset(2027, 1, 1, 10, 0, 2, TimeSpan.Zero).ToFileTime();
            long ft2 = new DateTimeOffset(2027, 1, 1, 10, 5, 0, TimeSpan.Zero).ToFileTime();
            string sql = $"""
                CREATE TABLE NotificationHandler (RecordId INTEGER PRIMARY KEY, PrimaryId TEXT);
                CREATE TABLE Notification (Id INTEGER PRIMARY KEY, HandlerId INTEGER, Type TEXT, Payload BLOB, ArrivalTime INTEGER);
                INSERT INTO NotificationHandler VALUES (1, 'Microsoft.Mail_8wekyb3d8bbwe!App');
                INSERT INTO NotificationHandler VALUES (2, 'C:\Apps\Calendar.exe');
                INSERT INTO Notification VALUES (1, 1, 'toast', '<toast><visual><binding template="ToastGeneric"><text>Hello</text><text>World</text></binding></visual></toast>', {ft1});
                INSERT INTO Notification VALUES (2, 1, 'toast', '<toast><visual><binding template="ToastGeneric"><text>Hello</text><text>World</text></binding></visual></toast>', {ftDup});
                INSERT INTO Notification VALUES (3, 2, 'toast', '<toast><visual><binding template="ToastGeneric"><text>Standup</text><text>Room 2</text></binding></visual></toast>', {ft2});
                INSERT INTO Notification VALUES (4, 1, 'toast', '<toast><broken', {ft2});
                INSERT INTO Notification VALUES (5, 1, 'toast', '<!DOCTYPE x [<!ENTITY e "bad">]><toast><text>&e;</text></toast>', {ft2});
                """;
            int rc = TestSqliteExec(db, sql, IntPtr.Zero, IntPtr.Zero, out _);
            if (rc != 0) throw new InvalidOperationException($"winsqlite3.dll exec failed with code {rc}");
        }
        finally
        {
            TestSqliteClose(db);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int TestSqliteOpen(string filename, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int TestSqliteExec(IntPtr db, string sql, IntPtr callback, IntPtr arg, out IntPtr errMsg);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
    private static extern int TestSqliteClose(IntPtr db);
}
