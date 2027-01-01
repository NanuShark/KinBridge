using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace KinBridge.Manager;

internal sealed partial class Manager
{
    private sealed record Options(
        bool Check,
        bool Install,
        bool TrayMode = false,
        bool CoordinatedStartup = false,
        string[]? StaggeredApps = null);
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(12) };
    private readonly CancellationTokenSource lifetime = new();
    private ReleaseAsset? offer;
    private readonly Dictionary<string, AppReleaseStatus> appOffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Pid, int Ms, bool Ok)> peerPings = new(StringComparer.OrdinalIgnoreCase);
    private string? lastPipeError;
    private string lastPing = "Not pinged";
    private string? resumeApp;
    private object? transfer;
    private string? staged;
    private string? stagedSignature;
    private string updateStatus = "Not checked";
    private bool checking;
    private bool installAutomatically;
    private bool trayMode;
    private bool coordinatedStartup;
    private List<string> staggeredApps = [];
    private static readonly string UpdateFolder = Path.Combine(Data, "Updates");
    private static bool InstalledManager => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "KinBridge"),
        StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    internal static bool ShouldCheckAtStartup(bool enabled, bool installed, string[] args) =>
        enabled && !(installed && (args.Contains("--update-all") ||
            Packages.Names.Any(name => args.Contains("--update-" + name))));

    internal static string RestartArguments(string? resume) =>
        $"/SILENT /NORESTART /SUPPRESSMSGBOXES /REOPEN={resume ?? "KinBridge"}";

    private void LoadOptions()
    {
        // Earlier preferences authorized only local checks, not network access.
        if (!File.Exists(Preferences)) return;
        try
        {
            var settings = JsonSerializer.Deserialize<Options>(File.ReadAllText(Preferences));
            auto = settings?.Check == true;
            installAutomatically = auto && InstalledManager && settings?.Install == true;
            trayMode = settings?.TrayMode == true;
            coordinatedStartup = settings?.CoordinatedStartup == true;
            staggeredApps = settings?.StaggeredApps?
                .Where(n => Packages.Names.Contains(n, StringComparer.OrdinalIgnoreCase))
                .Select(n => Packages.Names.First(p => p.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];
        }
        catch (JsonException) { }
    }

    private void SaveOptions()
    {
        try
        {
            Directory.CreateDirectory(Data);
            string tmp = $"{Preferences}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Options(
                auto, installAutomatically, trayMode, coordinatedStartup, staggeredApps.ToArray())));
            File.Move(tmp, Preferences, overwrite: true);
        }
        catch { }
    }

    private void SetOptions(bool check, bool install)
    {
        install = check && install && InstalledManager;
        auto = check;
        installAutomatically = install;
        SaveOptions();
        if (!install && staged != null)
        {
            DiscardStaged();
            updateStatus = "Download cancelled";
        }
        if (check) _ = CheckOnlineAsync();
    }

    private void DiscardStaged()
    {
        string? file = staged;
        staged = null;
        resumeApp = null;
        stagedSignature = null;
        if (file == null) return;
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch { }
    }

    private static void CleanupOldStagedUpdates()
    {
        try
        {
            if (!Directory.Exists(UpdateFolder)) return;
            foreach (string file in Directory.EnumerateFiles(UpdateFolder, "*.exe"))
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            DateTime cutoff = DateTime.UtcNow.AddDays(-7);
            foreach (string part in Directory.EnumerateFiles(UpdateFolder, "*.part"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(part) < cutoff)
                        File.Delete(part);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch { }
    }

    private async Task UpdateClosedAppsAsync()
    {
        foreach (string name in Packages.Names)
        {
            if (!installAutomatically || lifetime.IsCancellationRequested) return;
            if (!packages.CanAutoUpdate(name)) continue;
            if (node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            updateStatus = $"Updating {name}…";
            Push(true);
            await Task.Run(() => packages.UpdateManaged(name));
        }
    }

    private async Task CheckOnlineAsync(bool download = false, string? onlyApp = null)
    {
        if (checking || (onlyApp == null && staged != null) || lifetime.IsCancellationRequested) return;
        checking = true;
        updateStatus = onlyApp != null ? $"Checking {onlyApp} updates…" : "Checking for updates…";
        Push(true);
        try
        {
            if (onlyApp == null && installAutomatically)
            {
                try { await UpdateClosedAppsAsync(); }
                catch (Exception ex)
                {
                    updateStatus = ex is InvalidDataException ? ex.Message : "Bundled app update failed; checking online…";
                    Push(true);
                }
            }

            var installedMap = new Dictionary<string, Version?>(StringComparer.OrdinalIgnoreCase);
            foreach (string appName in Packages.Names)
                installedMap[appName] = packages.InstalledVersion(appName);

            bool beta = Version.EndsWith(" Beta", StringComparison.Ordinal);
            var suite = await GitHubUpdates.CheckSuiteAsync(beta, installedMap, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            if (staged == null) offer = suite.Manager;
            lastCheck = DateTime.Now.ToShortTimeString();

            if (onlyApp != null)
            {
                if (suite.Apps.TryGetValue(onlyApp, out var appStatus))
                {
                    appOffers[onlyApp] = appStatus;
                    updateStatus = appStatus.IsUpdateAvailable && appStatus.LatestVersion != null
                        ? $"{onlyApp} v{appStatus.LatestVersion.ToString(3)} available"
                        : appStatus.LatestVersion != null
                            ? $"{onlyApp} is up to date (v{appStatus.LatestVersion.ToString(3)})"
                            : $"No online release found for {onlyApp}";
                }
                else
                {
                    updateStatus = $"No online release found for {onlyApp}";
                }
                return;
            }

            foreach (var (name, status) in suite.Apps)
                appOffers[name] = status;

            int appUpdateCount = suite.Apps.Values.Count(a => a.IsUpdateAvailable);
            updateStatus = offer != null
                ? $"KinBridge {offer.Tag} available" + (appUpdateCount > 0 ? $" · {appUpdateCount} app update(s)" : "")
                : appUpdateCount > 0
                    ? $"KinBridge up to date · {appUpdateCount} app update(s)"
                    : "No newer eligible release";

            if (offer == null && installAutomatically && !lifetime.IsCancellationRequested)
            {
                foreach (var (name, status) in suite.Apps)
                {
                    if (!status.IsUpdateAvailable || status.Asset == null) continue;
                    var livePeers = node.DiscoverPeers();
                    if (livePeers.Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                    try
                    {
                        var bundled = packages.PackageVersion(name);
                        if (bundled != null && status.LatestVersion != null && bundled >= status.LatestVersion && packages.CanAutoUpdate(name))
                        {
                            await Task.Run(() => packages.UpdateManaged(name));
                            continue;
                        }
                        await DownloadAndInstallAppCoreAsync(name, status, skipIfRunning: true);
                    }
                    catch
                    {
                        // Isolate individual app auto-update failures so other apps still update.
                    }
                }
            }

            if (offer == null || staged != null || !InstalledManager || (!download && !installAutomatically)) return;
            updateStatus = "Downloading and verifying KinBridge…";
            Push(true);
            string? sig = GitHubUpdates.IsManagerAuthenticodeSigned()
                ? null
                : await GitHubUpdates.DownloadSignatureAsync(offer.SignatureUrl, lifetime.Token);
            var file = await DownloadAsync("KinBridge", offer);
            try
            {
                await Task.Run(() =>
                {
                    GitHubUpdates.CheckIdentity(file, "KinBridge", offer.Number, offer.Beta);
                    GitHubUpdates.VerifyReleaseTrust(file, "KinBridge", offer.Number, sig);
                });
                if (lifetime.IsCancellationRequested || (!download && !installAutomatically))
                {
                    File.Delete(file);
                    updateStatus = "Download cancelled";
                    return;
                }
                staged = file;
                stagedSignature = sig;
                updateStatus = "KinBridge update ready to install.";
            }
            catch { File.Delete(file); throw; }
        }
        catch (Exception ex)
        {
            updateStatus = ex is InvalidDataException ? ex.Message :
                "Update check incomplete. Try again later or use the bundled installers.";
        }
        finally
        {
            checking = false;
            if (!lifetime.IsCancellationRequested) Push(true);
        }
    }

    private async Task<string> DownloadAndInstallAppCoreAsync(string name, AppReleaseStatus status, bool skipIfRunning = false)
    {
        if (status.Asset == null)
            throw new IOException($"No verified online update is available for {name}.");

        updateStatus = $"Downloading and verifying {name}\u2026";
        Push(true);
        string? file = null;
        try
        {
            string? sig = GitHubUpdates.IsManagerAuthenticodeSigned()
                ? null
                : await GitHubUpdates.DownloadSignatureAsync(status.Asset.SignatureUrl, lifetime.Token);
            file = await DownloadAsync(name, status.Asset);
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            await Task.Run(() =>
            {
                GitHubUpdates.CheckIdentity(file, name, status.Asset.Number);
                GitHubUpdates.VerifyReleaseTrust(file, name, status.Asset.Number, sig);
            });
            if (skipIfRunning && node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return updateStatus = $"{name} update downloaded; close {name} to apply.";
            await ApplyAppUpdateAsync(name, () => packages.RunVerifiedSetup(file, name), status.Asset.Number);
            updateStatus = $"{name} updated to v{status.Asset.Number.ToString(3)}.";
            return updateStatus;
        }
        finally
        {
            if (file != null)
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            }
        }
    }

    private async Task<string> DownloadAndInstallAppAsync(string name)
    {
        if (packages.InstalledVersion(name) == null)
            throw new IOException($"Install {name} first.");

        if (!appOffers.TryGetValue(name, out var status) || !status.IsUpdateAvailable || status.Asset == null)
            throw new IOException($"No verified online update is available for {name}.");

        checking = true;
        try
        {
            return await DownloadAndInstallAppCoreAsync(name, status);
        }
        catch (Exception ex)
        {
            updateStatus = ex.Message;
            throw;
        }
        finally
        {
            checking = false;
            if (!lifetime.IsCancellationRequested) Push(true);
        }
    }

    private async Task<string> UpdateAllAsync(bool fromRestart = false)
    {
        if (!fromRestart && offer != null && InstalledManager)
        {
            if (staged == null) await CheckOnlineAsync(download: true);
            if (staged != null)
            {
                resumeApp = "All";
                return updateStatus = "Restart KinBridge to install the update and continue updating your apps.";
            }
            return updateStatus;
        }

        if (fromRestart)
        {
            try
            {
                var installedMap = new Dictionary<string, Version?>(StringComparer.OrdinalIgnoreCase);
                foreach (string appName in Packages.Names)
                    installedMap[appName] = packages.InstalledVersion(appName);
                bool beta = Version.EndsWith(" Beta", StringComparison.Ordinal);
                var suite = await GitHubUpdates.CheckSuiteAsync(beta, installedMap, lifetime.Token);
                foreach (var (k, v) in suite.Apps) appOffers[k] = v;
            }
            catch { }
        }

        checking = true;
        var updated = new List<string>();
        try
        {
            foreach (string appName in Packages.Names)
            {
                var installed = packages.InstalledVersion(appName);
                if (installed == null) continue;
                var bundled = packages.PackageVersion(appName);
                var online = appOffers.GetValueOrDefault(appName);
                if (online is { IsUpdateAvailable: true, Asset: not null, LatestVersion: not null } &&
                    (bundled == null || online.LatestVersion > bundled))
                {
                    await DownloadAndInstallAppCoreAsync(appName, online);
                    updated.Add(appName);
                }
                else if (packages.CanUpdateManaged(appName) && bundled != null)
                {
                    await ApplyAppUpdateAsync(appName, () => packages.UpdateManaged(appName, manual: true), bundled);
                    updated.Add(appName);
                }
            }
            updateStatus = updated.Count switch
            {
                0 => "All apps are up to date.",
                1 => $"{updated[0]} updated.",
                2 => $"{updated[0]} and {updated[1]} updated.",
                _ => $"{string.Join(", ", updated.Take(updated.Count - 1))} and {updated[^1]} updated."
            };
            return updateStatus;
        }
        catch (Exception ex)
        {
            updateStatus = ex.Message;
            throw;
        }
        finally
        {
            checking = false;
            if (!lifetime.IsCancellationRequested) Push(true);
        }
    }

    private async Task<string> DownloadAsync(string name, ReleaseAsset asset)
    {
        updateStatus = $"Downloading {name}\u2026";
        transfer = new { bytes = 0, total = asset.Size, speed = 0 };
        Push(true);
        try
        {
            return await GitHubUpdates.DownloadAsync(asset, UpdateFolder, lifetime.Token, (bytes, speed) =>
            {
                if (lifetime.IsCancellationRequested) return;
                transfer = new { bytes, total = asset.Size, speed };
                Post(new { progress = transfer });
            });
        }
        finally
        {
            transfer = null;
            updateStatus = $"Verifying {name}\u2026";
            if (!lifetime.IsCancellationRequested) Push(true);
        }
    }

    private async Task ApplyAppUpdateAsync(string name, Action install, Version expected)
    {
        var peer = node.DiscoverPeers().FirstOrDefault(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase));
        Process? process = null;
        bool wasRunning = false;
        try
        {
            if (peer != null)
            {
                try { process = Process.GetProcessById(peer.Pid); }
                catch (ArgumentException) { process = null; }
            }

            if (process != null && !process.HasExited)
            {
                string? procPath = null;
                try { procPath = process.MainModule?.FileName; }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
                if (!string.IsNullOrEmpty(procPath) &&
                    !string.Equals(procPath, packages.InstalledExe(name), StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Another copy of {name} is running. Close it and retry.");
                }
                wasRunning = true;
                updateStatus = $"Closing {name}\u2026";
                Push(true);
                await node.SendAsync(name.ToLowerInvariant(), KinBridgeTopics.RequestExit);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { throw new IOException($"{name} is still running. Close it and retry."); }
            }
        }
        finally
        {
            process?.Dispose();
        }
        bool hadStartup = packages.IsStartupEnabled(name);
        try
        {
            updateStatus = $"Installing {name}\u2026";
            Push(true);
            if (name.Equals("KinPulse", StringComparison.OrdinalIgnoreCase))
                Packages.StopKinPulseSensorDaemon();
            await Task.Run(install);
            if (packages.InstalledVersion(name) != expected)
                throw new IOException($"Could not confirm the {name} update.");
            if (hadStartup)
            {
                try { packages.SetStartupEnabled(name, true); } catch { }
            }
            appOffers.Remove(name);
        }
        finally
        {
            if (wasRunning)
            {
                try { packages.Launch(name); } catch { }
            }
        }
    }

    private async Task<string> UpdateBundleAsync(string name)
    {
        if (!packages.CanUpdateManaged(name))
            return updateStatus = $"No newer bundled version of {name} is available.";
        checking = true;
        try
        {
            await ApplyAppUpdateAsync(name, () => packages.UpdateManaged(name, manual: true), packages.PackageVersion(name)!);
            return updateStatus = $"{name} updated.";
        }
        catch (Exception ex)
        {
            updateStatus = ex.Message;
            throw;
        }
        finally { checking = false; }
    }

    // A newly opened app has no ping result until this process has been checked.
    private (int Ms, bool Ok)? LastPingFor(KinBridgePeerInfo? peer) =>
        peer != null && peerPings.TryGetValue(peer.AppId, out var ping) && peer.Pid == ping.Pid
            ? (ping.Ms, ping.Ok) : null;

    private async Task PingPeersAsync()
    {
        var peers = node.DiscoverPeers();
        foreach (string appName in Packages.Names)
        {
            var peer = peers.FirstOrDefault(p => p.AppId.Equals(appName, StringComparison.OrdinalIgnoreCase));
            if (peer == null)
            {
                peerPings.Remove(appName);
                continue;
            }
            var sw = Stopwatch.StartNew();
            bool ok = await node.SendAsync(peer.AppId, KinBridgeTopics.Ping, 400, lifetime.Token);
            sw.Stop();
            peerPings[appName] = (peer.Pid, (int)sw.ElapsedMilliseconds, ok);
        }
        lastPing = DateTime.Now.ToShortTimeString();
        Push(true);
    }

    private void InstallOnExit()
    {
        if (staged == null || offer == null || !InstalledManager) return;
        try
        {
            // Deny writes/deletion between the final checks and Windows opening the image.
            using var stream = File.Open(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(offer.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Staged update changed.");
            GitHubUpdates.CheckIdentity(staged, "KinBridge", offer.Number, offer.Beta);
            GitHubUpdates.VerifyReleaseTrust(staged, "KinBridge", offer.Number, stagedSignature);
            Process.Start(new ProcessStartInfo(staged, RestartArguments(resumeApp))
                { UseShellExecute = false, WorkingDirectory = UpdateFolder })?.Dispose();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "KinBridge update blocked");
        }
    }
}
