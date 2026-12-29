using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KinBar.App.Services;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public sealed class AiMonitorView : Button
{
    public AiMonitorView(CenterState state, Action<FrameworkElement> hover, Action leave, Action open)
    {
        Style = (Style)FindResource("KinIconButtonStyle");
        Background = Brushes.Transparent;
        MinWidth = 36;
        Height = 38;
        Padding = new Thickness(5, 0, 5, 0);
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent };
        Content = icons;
        void Render()
        {
            icons.Children.Clear();
            var labels = new List<string>();
            foreach (var tool in state.ActiveTools)
            {
                icons.Children.Add(Indicator(state, tool));
                var limit = Remaining(state, tool);
                labels.Add(limit == null ? tool.Name : $"{tool.Name} {limit:0.#}% remaining");
            }
            Visibility = icons.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            System.Windows.Automation.AutomationProperties.SetName(this, "AI Monitor. " + string.Join(", ", labels));
        }
        Loaded += (_, _) => { state.Changed += Render; Render(); };
        Unloaded += (_, _) => state.Changed -= Render;
        MouseEnter += (_, _) => hover(this);
        MouseLeave += (_, _) => leave();
        Click += (_, _) => open();
        Render();
    }

    private static double? Remaining(CenterState state, AiTool tool) =>
        state.Report(tool.Name).Limits.Where(x => x.Current).Min(x => (double?)x.Remaining);

    internal static Grid Indicator(CenterState state, AiTool tool)
    {
        var remaining = Remaining(state, tool);
        var today = DateOnly.FromDateTime(DateTime.Today);
        bool used = state.Activity.Any(x => x.Provider == tool.Name && x.Day == today);
        var icon = new Grid { Width = 28, Height = 28, Margin = new Thickness(2, 0, 2, 0) };
        var track = new Ellipse { StrokeThickness = 2 };
        track.SetResourceReference(Shape.StrokeProperty, "Kin.DividerBrush");
        icon.Children.Add(track);
        if (remaining is double value)
        {
            var ring = new Ellipse { StrokeThickness = 2, RenderTransformOrigin = new Point(.5,.5),
                RenderTransform = new RotateTransform(-90), StrokeDashArray = new DoubleCollection { 13 * Math.PI * value / 100, 100 } };
            ring.SetResourceReference(Shape.StrokeProperty, value <= 10 ? "Kin.StatusAlertBrush" :
                value <= state.Config.CodexWarningPercent ? "Kin.StatusWarnBrush" : "Kin.StatusGoodBrush");
            icon.Children.Add(ring);
        }
        string data = tool.Name switch
        {
            "Codex" => "M3,6 L9,12 3,18 M11,18 H21",
            "Claude Code" => "M12,2 V22 M2,12 H22 M5,5 L19,19 M5,19 L19,5 M8,2 L16,22 M2,16 L22,8",
            "GitHub Copilot" => "M2,13 V9 Q2,5 7,5 H17 Q22,5 22,9 V13 Q22,20 12,20 Q2,20 2,13 M8,10 V14 M16,10 V14 M12,5 V2",
            "Antigravity" => "M2,19 Q7,18 12,3 Q17,18 22,19 M9,16 L12,12 15,16",
            "Cursor" => "M3,2 L21,12 13,14 10,22 Z",
            "OpenRouter" => "M2,12 H8 L17,4 H22 M8,12 L17,20 H22",
            _ => "M12,2 Q13,11 22,12 Q13,13 12,22 Q11,13 2,12 Q11,11 12,2 Z"
        };
        var glyph = new Path { Data = Geometry.Parse(data), Stretch = Stretch.Uniform, Width = 15, Height = 15,
            StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round };
        glyph.SetResourceReference(Shape.StrokeProperty, remaining <= 10 ? "Kin.StatusAlertBrush" :
            tool.Running || used ? "Kin.AccentBrush" : "Kin.TextSecondaryBrush");
        icon.Children.Add(glyph);
        if (used)
        {
            var dot = new Ellipse { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom };
            dot.SetResourceReference(Shape.FillProperty, "Kin.AccentBrush");
            icon.Children.Add(dot);
        }
        return icon;
    }
}
