using CoreKin.Desktop;

namespace KinDeck.App.Services;

internal sealed class KinDeckTrayService(KinDeckTrayMenu menu)
    : DesktopTrayIcon("KinDeck", "KinDeck · Desktop fences", menu);
