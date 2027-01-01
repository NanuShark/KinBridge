using System.IO;
using System.Text.Json;

namespace KinBridge.Manager;

internal static class UpdateChecks
{
    public static int Run()
    {
        if (Manager.ShouldCheckAtStartup(false, true, []) ||
            !Manager.ShouldCheckAtStartup(true, true, []) ||
            !Manager.ShouldCheckAtStartup(true, true, ["--tray"]) ||
            !Manager.ShouldCheckAtStartup(true, true, ["--startup-launch"]) ||
            Manager.ShouldCheckAtStartup(true, true, ["--update-all"]) ||
            Manager.ShouldCheckAtStartup(true, true, ["--update-KinBar"])) return 59;
        if (!Manager.RestartArguments(null).EndsWith("/REOPEN=KinBridge") ||
            !Manager.RestartArguments("All").EndsWith("/REOPEN=All") ||
            !Manager.RestartArguments("KinDeck").EndsWith("/REOPEN=KinDeck")) return 60;
        var current = new Version(1, 0, 0, 0);
        const string digest = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        static string Fixture(string tag, bool preview = false, bool draft = false) =>
            JsonSerializer.Serialize(new[] { new { tag_name = tag, prerelease = preview, draft, assets = new[] {
                new { name = "KinBridge-Setup.exe", state = "uploaded", size = 3, digest,
                    browser_download_url = $"https://github.com/CoreKin-Technologies/kinbridge/releases/download/{tag}/KinBridge-Setup.exe" } } } });
        var latest = Fixture("v1.0.1");
        var release = GitHubUpdates.Select(latest, current, false);
        if (release?.Number != new Version(1, 0, 1, 0)) return 10;
        foreach (string input in new[] { Fixture("v1.0.0"), Fixture("v0.9.0"), Fixture("v2.0.0-beta", true),
            Fixture("v2.0.0", draft: true), Fixture("v2.0.0-beta"), latest.Replace("github.com", "example.org"),
            latest.Replace("KinBridge-Setup", "KinBar-Setup"), latest.Replace(digest, "bad") })
            if (GitHubUpdates.Select(input, current, false) != null) return 11;
        if (GitHubUpdates.Select(Fixture("v1.0.0"), current, true) == null ||
            GitHubUpdates.Select(Fixture("v1.0.1-beta", true), current, true) == null) return 12;
        foreach (string data in new[] { "abc", "ab", "abcd", "xyz" })
        {
            try
            {
                using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(data));
                long received = 0;
                double rate = 0;
                GitHubUpdates.CopyCheckedAsync(stream, Stream.Null, release, default,
                    (bytes, speed) => (received, rate) = (bytes, speed)).GetAwaiter().GetResult();
                if (received != release.Size || rate <= 0) return 36;
                if (data != "abc") return 13;
            }
            catch (InvalidDataException) when (data != "abc") { }
        }
        try
        {
            GitHubUpdates.VerifyPublisher(Path.Combine(AppContext.BaseDirectory, "Web", "manager.js"));
            return 14;
        }
        catch (InvalidDataException) { }

        // Per-app release checks: dedicated tags and suite release body parsing.
        static string AppFixture(string tag, string assetName, string body = "", bool preview = false, bool draft = false) =>
            JsonSerializer.Serialize(new[] { new { tag_name = tag, body, prerelease = preview, draft, assets = new[] {
                new { name = assetName, state = "uploaded", size = 3, digest,
                    browser_download_url = $"https://github.com/CoreKin-Technologies/kinbridge/releases/download/{tag}/{assetName}" } } } });

        var barUpdate = GitHubUpdates.SelectApp(AppFixture("kinbar-v0.5.3", "KinBar-Setup.exe"), "KinBar", new Version(0, 5, 2, 0), false);
        if (!barUpdate.IsUpdateAvailable || barUpdate.LatestVersion != new Version(0, 5, 3, 0) || barUpdate.FromSuiteRelease) return 15;

        var barSame = GitHubUpdates.SelectApp(AppFixture("kinbar-v0.5.2", "KinBar-Setup.exe"), "KinBar", new Version(0, 5, 2, 0), false);
        if (barSame.IsUpdateAvailable || barSame.LatestVersion != new Version(0, 5, 2, 0)) return 16;

        if (GitHubUpdates.SelectApp(AppFixture("kinbar-v0.5.4-beta", "KinBar-Setup.exe", preview: true), "KinBar", new Version(0, 5, 2, 0), false).IsUpdateAvailable) return 17;
        if (!GitHubUpdates.SelectApp(AppFixture("kinbar-v0.5.4-beta", "KinBar-Setup.exe", preview: true), "KinBar", new Version(0, 5, 2, 0), true).IsUpdateAvailable) return 18;

        var suiteBody = "Includes KinBar v0.5.3 and KinDeck v0.1.9.";
        var suiteBar = GitHubUpdates.SelectApp(AppFixture("v1.0.1", "KinBar-Setup.exe", body: suiteBody), "KinBar", new Version(0, 5, 2, 0), false);
        if (!suiteBar.IsUpdateAvailable || !suiteBar.FromSuiteRelease || suiteBar.LatestVersion != new Version(0, 5, 3, 0)) return 19;

        var suiteDeck = GitHubUpdates.SelectApp(AppFixture("v1.0.1", "KinDeck-Setup.exe", body: suiteBody), "KinDeck", new Version(0, 1, 8, 0), false);
        if (!suiteDeck.IsUpdateAvailable || !suiteDeck.FromSuiteRelease || suiteDeck.LatestVersion != new Version(0, 1, 9, 0)) return 20;

        var suiteMissingBody = GitHubUpdates.SelectApp(AppFixture("v1.0.1", "KinBar-Setup.exe", body: ""), "KinBar", new Version(0, 5, 2, 0), false);
        if (suiteMissingBody.LatestVersion != null || suiteMissingBody.IsUpdateAvailable) return 21;

        var badBarHost = AppFixture("kinbar-v0.5.3", "KinBar-Setup.exe").Replace("github.com", "example.org");
        if (GitHubUpdates.SelectApp(badBarHost, "KinBar", new Version(0, 5, 2, 0), false).LatestVersion != null) return 22;

        var badBarDigest = AppFixture("kinbar-v0.5.3", "KinBar-Setup.exe").Replace(digest, "bad");
        if (GitHubUpdates.SelectApp(badBarDigest, "KinBar", new Version(0, 5, 2, 0), false).LatestVersion != null) return 23;

        var wrongAsset = AppFixture("kinbar-v0.5.3", "KinDeck-Setup.exe");
        if (GitHubUpdates.SelectApp(wrongAsset, "KinBar", new Version(0, 5, 2, 0), false).LatestVersion != null) return 24;

        var pulseDedicated = GitHubUpdates.SelectApp(AppFixture("kinpulse-v0.1.1", "KinPulse-Setup.exe"), "KinPulse", new Version(0, 1, 0, 0), false);
        if (!pulseDedicated.IsUpdateAvailable || pulseDedicated.LatestVersion != new Version(0, 1, 1, 0) || pulseDedicated.FromSuiteRelease) return 37;

        var suite3Body = "Includes KinBar v0.5.3, KinDeck v0.1.10 and KinPulse v0.1.0.";
        var suitePulse = GitHubUpdates.SelectApp(AppFixture("v1.0.2", "KinPulse-Setup.exe", body: suite3Body), "KinPulse", new Version(0, 0, 9, 0), false);
        if (!suitePulse.IsUpdateAvailable || !suitePulse.FromSuiteRelease || suitePulse.LatestVersion != new Version(0, 1, 0, 0)) return 38;

        // Signature URL discovery (.sig) in Select / SelectApp
        string FixtureWithSig(string tag, string assetName, long sigSize, string sigHost = "https://github.com") =>
            JsonSerializer.Serialize(new[] { new { tag_name = tag, body = "", prerelease = false, draft = false, assets = new[] {
                new { name = assetName, state = "uploaded", size = 3L, digest,
                    browser_download_url = $"https://github.com/CoreKin-Technologies/kinbridge/releases/download/{tag}/{assetName}" },
                new { name = assetName + ".sig", state = "uploaded", size = sigSize, digest,
                    browser_download_url = $"{sigHost}/CoreKin-Technologies/kinbridge/releases/download/{tag}/{assetName}.sig" } } } });

        var withSig = GitHubUpdates.Select(FixtureWithSig("v1.0.1", "KinBridge-Setup.exe", 120), current, false);
        if (withSig?.SignatureUrl?.AbsoluteUri != "https://github.com/CoreKin-Technologies/KinBridge/releases/download/v1.0.1/KinBridge-Setup.exe.sig") return 25;
        if (GitHubUpdates.Select(FixtureWithSig("v1.0.1", "KinBridge-Setup.exe", 8192), current, false)?.SignatureUrl != null) return 26;
        if (GitHubUpdates.Select(FixtureWithSig("v1.0.1", "KinBridge-Setup.exe", 120, "https://example.org"), current, false)?.SignatureUrl != null) return 27;

        var appWithSig = GitHubUpdates.SelectApp(FixtureWithSig("kinbar-v0.5.3", "KinBar-Setup.exe", 120), "KinBar", new Version(0, 5, 2, 0), false);
        if (appWithSig.Asset?.SignatureUrl?.AbsoluteUri != "https://github.com/CoreKin-Technologies/KinBridge/releases/download/kinbar-v0.5.3/KinBar-Setup.exe.sig") return 28;
        var canonicalCase = GitHubUpdates.Select(FixtureWithSig("v1.0.1", "KinBridge-Setup.exe", 120).Replace("CoreKin-Technologies/kinbridge", "CoreKin-Technologies/KinBridge"), current, false);
        if (canonicalCase?.SignatureUrl?.AbsoluteUri != "https://github.com/CoreKin-Technologies/KinBridge/releases/download/v1.0.1/KinBridge-Setup.exe.sig") return 36;

        // ECDSA P-256 detached signature verification checks
        string tempFile = Path.Combine(Path.GetTempPath(), $"kinbridge-sigcheck-{Guid.NewGuid():N}.bin");
        try
        {
            byte[] sample = "abc"u8.ToArray();
            File.WriteAllBytes(tempFile, sample);
            string shaHex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sample)).ToLowerInvariant();
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            using var otherKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            string pubPem = key.ExportSubjectPublicKeyInfoPem();
            string otherPem = otherKey.ExportSubjectPublicKeyInfoPem();

            string payloadText = GitHubUpdates.BuildCanonicalPayload("KinBridge", new Version(1, 0, 1, 0), shaHex);
            byte[] derSig = key.SignData(
                System.Text.Encoding.UTF8.GetBytes(payloadText),
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence);
            string validSigText = $"corekin-sig-v1\n{Convert.ToBase64String(derSig)}\n";

            GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 1, 0), validSigText, pubPem);

            static bool Fails(Action action)
            {
                try { action(); return false; }
                catch (InvalidDataException) { return true; }
            }

            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBar", new Version(1, 0, 1, 0), validSigText, pubPem))) return 29;
            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 2, 0), validSigText, pubPem))) return 30;
            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 1, 0), validSigText, otherPem))) return 31;
            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 1, 0), null, pubPem))) return 32;
            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 1, 0), "bad-header\nAAAA", pubPem))) return 33;
            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 1, 0), validSigText, ""))) return 34;

            File.WriteAllBytes(tempFile, "xyz"u8.ToArray());
            if (!Fails(() => GitHubUpdates.VerifyReleaseSignature(tempFile, "KinBridge", new Version(1, 0, 1, 0), validSigText, pubPem))) return 35;
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }

        // Release notes extraction check (dedicated + suite + empty body)
        var notesJson = AppFixture("v1.0.2", "KinBridge-Setup.exe", body: "  ### What's new\n- Faster updates  ");
        var notesAsset = GitHubUpdates.Select(notesJson, current, false);
        if (notesAsset?.ReleaseNotes != "### What's new\n- Faster updates") return 39;
        var emptyNotesAsset = GitHubUpdates.Select(AppFixture("v1.0.2", "KinBridge-Setup.exe", body: "   "), current, false);
        if (emptyNotesAsset?.ReleaseNotes != null) return 40;
        var appNotesStatus = GitHubUpdates.SelectApp(AppFixture("kinbar-v0.5.5", "KinBar-Setup.exe", body: "- Polished glass"), "KinBar", new Version(0, 5, 4, 0), false);
        if (appNotesStatus.ReleaseNotes != "- Polished glass") return 41;
        if (suiteBar.ReleaseNotes != suiteBody) return 42;

        // Resumable CopyCheckedAsync check (pre-hashed prefix + remaining chunk)
        {
            using var validHash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            validHash.AppendData("ab"u8.ToArray());
            using var tail = new MemoryStream("c"u8.ToArray());
            long got = 0;
            GitHubUpdates.CopyCheckedAsync(tail, Stream.Null, release, default, (b, _) => got = b, initialOffset: 2, existingHash: validHash)
                .GetAwaiter().GetResult();
            if (got != 3) return 43;

            using var badHash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            badHash.AppendData("xb"u8.ToArray());
            using var badTail = new MemoryStream("c"u8.ToArray());
            try
            {
                GitHubUpdates.CopyCheckedAsync(badTail, Stream.Null, release, default, null, initialOffset: 2, existingHash: badHash)
                    .GetAwaiter().GetResult();
                return 44;
            }
            catch (InvalidDataException) { }
        }

        // SuiteBackup round-trip, exclusions, and security validation checks
        string backupRoot = Path.Combine(Path.GetTempPath(), $"kinbridge-backupcheck-{Guid.NewGuid():N}");
        try
        {
            string srcRoot = Path.Combine(backupRoot, "src");
            string dstRoot = Path.Combine(backupRoot, "dst");
            string zipPath = Path.Combine(backupRoot, "suite.zip");
            Directory.CreateDirectory(Path.Combine(srcRoot, "KinBar"));
            Directory.CreateDirectory(Path.Combine(srcRoot, "KinDeck"));
            Directory.CreateDirectory(Path.Combine(srcRoot, "KinPulse"));
            Directory.CreateDirectory(Path.Combine(srcRoot, "KinBridge", "WebView", "EBWebView"));
            Directory.CreateDirectory(Path.Combine(srcRoot, "KinBridge", "Updates"));
            Directory.CreateDirectory(Path.Combine(srcRoot, "KinBridge", "peers"));
            File.WriteAllText(Path.Combine(srcRoot, "KinBar", "config.json"), "{\"bar\":1}");
            File.WriteAllText(Path.Combine(srcRoot, "KinBar", "kinbar.log"), "noise");
            File.WriteAllText(Path.Combine(srcRoot, "KinBar", "temp.tmp"), "noise");
            File.WriteAllText(Path.Combine(srcRoot, "KinDeck", "fences.json"), "{\"deck\":2}");
            File.WriteAllText(Path.Combine(srcRoot, "KinPulse", "config.json"), "{\"pulse\":3}");
            File.WriteAllText(Path.Combine(srcRoot, "KinBridge", "shared-theme.json"), "{\"theme\":\"ClearGlass\"}");
            File.WriteAllText(Path.Combine(srcRoot, "KinBridge", "WebView", "EBWebView", "cache.dat"), "skip");
            File.WriteAllText(Path.Combine(srcRoot, "KinBridge", "Updates", "old.exe"), "skip");
            File.WriteAllText(Path.Combine(srcRoot, "KinBridge", "peers", "kinbar.json"), "skip");

            var created = SuiteBackup.Create(srcRoot, zipPath, "1.0.2 Beta");
            if (created.FileCount != 4) return 45;

            var restored = SuiteBackup.Restore(zipPath, dstRoot);
            if (restored.FileCount != 4 || restored.Apps.Count != 4) return 46;
            if (File.ReadAllText(Path.Combine(dstRoot, "KinBar", "config.json")) != "{\"bar\":1}") return 47;
            if (File.ReadAllText(Path.Combine(dstRoot, "KinDeck", "fences.json")) != "{\"deck\":2}") return 48;
            if (File.ReadAllText(Path.Combine(dstRoot, "KinPulse", "config.json")) != "{\"pulse\":3}") return 49;
            if (File.ReadAllText(Path.Combine(dstRoot, "KinBridge", "shared-theme.json")) != "{\"theme\":\"ClearGlass\"}") return 50;
            if (File.Exists(Path.Combine(dstRoot, "KinBar", "kinbar.log")) ||
                File.Exists(Path.Combine(dstRoot, "KinBar", "temp.tmp")) ||
                Directory.Exists(Path.Combine(dstRoot, "KinBridge", "WebView")) ||
                Directory.Exists(Path.Combine(dstRoot, "KinBridge", "Updates")) ||
                Directory.Exists(Path.Combine(dstRoot, "KinBridge", "peers"))) return 51;

            // Missing manifest rejected
            string noManifestZip = Path.Combine(backupRoot, "nomanifest.zip");
            using (var z = System.IO.Compression.ZipFile.Open(noManifestZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("KinBar/config.json");
                using var w = new StreamWriter(e.Open());
                w.Write("{}");
            }
            try { SuiteBackup.Restore(noManifestZip, dstRoot); return 52; }
            catch (InvalidDataException) { }

            // Zip-Slip rejected
            string slipZip = Path.Combine(backupRoot, "slip.zip");
            using (var z = System.IO.Compression.ZipFile.Open(slipZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var m = z.CreateEntry(SuiteBackup.ManifestName);
                using (var wm = new StreamWriter(m.Open()))
                    wm.Write("{\"schemaVersion\":1,\"createdUtc\":\"2026-12-30T00:00:00Z\",\"kinBridgeVersion\":\"1.0.2\",\"fileCount\":1}");
                var e = z.CreateEntry("../escape.txt");
                using var w = new StreamWriter(e.Open());
                w.Write("bad");
            }
            try { SuiteBackup.Restore(slipZip, dstRoot); return 53; }
            catch (InvalidDataException) { }
        }
        finally
        {
            try { if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true); } catch { }
        }

        // StaggeredStartup ordering, delay, skip-running, and resilience checks
        {
            var fullPlan = StaggeredStartup.BuildPlan(["KinPulse", "KinBar", "KinDeck"]);
            if (fullPlan.Count != 3 ||
                fullPlan[0] != ("KinBar", 0) ||
                fullPlan[1] != ("KinDeck", 2200) ||
                fullPlan[2] != ("KinPulse", 4400)) return 54;

            var subsetPlan = StaggeredStartup.BuildPlan(["KinPulse", "KinDeck", "Unknown"]);
            if (subsetPlan.Count != 2 ||
                subsetPlan[0] != ("KinDeck", 0) ||
                subsetPlan[1] != ("KinPulse", 2200)) return 55;

            var launchedOrder = new List<string>();
            int ran = StaggeredStartup.RunAsync(
                [("KinBar", 0), ("KinDeck", 0), ("KinPulse", 0)],
                app => app == "KinBar",
                app =>
                {
                    launchedOrder.Add(app);
                    if (app == "KinDeck") throw new InvalidOperationException("Simulated launch error");
                },
                CancellationToken.None).GetAwaiter().GetResult();
            if (ran != 1 || launchedOrder.Count != 2 || launchedOrder[0] != "KinDeck" || launchedOrder[1] != "KinPulse") return 56;
        }

        // SuiteDiagnostics smoke & report checks
        {
            var tb = SuiteDiagnostics.InspectTaskbar();
            if (string.IsNullOrWhiteSpace(tb.Summary)) return 57;
            var snap = SuiteDiagnostics.Collect(
                "1.0.2 Beta",
                Path.GetTempPath(),
                Path.GetTempPath(),
                Path.Combine(Path.GetTempPath(), "nonexistent-updates"),
                @"LOCAL\CoreKin.KinBridge.kinstudio.v1",
                true,
                2,
                "Now",
                null,
                true,
                true,
                false,
                "Now",
                "Up to date",
                false,
                true,
                true,
                ["KinBar", "KinDeck"]);
            string report = SuiteDiagnostics.FormatReport(snap, ["KinBar (PID 123, v0.5.4)"]);
            if (!report.Contains("CoreKin.KinBridge.kinstudio.v1") ||
                !report.Contains("[Taskbar & Guardian]") ||
                !report.Contains("OS:")) return 58;
        }

        // SuiteBackup hardening checks: reject trailing-dot extension bypass and unexpected folders/extensions.
        {
            string testRoot = Path.Combine(Path.GetTempPath(), $"kinbridge-bakcheck-{Guid.NewGuid():N}");
            string badZip = Path.Combine(testRoot, "bad.zip");
            string restoreDir = Path.Combine(testRoot, "restore");
            try
            {
                Directory.CreateDirectory(testRoot);
                static void WriteZip(string path, string entryName, string content = "x")
                {
                    using var fs = File.Create(path);
                    using var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
                    var m = zip.CreateEntry(SuiteBackup.ManifestName);
                    using (var mw = new StreamWriter(m.Open()))
                        mw.Write("""{"schemaVersion":1,"createdUtc":"2026-12-31T00:00:00Z","kinBridgeVersion":"1.0.2","fileCount":1}""");
                    var e = zip.CreateEntry(entryName);
                    using var ew = new StreamWriter(e.Open());
                    ew.Write(content);
                }

                foreach (string badEntry in new[] { "KinBar/evil.exe.", "KinBar/run.ps1", "UnknownApp/config.json", "evil.json" })
                {
                    WriteZip(badZip, badEntry);
                    try
                    {
                        SuiteBackup.Restore(badZip, restoreDir);
                        return 59;
                    }
                    catch (InvalidDataException) { }
                }
            }
            finally
            {
                try { if (Directory.Exists(testRoot)) Directory.Delete(testRoot, recursive: true); } catch { }
            }
        }

        return 0;
    }
}
