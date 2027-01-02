using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace CoreKin.Desktop;

internal class DesktopTrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly string _product;
    private readonly WinForms.ContextMenuStrip _menu;
    private Icon _icon;
    private bool _lightTaskbar;
    private readonly System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private bool _disposed;

    protected DesktopTrayIcon(string product, string title, DesktopTrayMenu menu, Action? leftClick = null, Func<bool>? showMenuOnLeft = null)
    {
        _product = product;
        _menu = menu;
        _lightTaskbar = UsesLightTaskbar();
        _icon = BuildTrayIcon(WinForms.SystemInformation.SmallIconSize.Width, _lightTaskbar);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = title,
            ContextMenuStrip = _menu,
            Visible = true
        };
        SystemEvents.UserPreferenceChanged += OnAppearanceChanged;
        SystemEvents.DisplaySettingsChanged += OnAppearanceChanged;
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                if (leftClick != null && showMenuOnLeft?.Invoke() != true)
                {
                    leftClick();
                    return;
                }
                SetForegroundWindow(_menu.Handle);
                _menu.Show(WinForms.Cursor.Position);
            }
        };
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static bool UsesLightTaskbar()
    {
        if (WinForms.SystemInformation.HighContrast)
            return SystemColors.Window.GetBrightness() > .5f;
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    private void OnAppearanceChanged(object? sender, EventArgs e) =>
        _dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            bool light = UsesLightTaskbar();
            int size = WinForms.SystemInformation.SmallIconSize.Width;
            if (_lightTaskbar == light && _icon.Width == size) return;
            var previous = _icon;
            _icon = BuildTrayIcon(size, light);
            _notifyIcon.Icon = _icon;
            _lightTaskbar = light;
            previous.Dispose();
        });

    private bool _colour;
    internal void SetColourIcon(bool colour)
    {
        if (_disposed || _colour == colour) return;
        _colour = colour;
        var old = _icon;
        _icon = BuildTrayIcon(WinForms.SystemInformation.SmallIconSize.Width, _lightTaskbar);
        _notifyIcon.Icon = _icon;
        old.Dispose();
    }

    private Icon BuildTrayIcon(int size, bool light) =>
        _colour ? LoadIcon(_product, _product, size) : LoadTrayIcon(_product, size, light);

    internal static Icon LoadTrayIcon(string product, int size, bool light) =>
        LoadIcon(product, product + (light ? ".TrayLight" : ".TrayDark"), size);

    internal static Icon LoadIcon(string product, string resource, int size)
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri($"pack://application:,,,/{product}.App;component/Assets/{resource}.ico")).Stream;
        using var icon = new Icon(stream, size, size);
        return (Icon)icon.Clone();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnAppearanceChanged;
        SystemEvents.DisplaySettingsChanged -= OnAppearanceChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
