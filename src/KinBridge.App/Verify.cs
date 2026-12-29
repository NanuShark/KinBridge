using System.IO;
using System.Text.Json;

namespace KinBridge.Manager;

internal static class Verify
{
    // Use sample data so verification cannot start an installation.
    public static async Task<int> WebAsync(Microsoft.Web.WebView2.Wpf.WebView2 view)
    {
        try
        {
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(Path.GetTempPath(), "KinBridge-WebCheck"));
            await view.EnsureCoreWebView2Async(env);
            var core = view.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("kinbridge.local", Path.Combine(AppContext.BaseDirectory, "Web"),
                Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Deny);
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source == "https://kinbridge.local/index.html") ready.TrySetResult(true);
            };
            core.Navigate("https://kinbridge.local/index.html");
            await ready.Task;
            core.PostWebMessageAsJson("""
                {"apps":[{"name":"KinBar","installed":true,"running":true,"version":"0.5.2","package":"0.5.2"},
                {"name":"KinDeck","installed":true,"running":true,"version":"0.1.8","package":"0.1.8"}],
                "version":"1.0.0 Beta","lastCheck":"Now","opacity":45,"radius":18}
                """);
            core.PostWebMessageAsJson("""{"complete":true,"result":""}""");
            await Task.Delay(600);
            var ok = await core.ExecuteScriptAsync("""
                (() => {
                    if (document.querySelectorAll('.product').length !== 2 ||
                        [...document.images].some(image => !image.naturalWidth)) return false;
                    for (const page of ['Applications','Updates','Settings','Setup','KinStudio']) {
                        document.querySelector('button[title="'+page+'"]').click();
                        if (tab !== page || !document.querySelector('main h1')) return false;
                    }
                    document.querySelector('[title="Aurora"]').click();
                    return t === 1 && document.querySelectorAll('input[type=range]').length === 2;
                })()
                """);
            return ok == "true" ? 0 : 5;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "KinBridge-web-error.txt"), ex.ToString());
            return 7;
        }
    }

    public static int Run()
    {
        string root = Directory.CreateTempSubdirectory("KinBridge-check-").FullName;
        try
        {
            var programs = Path.Combine(root, "Start");
            var packages = new Packages(Path.Combine(AppContext.BaseDirectory, "Packages"), root, programs);
            foreach (string app in Packages.Names)
            {
                var status = JsonSerializer.SerializeToElement(packages.Status(app, null));
                if (status.GetProperty("installed").GetBoolean() || packages.PackageVersion(app) == null) return 1;
            }
            using var node = new KinBridgeNode("kinstudio", "KinStudio", "1", baseDirectory: root);
            var sample = new KinSharedThemeState("PremiumGlass", 45, "#78dfff", true, true, false, "kinstudio", DateTimeOffset.UtcNow, 17);
            node.PublishSharedThemeAsync(sample).GetAwaiter().GetResult();
            return node.LoadSharedTheme() == sample ? 0 : 3;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "KinBridge-check-error.txt"), ex.ToString());
            return 4;
        }
        finally { Directory.Delete(root, true); }
    }
}
