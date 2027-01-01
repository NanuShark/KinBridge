using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using KinBar.App.Coordination;
using KinBar.App.HoverCards;
using KinBar.App.Services;
using KinBar.App.Windows;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.Verification;

internal static partial class Program
{
    private static void PumpDispatcher(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void VerifySilkMotion()
    {
        Console.WriteLine("[Silk Motion / R03-R05 Verification]");
        EnsureAppResources();

        // 1. R03 timing constants
        Assert(PanelPerspective.SilkOpenMs == 180, $"SilkOpenMs is 180 ms (got {PanelPerspective.SilkOpenMs})");
        Assert(PanelPerspective.SilkCloseMs == 125, $"SilkCloseMs is 125 ms (got {PanelPerspective.SilkCloseMs})");
        Assert(PanelPerspective.SilkOpenFadeMs == 100, $"SilkOpenFadeMs is 100 ms (got {PanelPerspective.SilkOpenFadeMs})");

        // 2. Bezier curves map endpoints and are strictly monotonic
        var openEase = new CubicBezierEase(0.15, 0.74, 0.22, 1.0);
        var closeEase = new CubicBezierEase(0.42, 0.0, 0.68, 1.0);
        Assert(Math.Abs(openEase.Ease(0.0)) < 1e-6 && Math.Abs(openEase.Ease(1.0) - 1.0) < 1e-6,
            "Silk open CubicBezierEase maps 0->0 and 1->1");
        Assert(Math.Abs(closeEase.Ease(0.0)) < 1e-6 && Math.Abs(closeEase.Ease(1.0) - 1.0) < 1e-6,
            "Silk close CubicBezierEase maps 0->0 and 1->1");
        bool openMono = true, closeMono = true;
        double prevO = -1, prevC = -1;
        for (int i = 0; i <= 20; i++)
        {
            double t = i / 20.0;
            double vo = openEase.Ease(t);
            double vc = closeEase.Ease(t);
            if (vo <= prevO) openMono = false;
            if (vc <= prevC) closeMono = false;
            prevO = vo;
            prevC = vc;
        }
        Assert(openMono && closeMono, "Silk open and close Bezier curves are strictly monotonic");

        // 3. Entrance uses TranslateTransform (no ScaleTransform) and does NOT trigger PrismSweep
        var prismField = typeof(GlassFrame).GetField("PrismSweepProperty", BindingFlags.Static | BindingFlags.NonPublic);
        var prismProp = (DependencyProperty?)prismField?.GetValue(null);
        bool? oldForce = PanelPerspective.ForceReduceMotionForTesting;
        var app = Application.Current!;
        var oldShutdownMode = app.ShutdownMode;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            PanelPerspective.ForceReduceMotionForTesting = false;
            var host = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Left = -30000, Top = -30000,
                Width = 320, Height = 200
            };
            var frame = new GlassFrame { PressScaleEnabled = false, Width = 320, Height = 200, CornerRadius = new CornerRadius(16) };
            host.Content = frame;
            try
            {
                host.Show();
                host.UpdateLayout();

                // Bottom edge entrance
                PanelPerspective.AnimateEntrance(frame, DockEdge.Bottom, PanelMotion.CommandCenter, 0.5, useClip: true);
                Assert(frame.RenderTransform is TranslateTransform, "Silk entrance uses TranslateTransform (no ScaleTransform)");
                var bottomTrans = (TranslateTransform)frame.RenderTransform;
                Assert(bottomTrans.Y > 0, $"Bottom dock entrance starts with positive Y translate (got {bottomTrans.Y:F1})");
                if (frame.Clip is RectangleGeometry bottomClip)
                {
                    Assert(bottomClip.Rect.Bottom >= 199.0 && bottomClip.Rect.Height < 40.0,
                        $"Bottom dock clip originates at bottom edge (rect={bottomClip.Rect})");
                }
                else
                {
                    Assert(false, $"Bottom dock entrance creates RectangleGeometry clip (w={frame.ActualWidth:F1}, h={frame.ActualHeight:F1}, dw={frame.DesiredSize.Width:F1}, dh={frame.DesiredSize.Height:F1}, clip={frame.Clip?.GetType().Name ?? "null"})");
                }
                if (prismProp is not null)
                {
                    double sweepVal = (double)frame.GetValue(prismProp);
                    Assert(sweepVal < 0, $"Silk entrance skips GlassFrame PrismSweep (got {sweepVal})");
                }
                PanelPerspective.Cancel(frame);

                // A command center can use the actual source pill dimensions rather than a generic seed.
                PanelPerspective.AnimateEntrance(
                    frame,
                    DockEdge.Bottom,
                    PanelMotion.CommandCenter,
                    0.5,
                    useClip: true,
                    seedWidth: 120,
                    seedHeight: 48);
                if (frame.Clip is RectangleGeometry sourceClip)
                {
                    Assert(Math.Abs(sourceClip.Rect.Width - 120) < 1.0 && Math.Abs(sourceClip.Rect.Height - 48) < 1.0,
                        $"Command Center seed follows source pill bounds (rect={sourceClip.Rect})");
                }
                else
                {
                    Assert(false, "Command Center source-pill seed creates a RectangleGeometry clip");
                }
                PanelPerspective.Cancel(frame);

                // Top edge entrance
                PanelPerspective.AnimateEntrance(frame, DockEdge.Top, PanelMotion.CommandCenter, 0.5, useClip: true);
                var topTrans = (TranslateTransform)frame.RenderTransform;
                Assert(topTrans.Y < 0, $"Top dock entrance starts with negative Y translate (got {topTrans.Y:F1})");
                if (frame.Clip is RectangleGeometry topClip)
                {
                    Assert(topClip.Rect.Top <= 1.0 && topClip.Rect.Height < 40.0,
                        $"Top dock clip originates at top edge (rect={topClip.Rect})");
                }
                else
                {
                    Assert(false, $"Top dock entrance creates RectangleGeometry clip (w={frame.ActualWidth:F1}, h={frame.ActualHeight:F1}, clip={frame.Clip?.GetType().Name ?? "null"})");
                }
                PanelPerspective.Cancel(frame);

                // 4. Mid-dismissal reversal on GlassFrame
                bool dismissFired = false;
                PanelPerspective.AnimateDismiss(frame, DockEdge.Bottom, () => dismissFired = true, 0.5, PanelMotion.CommandCenter, useClip: true);
                PumpDispatcher(15);
                bool reversed = PanelPerspective.ReverseDismiss(frame);
                Assert(reversed, "ReverseDismiss returns true during active dismissal");
                PumpDispatcher(230);
                Assert(!dismissFired, "Reversed dismissal never fires onCompleted callback");
                Assert(Math.Abs(frame.Opacity - 1.0) < 0.02, $"Reversed GlassFrame settles at Opacity 1.0 (got {frame.Opacity:F2})");
                Assert(Math.Abs(((TranslateTransform)frame.RenderTransform).Y) < 0.5,
                    "Reversed GlassFrame settles at Translate.Y == 0");
                Assert(frame.Clip == null, "Reversed GlassFrame clears Clip after completing");
            }
            finally
            {
                host.Close();
            }

            // 5. HoverDeckWindow reversal + full animated dismiss
            var deck = new HoverDeckWindow(nativePreview: false, usePanelTilt: () => false, layered: true)
            {
                Opacity = 0, Left = -30000, Top = -30000
            };
            var centerAnchor = new NativeMethods.RECT { Left = 860, Top = 1020, Right = 1060, Bottom = 1070 };
            try
            {
                deck.ShowCard(new Border { Width = 220, Height = 120 }, centerAnchor, DockEdge.Bottom);
                PumpDispatcher(20);
                deck.HideCardAnimated();
                Assert(deck.IsDismissing, "HoverDeckWindow enters dismissing state on HideCardAnimated");
                PumpDispatcher(35);
                Assert(deck.CancelDismissAndReverse(), "HoverDeckWindow CancelDismissAndReverse succeeds mid-dismiss");
                PumpDispatcher(230);
                Assert(deck.IsVisible && !deck.IsDismissing, "HoverDeckWindow stays visible after mid-dismissal reversal");

                deck.HideCardAnimated();
                PumpDispatcher(230);
                var presenter = (ContentPresenter)deck.FindName("CardContent");
                Assert(!deck.IsVisible && presenter.Content == null,
                    "HoverDeckWindow hides and releases content after full Silk dismissal");
            }
            finally
            {
                deck.Close();
            }

            // 6. R05: Tilt center vs edge + native preview deck
            var tiltCenter = new HoverDeckWindow(nativePreview: false, usePanelTilt: () => true, layered: true)
            {
                Opacity = 0, Left = -30000, Top = -30000
            };
            try
            {
                var display = DwmGlassHelper.ForAnchor(centerAnchor).MonitorRect;
                int midX = (display.Left + display.Right) / 2;
                var exactCenter = new NativeMethods.RECT { Left = midX - 40, Top = display.Bottom - 60, Right = midX + 40, Bottom = display.Bottom - 10 };
                var cardBorder = (Border)tiltCenter.FindName("CardBorder");
                bool projectedCenter = PanelPerspective.Project(tiltCenter, cardBorder, exactCenter, enabled: true);
                Assert(!projectedCenter, "PanelPerspective.Project returns false for centered anchor");

                tiltCenter.ShowCard(new Border { Width = 220, Height = 120 }, exactCenter, DockEdge.Bottom);
                Assert(tiltCenter.Content is Border && tiltCenter.IsVisible && cardBorder.RenderTransform is TranslateTransform,
                    "Centered anchor with Tilt ON still runs Silk entrance");
                tiltCenter.HideCard();

                var edgeAnchor = new NativeMethods.RECT { Left = display.Right - 140, Top = display.Bottom - 60, Right = display.Right - 20, Bottom = display.Bottom - 10 };
                bool edgeOk = true;
                try
                {
                    tiltCenter.ShowCard(new Border { Width = 200, Height = 110 }, edgeAnchor, DockEdge.Bottom);
                    Assert(tiltCenter.Content is Viewport3D, "Edge anchor with Tilt ON uses Viewport3D");
                    var vp = (Viewport3D)tiltCenter.Content;
                    Assert(vp.RenderTransform is TranslateTransform, "Tilted Viewport3D receives Silk entrance transform");
                    tiltCenter.HideCardAnimated();
                    PumpDispatcher(200);
                }
                catch (Exception ex)
                {
                    edgeOk = false;
                    Console.WriteLine($"  [ERR] Tilted Silk edge test threw: {ex.Message}");
                }
                Assert(edgeOk && !tiltCenter.IsVisible, "Tilted edge panel animates Silk entrance and dismiss cleanly");
            }
            finally
            {
                tiltCenter.Close();
            }

            var previewDeck = new HoverDeckWindow(nativePreview: true, usePanelTilt: () => true, layered: false)
            {
                Opacity = 0, Left = -30000, Top = -30000
            };
            try
            {
                previewDeck.ShowCard(new Border { Width = 240, Height = 140 }, centerAnchor, DockEdge.Bottom);
                var pBorder = (Border)previewDeck.FindName("CardBorder");
                Assert(pBorder.Clip == null, "NativePreview host skips clip animation");
                var pTrans = pBorder.RenderTransform as TranslateTransform;
                Assert(pTrans == null || Math.Abs(pTrans.Y) < 0.01, "NativePreview host skips vertical translate animation");
                previewDeck.HideCard();
            }
            finally
            {
                previewDeck.Close();
            }

            // 7. R05: HoverFlyoutController ignores stale PointerLeft from inactive deck
            using (var controller = new HoverFlyoutController(Dispatcher.CurrentDispatcher, () => DockEdge.Bottom))
            {
                var acrylicField = typeof(HoverFlyoutController).GetField("_acrylic", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var previewField = typeof(HoverFlyoutController).GetField("_preview", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var deckField = typeof(HoverFlyoutController).GetField("_deckWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var closeTimerField = typeof(HoverFlyoutController).GetField("_closeTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var pointerLeftField = typeof(HoverDeckWindow).GetField("PointerLeft", BindingFlags.Instance | BindingFlags.NonPublic)!;

                var acrylicDeck = (HoverDeckWindow)acrylicField.GetValue(controller)!;
                var pDeck = (HoverDeckWindow)previewField.GetValue(controller)!;
                var closeTimer = (DispatcherTimer)closeTimerField.GetValue(controller)!;

                deckField.SetValue(controller, pDeck);
                closeTimer.Stop();
                var staleHandler = (Action?)pointerLeftField.GetValue(acrylicDeck);
                staleHandler?.Invoke();
                Assert(!closeTimer.IsEnabled, "Stale PointerLeft from inactive deck does not schedule close on active deck");
            }

            // 8. Reduced motion / High contrast instant fallback
            PanelPerspective.ForceReduceMotionForTesting = true;
            var rmFrame = new GlassFrame { PressScaleEnabled = false, Width = 300, Height = 180 };
            PanelPerspective.AnimateEntrance(rmFrame, DockEdge.Bottom, PanelMotion.CommandCenter, 0.5, useClip: true);
            Assert(rmFrame.Opacity == 1.0 && rmFrame.Clip == null &&
                   ((rmFrame.RenderTransform as TranslateTransform)?.Y ?? 0) == 0,
                "Reduced motion entrance settles immediately without clip or offset");
            bool syncDismiss = false;
            PanelPerspective.AnimateDismiss(rmFrame, DockEdge.Bottom, () => syncDismiss = true, 0.5, PanelMotion.CommandCenter, useClip: true);
            Assert(syncDismiss, "Reduced motion dismiss invokes onCompleted synchronously");
        }
        finally
        {
            PanelPerspective.ForceReduceMotionForTesting = oldForce;
            app.ShutdownMode = oldShutdownMode;
        }

        // 9. R04: Cached display name lookup + CenterDeckCard loaded open integrity
        _ = SystemVolumeService.ResolveUserDisplayName(null);
        var sw = Stopwatch.StartNew();
        string resolvedName = string.Empty;
        for (int i = 0; i < 100; i++)
            resolvedName = SystemVolumeService.ResolveUserDisplayName(null);
        sw.Stop();
        Assert(!string.IsNullOrWhiteSpace(resolvedName) && sw.Elapsed.TotalMilliseconds < 20.0,
            $"ResolveUserDisplayName(null) cached x100 in {sw.Elapsed.TotalMilliseconds:F2} ms ('{resolvedName}')");

        using var vMedia = new SmtcMediaService();
        using var vClips = new ClipboardHistoryService();
        using var vState = new CenterState(new KinBarConfig());
        var verifyDeck = new HoverDeckWindow(nativePreview: false, layered: true)
        {
            Opacity = 0, Left = -30000, Top = -30000
        };
        try
        {
            var card = new CenterDeckCard(vMedia, vClips, vState, () => { }, () => { }, () => { }, initialTab: "Overview");
            verifyDeck.ShowCard(card, new NativeMethods.RECT { Left = 860, Top = 1020, Right = 1060, Bottom = 1070 }, DockEdge.Bottom);
            PumpDispatcher(30);
            var tabs = (Panel)card.FindName("Tabs");
            Assert(tabs.Children.Count == 5 && ((FrameworkElement)card.FindName("QuickActions")).Visibility == Visibility.Visible,
                "CenterDeckCard opens cleanly with all tab slots intact");
            verifyDeck.HideCard();
        }
        finally
        {
            verifyDeck.Close();
        }
    }

    private static int RunSilkBench()
    {
        EnsureAppResources();
        Console.WriteLine("=== Silk Motion / R04 CenterDeckCard Latency Benchmark ===");

        // Time 100 calls to ResolveUserDisplayName(null)
        var nameSw = Stopwatch.StartNew();
        string? resolved = null;
        for (int i = 0; i < 100; i++)
        {
            resolved = SystemVolumeService.ResolveUserDisplayName(null);
        }
        nameSw.Stop();
        Console.WriteLine($"  ResolveUserDisplayName(null) x100: {nameSw.Elapsed.TotalMilliseconds:F2} ms (result='{resolved}')");

        using var media = new SmtcMediaService();
        using var clips = new ClipboardHistoryService();
        using var state = new CenterState(new KinBarConfig { UserDisplayName = string.Empty });
        var deck = new HoverDeckWindow(nativePreview: false, layered: true)
        {
            Opacity = 0,
            Left = -30000,
            Top = -30000
        };
        var anchor = new NativeMethods.RECT { Left = 860, Top = 1020, Right = 1060, Bottom = 1070 };
        var tabs = new[] { "Overview", "Media", "Controls", "Alerts" };

        try
        {
            foreach (string tab in tabs)
            {
                // Cold open (includes ctor + ShowCard + UpdateLayout + Render flush)
                var sw = Stopwatch.StartNew();
                var card = new CenterDeckCard(media, clips, state, () => { }, () => { }, () => { }, initialTab: tab);
                var ctorMs = sw.Elapsed.TotalMilliseconds;
                deck.ShowCard(card, anchor, DockEdge.Bottom);
                deck.UpdateLayout();
                deck.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                sw.Stop();
                double coldTotalMs = sw.Elapsed.TotalMilliseconds;
                deck.HideCard();
                deck.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                // Warm repeated opens (5 iterations)
                double warmCtorSum = 0;
                double warmTotalSum = 0;
                const int iterations = 5;
                for (int i = 0; i < iterations; i++)
                {
                    var wsw = Stopwatch.StartNew();
                    var wcard = new CenterDeckCard(media, clips, state, () => { }, () => { }, () => { }, initialTab: tab);
                    double wc = wsw.Elapsed.TotalMilliseconds;
                    deck.ShowCard(wcard, anchor, DockEdge.Bottom);
                    deck.UpdateLayout();
                    deck.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    wsw.Stop();
                    warmCtorSum += wc;
                    warmTotalSum += wsw.Elapsed.TotalMilliseconds;
                    deck.HideCard();
                    deck.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }

                Console.WriteLine(
                    $"  [{tab,-8}] cold: ctor={ctorMs,6:F2} ms, total={coldTotalMs,6:F2} ms | warm(x{iterations}) avg: ctor={warmCtorSum / iterations,6:F2} ms, total={warmTotalSum / iterations,6:F2} ms");
            }
        }
        finally
        {
            deck.Close();
        }
        return 0;
    }
}
