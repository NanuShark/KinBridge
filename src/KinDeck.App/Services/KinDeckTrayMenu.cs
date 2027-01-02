using System.Drawing;
using CoreKin.Desktop;
using Forms = System.Windows.Forms;

namespace KinDeck.App.Services;

internal sealed partial class KinDeckTrayMenu : DesktopTrayMenu
{
    public KinDeckTrayMenu(
        Action newFence,
        Action newPortalFence,
        Action peekFences,
        Action openRules,
        Func<bool> getDoubleClickToggle,
        Action toggleDoubleClickDesktop,
        Action toggleVisible,
        Action toggleLockAll,
        Action syncThemeFromBridge,
        Action exitApp,
        Func<int> getFenceCount,
        Func<bool> getVisible,
        Func<bool> getAllLocked,
        Func<bool> getStartWithWindows,
        Action toggleStartWithWindows,
        Func<IReadOnlyList<FenceSnapshotInfo>> getSnapshots,
        Action<int> restoreSnapshot,
        Action recoverOrphans)
        : base("KinDeck", Color.FromArgb(170, 217, 188), Color.FromArgb(42, 54, 49), Color.FromArgb(57, 77, 65))
    {
        var header = Header(toggleVisible);
        Group("Workspace");
        Add("New fence", "\uE710", newFence);
        Add("New folder portal…", "\uE8B7", newPortalFence);
        Add("Peek fences", "\uE7B3", peekFences).Hint = "Ctrl+Alt+Space";
        var locked = Switch("Lock all fences", "\uE72E", toggleLockAll);

        Group("Organisation");
        Add("Auto-sort rules…", "\uE71C", openRules);
        int undoIndex = 0;
        var undo = Add("Undo layout change", "\uE7A7", () =>
        {
            if (undoIndex > 0) restoreSnapshot(undoIndex);
        });
        Add("Recover orphaned files", "\uE777", recoverOrphans);

        Group("Preferences");
        Add("KinDeck settings", "\uE713", () => CoreKin.UI.Tokens.FolioPreferences.Open("KinDeck",
            ("Fences", page =>
            {
                page.Toggle("Show desktop fences", getVisible(), toggleVisible);
                if (getFenceCount() > 0) page.Toggle("Lock all fences", getAllLocked(), toggleLockAll);
                page.Toggle("Double-click desktop to toggle", getDoubleClickToggle(), toggleDoubleClickDesktop);
                page.Row("Desktop fence", "Create", newFence);
                page.Row("Folder portal", "Choose folder", newPortalFence);
            }),
            ("Organisation", page =>
            {
                page.Row("Auto-sort rules", "Edit rules", openRules);
                page.Row("Orphaned managed files", "Recover", recoverOrphans);
            }),
            ("System", page =>
            {
                page.Row("Shared KinStudio finish", "Refresh", syncThemeFromBridge);
                page.Toggle("Start with Windows", getStartWithWindows(), toggleStartWithWindows);
            })));
        var doubleClick = Switch("Double-click to toggle fences", "\uE962", toggleDoubleClickDesktop);
        doubleClick.ToolTipText = "Double-click an empty area of the desktop to hide or show fences.";
        var startup = Switch("Start with Windows", "\uE7F4", toggleStartWithWindows);
        Add("Refresh shared theme", "\uE790", syncThemeFromBridge);
        Items.Add(new Forms.ToolStripSeparator());
        Add("Exit KinDeck", "\uE7E8", exitApp).Destructive = true;

        RefreshState = () =>
        {
            int count = getFenceCount();
            bool visible = getVisible();
            header.Caption = $"{count} {(count == 1 ? "fence" : "fences")}  ·  {(visible ? "Visible" : "Hidden")}";
            header.Hint = visible ? "Hide" : "Show";
            header.AccessibleName = $"KinDeck, {header.Caption}, {header.Hint} fences";
            locked.Enabled = count > 0;
            locked.Checked = count > 0 && getAllLocked();
            doubleClick.Checked = getDoubleClickToggle();
            startup.Checked = getStartWithWindows();
            var snapshots = getSnapshots();
            undoIndex = snapshots.FirstOrDefault()?.Index ?? 0;
            undo.Enabled = undoIndex > 0;
            undo.Hint = undo.Enabled ? $"{snapshots.Count} saved" : "";
        };
    }
}
