using System.Windows;
using System.Windows.Interop;
using KinBar.Core.Interop;

namespace KinBar.App.Windows;

public partial class SnapGlowWindow : Window
{
    private IntPtr _hwnd;

    public SnapGlowWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        DwmGlassHelper.MakeClickThrough(_hwnd);
    }

    public void ShowAtPhysical(int xPx, int yPx, int widthPx, int heightPx)
    {
        if (!IsVisible)
        {
            Show();
        }

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                xPx,
                yPx,
                Math.Max(48, widthPx),
                Math.Max(40, heightPx),
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
    }

    public void HideGlow()
    {
        if (IsVisible)
        {
            Hide();
        }
    }
}
