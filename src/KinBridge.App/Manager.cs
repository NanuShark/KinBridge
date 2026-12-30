using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace KinBridge.Manager;

internal sealed partial class Manager : Window
{
    private const string Page = "https://kinbridge.local/index.html";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string Data = KinBridgePaths.DefaultBaseDirectory;
    private static readonly string Preferences = Path.Combine(Data, "manager.json");
    private readonly WebView2 view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(10,20,40) };
    private readonly KinBridgeNode node = new("kinstudio", "KinStudio", Version);
    private static string Version => System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(Manager).Assembly.Location).ProductVersion
        ?? typeof(Manager).Assembly.GetName().Version!.ToString(3);
    private readonly Packages packages = new(Path.Combine(AppContext.BaseDirectory, "Packages"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool busy;
    private bool auto;
    private string lastCheck = "Not checked";
    private string? previous;
    private static readonly string[] Accents = ["#78dfff", "#78ffcd", "#c1a1ff", "#c0d3f2", "#60a5fa", "#22d3ee", "#78dfff", "#ff8a5b", "#34d399", "#f472b6", "#0284c7"];
    private static readonly HashSet<string> ValidPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        "PremiumGlass",
        "FrostedObsidian",
        "StudioMissionControl",
        "AdaptiveGlass",
        "MidnightEmber",
        "EmeraldCanopy",
        "RoseQuartz",
        "SolarDaylight"
    };

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--verify-updates")) return UpdateChecks.Run();
        if (args.Contains("--verify")) return Verify.Run();
        if (args.Contains("--verify-ui"))
        {
            var app = new Application();
            var window = new Manager { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
            window.Loaded -= window.Start;
            window.Loaded += async (_, _) =>
            {
                var check = Verify.WebAsync(window.view);
                int code = await Task.WhenAny(check, Task.Delay(25000)) == check ? await check : 6;
                app.Shutdown(code);
            };
            return app.Run(window);
        }
        using var single = new System.Threading.Mutex(true, @"Local\CoreKin.KinBridge.Manager", out bool owner);
        if (!owner) return 0;
        var manager = new Manager();
        int result = new Application().Run(manager);
        single.ReleaseMutex();
        single.Dispose();
        manager.InstallOnExit();
        return result;
    }

    public Manager()
    {
        Title = $"KinBridge v{Version}";
        Width = Math.Min(1160, SystemParameters.WorkArea.Width);
        Height = Math.Min(852, SystemParameters.WorkArea.Height);
        MinHeight = 480;
        MinWidth = 670;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(10,20,40));
        Content = view;
        Loaded += Start;
        node.PipeError += OnPipeError;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closing += (_, e) => e.Cancel = busy || (checking && updateStatus.StartsWith("Updating ", StringComparison.Ordinal));
        Closed += (_, _) => { lifetime.Cancel(); updateTimer.Stop(); refresh.Stop(); SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; node.PipeError -= OnPipeError; node.Dispose(); view.Dispose(); };
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.Color or UserPreferenceCategory.General)
        {
            SystemThemeProbe.InvalidateCache();
            Dispatcher.InvokeAsync(() => { if (!lifetime.IsCancellationRequested && !busy) Push(true); });
        }
    }

    private void OnPipeError(object? sender, Exception ex)
    {
        lastPipeError = ex.Message;
        Dispatcher.InvokeAsync(() => { if (!lifetime.IsCancellationRequested) Push(true); });
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        try
        {
            Directory.CreateDirectory(Data);
            CleanupOldStagedUpdates();
            LoadOptions();
            updateTimer.Tick += (_, _) => { if (auto && !busy) _ = CheckOnlineAsync(); };
            updateTimer.Start();
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(Data, "WebView"));
            await view.EnsureCoreWebView2Async(env);
            var core = view.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("kinbridge.local", Path.Combine(AppContext.BaseDirectory, "Web"),
                CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.NavigationStarting += (_, a) => a.Cancel = a.Uri != Page;
            core.WebMessageReceived += Handle;
            refresh.Tick += (_, _) => { if (!busy) Push(); };
            core.Navigate(Page);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var open = MessageBox.Show(
                "KinBridge requires the Microsoft Edge WebView2 Runtime on Windows 10 and Windows 11.\n\nOpen Microsoft's official WebView2 download page now?",
                "WebView2 Runtime required",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download-section")
                    { UseShellExecute = true });
                }
                catch { }
            }
            Close();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "KinBridge startup"); Close(); }
    }

    private void Post(object data) => view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(data));

    private void Push(bool force = false)
    {
        try
        {
            var peers = node.DiscoverPeers();
            var theme = node.LoadSharedTheme();
            var apps = Packages.Names.Select(name =>
            {
                var peer = peers.FirstOrDefault(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase));
                int? pingMs = peerPings.TryGetValue(name, out var ping) ? ping.Ms : null;
                bool? pingOk = peerPings.TryGetValue(name, out ping) ? ping.Ok : null;
                return packages.Status(name, peer, appOffers.GetValueOrDefault(name), pingMs, pingOk);
            }).ToArray();
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            var (wallAccent, wallSurface) = SystemThemeProbe.GetWallpaperColors();
            string state = JsonSerializer.Serialize(new {
                apps, auto, lastCheck, lastPing, pipeError = lastPipeError, checking, installAutomatically, updateStatus, installedManager = InstalledManager,
                release = offer?.Tag, staged = staged != null, version = Version, launch = key?.GetValue("KinBridge") != null,
                preset = theme?.ActiveTheme ?? "PremiumGlass",
                accent = theme?.GlassAccent ?? "#78dfff",
                opacity = theme?.GlassOpacity ?? 55,
                radius = theme?.CornerRadius ?? 18,
                wallpaperEdges = theme?.WallpaperEdges ?? true,
                reactiveLight = theme?.ReactiveLight ?? true,
                circadianGlass = theme?.CircadianGlass ?? false,
                colorMatchMode = NormalizeColorMatchMode(theme?.ColorMatchMode),
                windowsAccent = SystemThemeProbe.GetWindowsAccentHex(),
                windowsLight = SystemThemeProbe.IsWindowsLightTheme(),
                wallpaperAccent = wallAccent,
                wallpaperSurface = wallSurface
            });
            if (force || state != previous) view.CoreWebView2.PostWebMessageAsJson(state);
            previous = state;
        }
        catch (Exception ex) { Post(new { error = ex.Message }); }
    }

    private async void Handle(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (busy || e.Source != Page) return;
        busy = true;
        string result = "";
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var data = doc.RootElement;
            string? action = data.GetProperty("action").GetString();
            int index = data.TryGetProperty("index", out var id) ? id.GetInt32() : 0;
            if ((uint)index >= (uint)Packages.Names.Length)
                throw new IOException("Unknown application.");
            var name = Packages.Names[index];
            if (checking && action is "install" or "remove" or "launch")
                throw new IOException("Wait for the update check to complete.");
            if (action == "ready")
            {
                if (auto) _ = CheckOnlineAsync();
                refresh.Start();
            }
            else if (action == "check")
            {
                _ = CheckOnlineAsync();
            }
            else if (action == "checkApp")
            {
                _ = CheckOnlineAsync(download: false, onlyApp: name);
            }
            else if (action == "downloadApp")
            {
                result = await DownloadAndInstallStandaloneAppAsync(name);
            }
            else if (action == "pingSuite")
            {
                await PingPeersAsync();
                result = "Suite ping complete.";
            }
            else if (action == "download" && InstalledManager && offer != null)
            {
                _ = CheckOnlineAsync(download: true);
            }
            else if (action == "cancelUpdate" && !checking)
            {
                DiscardStaged();
                updateStatus = "Update cancelled";
                SetOptions(auto, false);
            }
            else if (action == "auto")
            {
                SetOptions(data.GetProperty("enabled").GetBoolean(), installAutomatically);
            }
            else if (action == "autoInstall")
            {
                var enable = data.GetProperty("enabled").GetBoolean();
                SetOptions(enable || auto, enable);
            }
            else if (action == "startup")
            {
                using var key = Registry.CurrentUser.CreateSubKey(Run);
                var command = $"\"{Path.Combine(AppContext.BaseDirectory, "KinBridge.App.exe")}\"";
                if (key.GetValue("KinBridge") is string existing && existing != command)
                    throw new IOException("Another KinBridge copy owns the startup entry.");
                if (data.GetProperty("enabled").GetBoolean()) key.SetValue("KinBridge", command);
                else key.DeleteValue("KinBridge", false);
            }
            else if (action == "appStartup")
            {
                bool enable = data.GetProperty("enabled").GetBoolean();
                packages.SetStartupEnabled(name, enable);
                result = enable ? $"{name} will start with Windows." : $"{name} removed from Windows startup.";
            }
            else if (action == "theme")
            {
                var current = node.LoadSharedTheme();
                string requestedPreset = data.TryGetProperty("preset", out var pEl) ? pEl.GetString() ?? "PremiumGlass" : "PremiumGlass";
                string preset = ValidPresets.TryGetValue(requestedPreset, out var canonical) ? canonical : "PremiumGlass";
                int themeIdx = data.TryGetProperty("theme", out var tEl) ? tEl.GetInt32() : 0;
                string fallbackAccent = (uint)themeIdx < (uint)Accents.Length ? Accents[themeIdx] : Accents[0];
                string requestedAccent = data.TryGetProperty("accent", out var aEl) ? aEl.GetString() ?? "" : "";
                string accent = Regex.IsMatch(requestedAccent, @"\A#[0-9a-fA-F]{6}\z") ? requestedAccent.ToLowerInvariant() : fallbackAccent;
                bool wallpaperEdges = data.TryGetProperty("wallpaperEdges", out var wEl) ? wEl.GetBoolean() : current?.WallpaperEdges ?? true;
                bool reactiveLight = data.TryGetProperty("reactiveLight", out var rEl) ? rEl.GetBoolean() : current?.ReactiveLight ?? true;
                bool circadianGlass = data.TryGetProperty("circadianGlass", out var cEl) ? cEl.GetBoolean() : current?.CircadianGlass ?? false;
                string colorMatchMode = NormalizeColorMatchMode(data.TryGetProperty("colorMatchMode", out var mEl) ? mEl.GetString() : current?.ColorMatchMode);

                var theme = new KinSharedThemeState(preset,
                    Math.Clamp(data.GetProperty("opacity").GetInt32(), 4, 95),
                    accent, wallpaperEdges, reactiveLight, circadianGlass, "kinstudio",
                    DateTimeOffset.UtcNow, Math.Clamp(data.GetProperty("radius").GetInt32(), 0, 30), colorMatchMode);
                await node.PublishSharedThemeAsync(theme);
                if (!string.Equals(node.LoadSharedTheme()?.GlassAccent, theme.GlassAccent, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unable to save the shared theme.");
                result = "Shared theme saved.";
            }
            else if (action == "exportTheme")
            {
                var current = node.LoadSharedTheme() ?? new KinSharedThemeState(
                    "PremiumGlass", 55, "#78dfff", true, true, false, "kinstudio", DateTimeOffset.UtcNow, 18);
                var dlg = new SaveFileDialog
                {
                    Title = "Export KinStudio Theme",
                    Filter = "KinBridge Theme (*.json)|*.json",
                    FileName = "kinstudio-theme.json"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true }));
                    result = "Theme exported.";
                }
            }
            else if (action == "importTheme")
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Import KinStudio Theme",
                    Filter = "KinBridge Theme (*.json)|*.json"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    var loaded = JsonSerializer.Deserialize<KinSharedThemeState>(File.ReadAllText(dlg.FileName));
                    if (loaded == null || !ValidPresets.TryGetValue(loaded.ActiveTheme, out var canonical) ||
                        !Regex.IsMatch(loaded.GlassAccent ?? "", @"\A#[0-9a-fA-F]{6}\z"))
                        throw new IOException("Invalid theme file.");
                    var normalized = loaded with
                    {
                        ActiveTheme = canonical,
                        GlassOpacity = Math.Clamp(loaded.GlassOpacity, 4, 95),
                        GlassAccent = loaded.GlassAccent!.ToLowerInvariant(),
                        CornerRadius = loaded.CornerRadius is int cr ? Math.Clamp(cr, 0, 30) : 18,
                        ColorMatchMode = NormalizeColorMatchMode(loaded.ColorMatchMode),
                        UpdatedByApp = "kinstudio",
                        UpdatedUtc = DateTimeOffset.UtcNow
                    };
                    await node.PublishSharedThemeAsync(normalized);
                    result = "Imported theme applied.";
                }
            }
            else if (action == "install")
            {
                var selection = data.GetProperty("selection").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
                if (selection.Length != 2) return;
                bool startWithWindows = !data.TryGetProperty("startWithWindows", out var swEl) || swEl.GetBoolean();
                foreach (var app in Packages.Names.Where((_, i) => selection[i]))
                {
                    EnsureStopped(app);
                    await Task.Run(() => packages.Install(app));
                    if (startWithWindows)
                    {
                        try { packages.SetStartupEnabled(app, true); } catch { }
                    }
                }
                result = "Installation complete. Launch your apps from Applications or Start.";
            }
            else if (action == "remove")
            {
                if (MessageBox.Show(this, $"Uninstall {name} from Windows?\n\nYour settings and themes will stay saved.",
                    "KinBridge", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    bool wasRunning = node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (wasRunning)
                    {
                        await node.SendAsync(name.ToLowerInvariant(), KinBridgeTopics.RequestExit);
                        for (int attempt = 0; attempt < 25; attempt++)
                        {
                            await Task.Delay(100);
                            if (!node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                break;
                        }
                    }
                    EnsureStopped(name);
                    await Task.Run(() => packages.Remove(name));
                    result = $"{name} uninstalled.";
                }
            }
            else if (action == "launch")
            {
                EnsureStopped(name);
                packages.Launch(name);
                result = $"Starting {name}…";
            }
            else if (action == "stop")
            {
                if (!await node.SendAsync(name.ToLowerInvariant(), KinBridgeTopics.RequestExit))
                    throw new IOException($"Use Exit in the {name} tray menu.");
                result = $"Exit requested for {name}.";
            }
        }
        catch (Exception ex) { result = ex.Message; }
        finally
        {
            busy = false;
            Push(true);
            Post(new { complete = true, result });
        }
    }

    private static string NormalizeColorMatchMode(string? mode) =>
        mode?.ToLowerInvariant() switch
        {
            "windows" => "windows",
            "wallpaper" => "wallpaper",
            _ => "custom"
        };

    private void EnsureStopped(string name)
    {
        if (node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"Exit {name} first.");
    }
}
