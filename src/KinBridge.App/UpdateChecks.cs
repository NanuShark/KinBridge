using System.IO;
using System.Text.Json;

namespace KinBridge.Manager;

internal static class UpdateChecks
{
    public static int Run()
    {
        var current = new Version(1, 0, 0, 0);
        const string digest = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        static string Fixture(string tag, bool preview = false, bool draft = false) =>
            JsonSerializer.Serialize(new[] { new { tag_name = tag, prerelease = preview, draft, assets = new[] {
                new { name = "KinBridge-Setup.exe", state = "uploaded", size = 3, digest,
                    browser_download_url = $"https://github.com/NanuShark/kinbridge/releases/download/{tag}/KinBridge-Setup.exe" } } } });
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
                GitHubUpdates.CopyCheckedAsync(stream, Stream.Null, release, default).GetAwaiter().GetResult();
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
                    browser_download_url = $"https://github.com/NanuShark/kinbridge/releases/download/{tag}/{assetName}" } } } });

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

        return 0;
    }
}
