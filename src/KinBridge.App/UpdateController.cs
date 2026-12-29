using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace KinBridge.Manager;

internal sealed partial class Manager
{
    private sealed record Options(bool Check, bool Install);
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(12) };
    private readonly CancellationTokenSource lifetime = new();
    private ReleaseAsset? offer;
    private readonly Dictionary<string, AppReleaseStatus> appOffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Ms, bool Ok)> peerPings = new(StringComparer.OrdinalIgnoreCase);
    private string? lastPipeError;
    private string lastPing = "Not pinged";
    private string? staged;
    private string? stagedSignature;
    private string updateStatus = "Not checked";
    private bool checking;
    private bool installAutomatically;
    private static readonly string UpdateFolder = Path.Combine(Data, "Updates");
    private static bool InstalledManager => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "KinBridge"),
        StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private void LoadOptions()
    {
        // Earlier preferences authorized only local checks, not network access.
        if (!File.Exists(Preferences)) return;
        try
        {
            var settings = JsonSerializer.Deserialize<Options>(File.ReadAllText(Preferences));
            auto = settings?.Check == true;
            installAutomatically = auto && InstalledManager && settings?.Install == true;
        }
        catch (JsonException) { }
    }

    private void SetOptions(bool check, bool install)
    {
        install = check && install && InstalledManager;
        File.WriteAllText(Preferences, JsonSerializer.Serialize(new Options(check, install)));
        auto = check;
        installAutomatically = install;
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
        if (checking || (onlyApp == null && download && staged != null) || lifetime.IsCancellationRequested) return;
        checking = true;
        updateStatus = onlyApp != null ? $"Checking {onlyApp} updates…" : "Checking GitHub…";
        Push(true);
        try
        {
            if (onlyApp == null && installAutomatically)
            {
                try { await UpdateClosedAppsAsync(); }
                catch (Exception ex)
                {
                    updateStatus = ex is InvalidDataException ? ex.Message : "Bundled app update failed; checking GitHub…";
                    Push(true);
                }
            }

            var installedMap = new Dictionary<string, Version?>(StringComparer.OrdinalIgnoreCase);
            foreach (string appName in Packages.Names)
                installedMap[appName] = packages.InstalledVersion(appName);

            bool beta = Version.EndsWith(" Beta", StringComparison.Ordinal);
            var suite = await GitHubUpdates.CheckSuiteAsync(beta, installedMap, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            lastCheck = DateTime.Now.ToShortTimeString();

            if (onlyApp != null)
            {
                if (suite.Apps.TryGetValue(onlyApp, out var appStatus))
                {
                    appOffers[onlyApp] = appStatus;
                    updateStatus = appStatus.IsUpdateAvailable && appStatus.LatestVersion != null
                        ? $"{onlyApp} v{appStatus.LatestVersion.ToString(3)} available on GitHub"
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

            offer = suite.Manager;
            foreach (var (name, status) in suite.Apps)
                appOffers[name] = status;

            int appUpdateCount = suite.Apps.Values.Count(a => a.IsUpdateAvailable);
            updateStatus = offer != null
                ? $"KinBridge {offer.Tag} available" + (appUpdateCount > 0 ? $" · {appUpdateCount} app update(s)" : "")
                : appUpdateCount > 0
                    ? $"KinBridge up to date · {appUpdateCount} app update(s)"
                    : "No newer eligible release";

            if (offer == null || staged != null || !InstalledManager || (!download && !installAutomatically)) return;
            updateStatus = "Downloading and verifying KinBridge…";
            Push(true);
            string? sig = GitHubUpdates.IsManagerAuthenticodeSigned()
                ? null
                : await GitHubUpdates.DownloadSignatureAsync(offer.SignatureUrl, lifetime.Token);
            var file = await GitHubUpdates.DownloadAsync(offer, UpdateFolder, lifetime.Token);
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
                updateStatus = "Verified update ready. Close KinBridge to install.";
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

    private async Task<string> DownloadAndInstallStandaloneAppAsync(string name)
    {
        if (packages.IsManaged(name))
            throw new IOException($"Managed {name} installs update from the KinBridge bundle.");
        if (packages.InstalledVersion(name) == null)
            throw new IOException($"Install {name} first.");
        EnsureStopped(name);
        if (!appOffers.TryGetValue(name, out var status) || !status.IsUpdateAvailable || status.Asset == null)
            throw new IOException($"No verified online update is available for {name}.");

        checking = true;
        updateStatus = $"Downloading and verifying {name}…";
        Push(true);
        string? file = null;
        try
        {
            string? sig = GitHubUpdates.IsManagerAuthenticodeSigned()
                ? null
                : await GitHubUpdates.DownloadSignatureAsync(status.Asset.SignatureUrl, lifetime.Token);
            file = await GitHubUpdates.DownloadAsync(status.Asset, UpdateFolder, lifetime.Token);
            await Task.Run(() =>
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                GitHubUpdates.CheckIdentity(file, name, status.Asset.Number);
                GitHubUpdates.VerifyReleaseTrust(file, name, status.Asset.Number, sig);
                packages.RunVerifiedSetup(file, name);
            });
            updateStatus = $"{name} updated to v{status.Asset.Number.ToString(3)}.";
            return updateStatus;
        }
        finally
        {
            if (file != null)
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            }
            checking = false;
            if (!lifetime.IsCancellationRequested) Push(true);
        }
    }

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
            peerPings[appName] = ((int)sw.ElapsedMilliseconds, ok);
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
            Process.Start(new ProcessStartInfo(staged, "/SILENT /NORESTART /SUPPRESSMSGBOXES")
                { UseShellExecute = false, WorkingDirectory = UpdateFolder })?.Dispose();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "KinBridge update blocked");
        }
    }
}
