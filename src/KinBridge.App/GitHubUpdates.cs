using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinBridge.Manager;

internal sealed record ReleaseAsset(Version Number, bool Beta, string Tag, Uri Url, long Size, string Digest, Uri? SignatureUrl = null, string? ReleaseNotes = null);
internal sealed record AppReleaseStatus(
    string Name,
    Version? LatestVersion,
    bool Beta,
    string? Tag,
    ReleaseAsset? Asset,
    bool IsUpdateAvailable,
    bool FromSuiteRelease,
    string? ReleaseNotes = null);
internal sealed record SuiteReleaseCheck(
    ReleaseAsset? Manager,
    IReadOnlyDictionary<string, AppReleaseStatus> Apps);

internal static class GitHubUpdates
{
    private const string Repo = "CoreKin-Technologies/KinBridge";
    private const string Asset = "KinBridge-Setup.exe";
    private const long Limit = 1024L * 1024 * 1024;
    private const long MaxSignatureBytes = 4096;
    private static readonly object TrustLock = new();
    private static bool? _managerAuthenticodeSigned;
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    static GitHubUpdates()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("KinBridge/1.0");
    }

    private static string? ExtractNotes(JsonElement release)
    {
        if (!release.TryGetProperty("body", out var bodyEl) || bodyEl.ValueKind != JsonValueKind.String)
            return null;
        string notes = (bodyEl.GetString() ?? "").Trim();
        if (notes.Length == 0) return null;
        return notes.Length > 8000 ? notes[..8000] + "…" : notes;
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
                if (!string.Equals(item.GetProperty("browser_download_url").GetString(), url.AbsoluteUri, StringComparison.OrdinalIgnoreCase)) continue;
                var sigUrl = FindSignatureUrl(release.GetProperty("assets"), tag, Asset);
                best = new(number, preview, tag, url, bytes, digest[7..], sigUrl, ExtractNotes(release));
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
                if (!string.Equals(item.GetProperty("browser_download_url").GetString(), url.AbsoluteUri, StringComparison.OrdinalIgnoreCase)) continue;
                var sigUrl = FindSignatureUrl(release.GetProperty("assets"), tag, assetName);
                best = new(number, preview, tag, url, bytes, digest[7..], sigUrl, ExtractNotes(release));
                bestFromSuite = fromSuite;
            }
        }

        bool updateAvailable = best != null && installed != null && best.Number > installed;
        return new AppReleaseStatus(appName, best?.Number, best?.Beta ?? false, best?.Tag, best, updateAvailable, bestFromSuite, best?.ReleaseNotes);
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

    private static async Task<HttpResponseMessage> OpenAsync(Uri url, CancellationToken token, long rangeFrom = 0)
    {
        for (int redirects = 0; redirects < 4; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (rangeFrom > 0)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(rangeFrom, null);
            var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.OK ||
                (rangeFrom > 0 && response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable))
                return response;
            using (response)
            {
                if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not Uri next ||
                    !next.IsAbsoluteUri || next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort ||
                    next.UserInfo.Length != 0)
                    throw new IOException("Unexpected GitHub download response.");
                bool allowedHost = next.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" ||
                    (string.Equals(next.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
                     next.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase));
                if (!allowedHost)
                    throw new IOException("Unexpected GitHub download response.");
                url = next;
            }
        }
        throw new IOException("Too many redirects.");
    }

    internal static async Task<string> DownloadAsync(ReleaseAsset asset, string folder, CancellationToken token, Action<long, double>? report = null)
    {
        Directory.CreateDirectory(folder);
        string partFile = Path.Combine(folder, asset.Digest[..16].ToLowerInvariant() + ".part");
        string finalFile = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".exe");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));

        if (File.Exists(partFile))
        {
            long existingSize = new FileInfo(partFile).Length;
            if (existingSize > asset.Size)
            {
                File.Delete(partFile);
            }
            else if (existingSize == asset.Size)
            {
                string existingHash;
                await using (var check = File.Open(partFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                    existingHash = Convert.ToHexString(await SHA256.HashDataAsync(check, timeout.Token));
                if (existingHash.Equals(asset.Digest, StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(partFile, finalFile, overwrite: true);
                    report?.Invoke(asset.Size, 0);
                    return finalFile;
                }
                File.Delete(partFile);
            }
        }

        try
        {
            long existingLen = File.Exists(partFile) ? new FileInfo(partFile).Length : 0;
            var response = await OpenAsync(asset.Url, timeout.Token, existingLen);
            if (existingLen > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                if (File.Exists(partFile)) File.Delete(partFile);
                existingLen = 0;
                response = await OpenAsync(asset.Url, timeout.Token, 0);
            }

            using (response)
            {
                if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                    throw new IOException($"Unexpected GitHub download response ({(int)response.StatusCode}).");

                bool resumed = existingLen > 0 &&
                    response.StatusCode == HttpStatusCode.PartialContent &&
                    response.Content.Headers.ContentRange is { From: long from, Length: long totalLen } &&
                    from == existingLen &&
                    totalLen == asset.Size;

                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                if (resumed)
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using var output = new FileStream(partFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    byte[] preBuf = new byte[81920];
                    long hashed = 0;
                    while (hashed < existingLen)
                    {
                        int toRead = (int)Math.Min(preBuf.Length, existingLen - hashed);
                        int read = await output.ReadAsync(preBuf.AsMemory(0, toRead), timeout.Token);
                        if (read <= 0) throw new IOException("Partial download file was truncated.");
                        hash.AppendData(preBuf, 0, read);
                        hashed += read;
                    }
                    report?.Invoke(existingLen, 0);
                    await CopyCheckedAsync(input, output, asset, timeout.Token, report, existingLen, hash);
                }
                else
                {
                    await using var output = new FileStream(partFile, FileMode.Create, FileAccess.Write, FileShare.None);
                    await CopyCheckedAsync(input, output, asset, timeout.Token, report);
                }
            }

            File.Move(partFile, finalFile, overwrite: true);
            return finalFile;
        }
        catch (InvalidDataException)
        {
            try { if (File.Exists(partFile)) File.Delete(partFile); } catch { }
            throw;
        }
    }

    internal static async Task CopyCheckedAsync(
        Stream input,
        Stream output,
        ReleaseAsset asset,
        CancellationToken token,
        Action<long, double>? report = null,
        long initialOffset = 0,
        IncrementalHash? existingHash = null)
    {
        bool ownsHash = existingHash == null;
        var hash = existingHash ?? IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            long count = initialOffset, previous = initialOffset;
            double smoothedSpeed = 0;
            var interval = Stopwatch.StartNew();
            var buffer = new byte[81920];
            int length;
            while ((length = await input.ReadAsync(buffer, token)) > 0)
            {
                count += length;
                if (count > asset.Size) throw new InvalidDataException("Update exceeds its published size.");
                hash.AppendData(buffer, 0, length);
                await output.WriteAsync(buffer.AsMemory(0, length), token);
                if (interval.ElapsedMilliseconds >= 400 || count == asset.Size)
                {
                    double instSpeed = (count - previous) / Math.Max(interval.Elapsed.TotalSeconds, 0.001);
                    smoothedSpeed = smoothedSpeed <= 0 ? instSpeed : smoothedSpeed * 0.65 + instSpeed * 0.35;
                    report?.Invoke(count, smoothedSpeed);
                    previous = count;
                    interval.Restart();
                }
            }
            if (count != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Update did not match the published SHA-256 digest.");
        }
        finally
        {
            if (ownsHash) hash.Dispose();
        }
    }

    internal static void CheckIdentity(string file, string product, Version expected, bool? beta = null)
    {
        var info = FileVersionInfo.GetVersionInfo(file);
        if (info.ProductName?.Trim() != product || info.FileDescription?.Trim() != product + " Setup" ||
            !Version.TryParse(info.FileVersion?.Trim(), out var version) || version != expected ||
            (beta != null && info.ProductVersion?.Trim() != expected.ToString(3) + (beta.Value ? " Beta" : "")))
            throw new InvalidDataException("Unexpected installer product or version.");
    }

    private static Uri? FindSignatureUrl(JsonElement assets, string tag, string assetName)
    {
        string sigName = assetName + ".sig";
        var expectedUrl = new Uri($"https://github.com/{Repo}/releases/download/{tag}/{sigName}");
        foreach (var item in assets.EnumerateArray())
        {
            if (item.GetProperty("name").GetString() != sigName || item.GetProperty("state").GetString() != "uploaded") continue;
            long bytes = item.GetProperty("size").GetInt64();
            if (bytes is <= 0 or > MaxSignatureBytes) continue;
            if (!string.Equals(item.GetProperty("browser_download_url").GetString(), expectedUrl.AbsoluteUri, StringComparison.OrdinalIgnoreCase)) continue;
            return expectedUrl;
        }
        return null;
    }

    internal static async Task<string?> DownloadSignatureAsync(Uri? signatureUrl, CancellationToken token)
    {
        if (signatureUrl == null) return null;
        using var response = await OpenAsync(signatureUrl, token);
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[1024];
        int length;
        while ((length = await input.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + length > MaxSignatureBytes)
                throw new InvalidDataException("Release signature exceeds maximum allowed size.");
            memory.Write(buffer, 0, length);
        }
        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }

    internal static string BuildCanonicalPayload(string product, Version version, string sha256Hex) =>
        $"corekin-release-v1\nproduct={product}\nversion={version}\nsha256={sha256Hex.ToLowerInvariant()}\n";

    internal static void VerifyReleaseSignature(
        string file,
        string product,
        Version expectedVersion,
        string? signatureText,
        string? publicKeyPemOverride = null)
    {
        string pem = (publicKeyPemOverride ?? ReleaseKey.PublicKeyPem).Trim();
        if (pem.Length == 0)
            throw new InvalidDataException("Release signing public key is not configured.");
        if (string.IsNullOrWhiteSpace(signatureText))
            throw new InvalidDataException("Update blocked. Release signature (.sig) is missing.");

        string[] lines = signatureText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length != 2 || lines[0] != "corekin-sig-v1")
            throw new InvalidDataException("Update blocked. Release signature format is invalid.");

        byte[] sigBytes;
        try { sigBytes = Convert.FromBase64String(lines[1]); }
        catch (FormatException)
        {
            throw new InvalidDataException("Update blocked. Release signature encoding is invalid.");
        }

        string shaHex;
        using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            shaHex = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        byte[] payloadBytes = System.Text.Encoding.UTF8.GetBytes(BuildCanonicalPayload(product, expectedVersion, shaHex));
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(pem);
            if (!ecdsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                throw new InvalidDataException("Update blocked. Release signature verification failed.");
        }
        catch (InvalidDataException) { throw; }
        catch
        {
            throw new InvalidDataException("Update blocked. Release signature verification failed.");
        }
    }

    internal static bool IsManagerAuthenticodeSigned()
    {
        lock (TrustLock)
        {
            if (_managerAuthenticodeSigned.HasValue) return _managerAuthenticodeSigned.Value;
            var result = CheckManagerAuthenticodeSigned();
            if (result.HasValue) _managerAuthenticodeSigned = result.Value;
            return result ?? false;
        }
    }

    private static bool? CheckManagerAuthenticodeSigned()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(processPath) || !File.Exists(processPath)) return false;
            if (!VerifyFileAuthenticode(processPath)) return false;
            using var cert = GetSignerCertificate(processPath);
            return IsTrustedLeafCertificate(cert);
        }
        catch
        {
            // Do not permanently cache transient failures.
            return null;
        }
    }

    // Enforce Authenticode leaf-cert pinning when KinBridge itself is CA-signed;
    // otherwise verify the detached ECDSA P-256 release signature (.sig).
    internal static void VerifyReleaseTrust(string file, string product, Version expectedVersion, string? signatureText)
    {
        if (IsManagerAuthenticodeSigned())
            VerifyPublisher(file);
        else
            VerifyReleaseSignature(file, product, expectedVersion, signatureText);
    }

    // Validate Windows Authenticode and require the same leaf certificate as this signed manager.
    // Never grant trust to test certificates. Certificate rotation requires a manual upgrade.
    internal static void VerifyPublisher(string file)
    {
        string? managerPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(managerPath) || !File.Exists(managerPath) || !File.Exists(file))
            throw new InvalidDataException("Update blocked. A trusted signature matching the installed KinBridge is required.");

        if (!VerifyFileAuthenticode(managerPath) || !VerifyFileAuthenticode(file))
            throw new InvalidDataException("Update blocked. A trusted signature matching the installed KinBridge is required.");

        using var managerCert = GetSignerCertificate(managerPath);
        using var updateCert = GetSignerCertificate(file);
        if (!IsTrustedLeafCertificate(managerCert) || !IsTrustedLeafCertificate(updateCert))
            throw new InvalidDataException("Update blocked. A trusted signature matching the installed KinBridge is required.");

        if (!managerCert!.RawData.AsSpan().SequenceEqual(updateCert!.RawData))
            throw new InvalidDataException("Update blocked. A trusted signature matching the installed KinBridge is required.");
    }

    private static bool IsTrustedLeafCertificate(X509Certificate2? cert) =>
        cert is not null &&
        !string.Equals(cert.Subject, cert.Issuer, StringComparison.OrdinalIgnoreCase) &&
        !cert.Subject.Contains("LOCAL TEST", StringComparison.OrdinalIgnoreCase);

    private static X509Certificate2? GetSignerCertificate(string filePath)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var raw = X509Certificate.CreateFromSignedFile(filePath);
            return new X509Certificate2(raw);
#pragma warning restore SYSLIB0057
        }
        catch
        {
            return null;
        }
    }

    private static bool VerifyFileAuthenticode(string filePath)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = Marshal.StringToCoTaskMemUni(filePath),
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero
        };

        IntPtr fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00000040 | 0x00000800 // WTD_SAFER_FLAG | WTD_CACHE_ONLY_URL_RETRIEVAL
            };

            uint status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return status == 0;
        }
        finally
        {
            Marshal.FreeCoTaskMem(fileInfoPtr);
            if (fileInfo.pcwszFilePath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(fileInfo.pcwszFilePath);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
}
