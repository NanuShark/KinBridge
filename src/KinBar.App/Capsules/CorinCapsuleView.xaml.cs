using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public partial class CorinCapsuleView : UserControl
{
    private readonly CorinBridgeService _corin;
    private readonly Action<FrameworkElement> _hoverEnter;
    private readonly Action _hoverLeave;

    public CorinCapsuleView(
        CorinBridgeService corin,
        Action<FrameworkElement> hoverEnter,
        Action hoverLeave)
    {
        InitializeComponent();
        _corin = corin;
        _hoverEnter = hoverEnter;
        _hoverLeave = hoverLeave;

        StatusText.Text = _corin.CurrentStatus.StatusText;
        _corin.StatusChanged += OnStatusChanged;
        Unloaded += (_, _) => _corin.StatusChanged -= OnStatusChanged;
    }

    private void OnStatusChanged(object? sender, CorinStatusSnapshot status) =>
        Dispatcher.InvokeAsync(() => StatusText.Text = status.StatusText);

    private async void OnCorinClick(object sender, RoutedEventArgs e) =>
        await _corin.TriggerLocalTestPulseAsync();

    private void OnCorinMouseEnter(object sender, MouseEventArgs e) => _hoverEnter(CorinButton);
    private void OnCorinMouseLeave(object sender, MouseEventArgs e) => _hoverLeave();
}
