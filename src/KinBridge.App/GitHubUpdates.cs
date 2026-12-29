using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinBridge.Manager;

internal sealed record ReleaseAsset(Version Number, bool Beta, string Tag, Uri Url, long Size, string Digest);
internal sealed record AppReleaseStatus(
    string Name,
    Version? LatestVersion,
    bool Beta,
    string? Tag,
    ReleaseAsset? Asset,
    bool IsUpdateAvailable,
    bool FromSuiteRelease);
internal sealed record SuiteReleaseCheck(
    ReleaseAsset? Manager,
    IReadOnlyDictionary<string, AppReleaseStatus> Apps);

internal static class GitHubUpdates
{
    private const string Repo = "NanuShark/kinbridge";
    private const string Asset = "KinBridge-Setup.exe";
    private const long Limit = 1024L * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    static GitHubUpdates()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("KinBridge/1.0");
    }

    internal static ReleaseAsset? Select(string json, Version current, bool beta)
    {
        using var releases = JsonDocument.Parse(json);
        ReleaseAsset? best = null;
        foreach (var release in releases.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var match = Regex.Match(tag, @"\Av([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})(-beta)?\z");
            if (!match.Success || !Version.TryParse(match.Groups[1].Value + ".0", out var number)) continue;
            bool preview = match.Groups[2].Success;
            if (preview != release.GetProperty("prerelease").GetBoolean() || (preview && !beta)) continue;
            if (number < current || (number == current && (!beta || preview))) continue;
            if (best != null && (number < best.Number || (number == best.Number && !best.Beta))) continue;
            foreach (var item in release.GetProperty("assets").EnumerateArray())
            {
                if (item.GetProperty("name").GetString() != Asset || item.GetProperty("state").GetString() != "uploaded") continue;
                if (!item.TryGetProperty("digest", out var hash) || hash.GetString() is not string digest ||
                    !Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z")) continue;
                long bytes = item.GetProperty("size").GetInt64();
                if (bytes is <= 0 or > Limit) continue;
                var url = new Uri($"https://github.com/{Repo}/releases/download/{tag}/{Asset}");
                if (item.GetProperty("browser_download_url").GetString() != url.AbsoluteUri) continue;
                best = new(number, preview, tag, url, bytes, digest[7..]);
            }
        }
        return best;
    }

    internal static AppReleaseStatus SelectApp(string json, string appName, Version? installed, bool beta)
    {
        string assetName = appName + "-Setup.exe";
        string appTagPattern = $@"\A{Regex.Escape(appName)}-v([0-9]{{1,5}}\.[0-9]{{1,5}}\.[0-9]{{1,5}})(-beta)?\z";
        string bodyVersionPattern = $@"\b{Regex.Escape(appName)}\s+v([0-9]{{1,5}}\.[0-9]{{1,5}}\.[0-9]{{1,5}})\b";

        using var releases = JsonDocument.Parse(json);
        ReleaseAsset? best = null;
        bool bestFromSuite = false;
        foreach (var release in releases.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            bool prerelease = release.GetProperty("prerelease").GetBoolean();

            Version? number = null;
            bool preview = false;
            bool fromSuite = false;

            var appMatch = Regex.Match(tag, appTagPattern, RegexOptions.IgnoreCase);
            if (appMatch.Success)
            {
                preview = appMatch.Groups[2].Success;
                if (preview != prerelease || (preview && !beta)) continue;
                if (!Version.TryParse(appMatch.Groups[1].Value + ".0", out number)) continue;
            }
            else
            {
                var suiteMatch = Regex.Match(tag, @"\Av([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})(-beta)?\z");
                if (!suiteMatch.Success) continue;
                preview = suiteMatch.Groups[2].Success;
                if (preview != prerelease || (preview && !beta)) continue;
                if (!release.TryGetProperty("body", out var bodyEl) || bodyEl.GetString() is not string body) continue;
                var bodyMatch = Regex.Match(body, bodyVersionPattern, RegexOptions.IgnoreCase);
                if (!bodyMatch.Success || !Version.TryParse(bodyMatch.Groups[1].Value + ".0", out number)) continue;
                fromSuite = true;
            }

            if (best != null && (number < best.Number || (number == best.Number && !best.Beta && preview) || (number == best.Number && best.Beta == preview && !bestFromSuite && fromSuite)))
                continue;

            foreach (var item in release.GetProperty("assets").EnumerateArray())
            {
                if (item.GetProperty("name").GetString() != assetName || item.GetProperty("state").GetString() != "uploaded") continue;
                if (!item.TryGetProperty("digest", out var hash) || hash.GetString() is not string digest ||
                    !Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z")) continue;
                long bytes = item.GetProperty("size").GetInt64();
                if (bytes is <= 0 or > Limit) continue;
                var url = new Uri($"https://github.com/{Repo}/releases/download/{tag}/{assetName}");
                if (item.GetProperty("browser_download_url").GetString() != url.AbsoluteUri) continue;
                best = new(number, preview, tag, url, bytes, digest[7..]);
                bestFromSuite = fromSuite;
            }
        }

        bool updateAvailable = best != null && installed != null && best.Number > installed;
        return new AppReleaseStatus(appName, best?.Number, best?.Beta ?? false, best?.Tag, best, updateAvailable, bestFromSuite);
    }

    internal static async Task<ReleaseAsset?> CheckAsync(bool beta, CancellationToken token)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30", token);
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException($"GitHub returned {(int)response.StatusCode}.");
        return Select(await response.Content.ReadAsStringAsync(token), typeof(Manager).Assembly.GetName().Version!, beta);
    }

    internal static async Task<SuiteReleaseCheck> CheckSuiteAsync(
        bool beta,
        IReadOnlyDictionary<string, Version?> installedApps,
        CancellationToken token)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30", token);
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException($"GitHub returned {(int)response.StatusCode}.");
        string json = await response.Content.ReadAsStringAsync(token);
        var manager = Select(json, typeof(Manager).Assembly.GetName().Version!, beta);
        var apps = new Dictionary<string, AppReleaseStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, installed) in installedApps)
            apps[name] = SelectApp(json, name, installed, beta);
        return new SuiteReleaseCheck(manager, apps);
    }

    private static async Task<HttpResponseMessage> OpenAsync(Uri url, CancellationToken token)
    {
        for (int redirects = 0; redirects < 4; redirects++)
        {
            var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not Uri next ||
                    !next.IsAbsoluteUri || next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort ||
                    next.UserInfo.Length != 0 || next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new IOException("Unexpected GitHub download response.");
                url = next;
            }
        }
        throw new IOException("Too many redirects.");
    }

    internal static async Task<string> DownloadAsync(ReleaseAsset asset, string folder, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".exe");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            using var response = await OpenAsync(asset.Url, timeout.Token);
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await CopyCheckedAsync(input, output, asset, timeout.Token);
            return file;
        }
        catch { File.Delete(file); throw; }
    }

    internal static async Task CopyCheckedAsync(Stream input, Stream output, ReleaseAsset asset, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long count = 0;
        var buffer = new byte[81920];
        int length;
        while ((length = await input.ReadAsync(buffer, token)) > 0)
        {
            count += length;
            if (count > asset.Size) throw new InvalidDataException("Update exceeds its published size.");
            hash.AppendData(buffer, 0, length);
            await output.WriteAsync(buffer.AsMemory(0, length), token);
        }
        if (count != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update did not match the published SHA-256 digest.");
    }

    internal static void CheckIdentity(string file, string product, Version expected, bool? beta = null)
    {
        var info = FileVersionInfo.GetVersionInfo(file);
        if (info.ProductName?.Trim() != product || info.FileDescription?.Trim() != product + " Setup" ||
            !Version.TryParse(info.FileVersion?.Trim(), out var version) || version != expected ||
            (beta != null && info.ProductVersion?.Trim() != expected.ToString(3) + (beta.Value ? " Beta" : "")))
            throw new InvalidDataException("Unexpected installer product or version.");
    }

    // Validate Windows Authenticode and require the same leaf certificate as this signed manager.
    // Never grant trust to test certificates. Certificate rotation requires a manual upgrade.
    internal static void VerifyPublisher(string file)
    {
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
            @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
        command.Environment["KIN_MANAGER_FILE"] = Environment.ProcessPath!;
        command.Environment["KIN_UPDATE_FILE"] = file;
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", """
            $ErrorActionPreference = 'Stop'
            $manager = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:KIN_MANAGER_FILE
            $update = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:KIN_UPDATE_FILE
            if ($manager.Status -ne 'Valid' -or $update.Status -ne 'Valid') { exit 1 }
            $cert = $manager.SignerCertificate
            if (!$cert -or $cert.Subject -eq $cert.Issuer -or $cert.Subject -like '*LOCAL TEST*') { exit 2 }
            if ([Convert]::ToBase64String($cert.RawData) -cne [Convert]::ToBase64String($update.SignerCertificate.RawData)) { exit 3 }
            exit 0
            """ }) command.ArgumentList.Add(argument);
        using var check = Process.Start(command) ?? throw new IOException("Windows signature verification unavailable.");
        if (!check.WaitForExit(60000) || check.ExitCode != 0)
            throw new InvalidDataException("Update blocked. A trusted signature matching the installed KinBridge is required.");
    }
}
