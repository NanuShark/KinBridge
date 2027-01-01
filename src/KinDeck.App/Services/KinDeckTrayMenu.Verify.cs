#if DEBUG
using System.ComponentModel;
using System.Drawing;
using Forms = System.Windows.Forms;

namespace KinDeck.App.Services;

internal sealed partial class KinDeckTrayMenu
{
    // Exercise the production rows with in-memory actions only. No NotifyIcon is registered.
    internal static void Verify(bool render)
    {
        bool visible = true, locked = false, startup = true, doubleClick = true;
        int count = 3, restored = 0;
        var actions = new List<string>();
        var snapshots = new List<FenceSnapshotInfo> { new(1, default, 3), new(2, default, 3) };
        using var menu = new KinDeckTrayMenu(
            () => actions.Add("new"), () => actions.Add("portal"), () => actions.Add("peek"), () => actions.Add("rules"),
            () => doubleClick, () => doubleClick = !doubleClick, () => visible = !visible, () => locked = !locked,
            () => actions.Add("sync"), () => actions.Add("exit"), () => count, () => visible, () => locked, () => startup,
            () => startup = !startup, () => snapshots, i => restored = i, () => actions.Add("recover"));

        var rows = menu.Items.OfType<Row>().ToArray();
        Row Find(string label) => rows.Single(r => r.Text == label);
        void Require(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Tray menu check failed for " + name);
        }
        void Layout(string? name)
        {
            menu.OnOpening(new CancelEventArgs());
            menu.Size = menu.GetPreferredSize(Size.Empty);
            menu.PerformLayout();
            foreach (var row in rows)
            {
                Require(row.Bounds.Right <= menu.ClientSize.Width, row.Text + " right margin");
                Require(row.Width >= row.GetPreferredSize(Size.Empty).Width, row.Text + " width");
            }
            if (!render || name == null) return;
            using var bitmap = new Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(name + ".png", System.Drawing.Imaging.ImageFormat.Png);
        }
        Layout("TrayMenu");
        var undo = Find("Undo layout change");
        Require(rows.Length == 12 && rows[0].Hint == "Hide" && undo.Hint == "2 saved", "initial state");
        undo.PerformClick();
        Require(restored == 1, "undo");
        foreach (var item in rows.Where(r => r.IsSwitch)) item.PerformClick();
        Require(locked && !startup && !doubleClick && Find("Lock all fences").Checked, "switches");
        menu.OnItemClicked(new Forms.ToolStripItemClickedEventArgs(Find("Start with Windows")));
        var hold = new Forms.ToolStripDropDownClosingEventArgs(Forms.ToolStripDropDownCloseReason.ItemClicked);
        menu.OnClosing(hold);
        Require(hold.Cancel, "keep switches open");
        var dismiss = new Forms.ToolStripDropDownClosingEventArgs(Forms.ToolStripDropDownCloseReason.Keyboard);
        menu.OnClosing(dismiss);
        Require(!dismiss.Cancel, "keyboard dismissal");
        menu.OnItemClicked(new Forms.ToolStripItemClickedEventArgs(Find("New fence")));
        var command = new Forms.ToolStripDropDownClosingEventArgs(Forms.ToolStripDropDownCloseReason.ItemClicked);
        menu.OnClosing(command);
        Require(!command.Cancel, "ordinary command dismissal");
        rows[0].PerformClick();
        snapshots.Clear();
        count = 1;
        Layout("TrayHidden");
        Require(!visible && rows[0].Hint == "Show" && rows[0].Caption.StartsWith("1 fence ") && !undo.Enabled, "hidden state");
        count = 0;
        snapshots.Add(new(2, default, 1));
        menu.RefreshState();
        Require(!Find("Lock all fences").Enabled && !Find("Lock all fences").Checked, "empty layout");
        undo.PerformClick();
        Require(restored == 2, "first available snapshot");
        foreach (var item in rows.Where(r => r.Logo == null && !r.IsSwitch && r != undo)) item.PerformClick();
        Require(actions.SequenceEqual(["new", "portal", "peek", "rules", "recover", "sync", "exit"]), "command bindings");
        using var larger = new Font(menu.Font.FontFamily, 14f);
        menu.Font = larger;
        Layout(null);
    }
}
#endif
