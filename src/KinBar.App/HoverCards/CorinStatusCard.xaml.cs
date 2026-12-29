using System.Windows;
using System.Windows.Controls;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class CorinStatusCard : UserControl
{
    private readonly CorinBridgeService _corin;

    public CorinStatusCard(CorinBridgeService corin)
    {
        InitializeComponent();
        _corin = corin;
        var s = _corin.CurrentStatus;
        StateText.Text = s.StatusText;
        PipeText.Text = $@"\\.\pipe\{s.PipeName}";
        MessageText.Text = s.LastMessage ?? "Ready for Corin handshake";
    }

    private async void OnPulseClick(object sender, RoutedEventArgs e)
    {
        await _corin.TriggerLocalTestPulseAsync();
    }
}
