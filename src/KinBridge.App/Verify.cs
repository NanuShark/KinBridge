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
                {"apps":[{"name":"KinBar","installed":true,"running":true,"version":"0.5.3","package":"0.5.4","managed":true,"update":true,"onlineUpdate":true,"onlineVersion":"0.5.4","onlineTag":"kinbar-v0.5.4","onlineNotes":"- Fixed corners"},
                {"name":"KinDeck","installed":true,"running":true,"version":"0.1.10","package":"0.1.10","canDownloadOnline":true},
                {"name":"KinPulse","installed":true,"running":true,"version":"0.1.0","package":"0.1.0","canDownloadOnline":true}],
                "version":"1.0.2 Beta","release":"v1.0.3","releaseNotes":"### Highlights\n- Faster updates\n- <script>alert(1)</script>","lastCheck":"Now","opacity":45,"radius":18,
                "trayMode":true,"coordinatedStartup":true,"staggeredApps":["KinBar","KinDeck"],
                "powerMode":{"batterySaverAuto":true,"batterySaverForced":false,"gamingModeForced":false,"lowRamMode":false,"lowRamDetected":false,"totalRamGb":16.0,"onBattery":false},
                "diagnostics":{"version":"1.0.2 Beta","osVersion":"Windows 11","workingSetMb":42.5,"dataDirectory":"C:\\CoreKin","selfPipeName":"LOCAL\\CoreKin.KinBridge.kinstudio.v1","selfPipeListening":true,"activePeerCount":2,"lastPing":"Now","installedManager":true,"trustMode":"ECDSA P-256 (.sig)","autoCheck":true,"autoInstall":false,"lastCheck":"Now","updateStatus":"Up to date","hasStagedUpdate":false,"partialDownloads":[],"taskbar":{"visibleTaskbars":1,"hiddenTaskbars":0,"guardianActive":false,"markedHidden":false,"summary":"Windows taskbar visible (1 display(s))","needsAttention":false},"recentKinBarLogs":["[INFO] Started"]}}
                """);
            core.PostWebMessageAsJson("""{"complete":true,"result":""}""");
            await Task.Delay(600);
            var ok = await core.ExecuteScriptAsync("""
                (() => {
                    if (document.querySelectorAll('.product').length !== 3 ||
                        [...document.images].some(image => !image.naturalWidth)) return false;
                    for (const page of ['Applications','Updates','Diagnostics','Settings','Setup','KinStudio']) {
                        document.querySelector('button[title="'+page+'"]').click();
                        if (page === 'Updates') {
                            if (document.querySelectorAll('.update-row button').length < 5) return false;
                            if (!document.querySelector('.notes') || document.querySelector('.notes script')) return false;
                            if (!document.querySelector('.notes-body').textContent.includes('<script>alert(1)</script>')) return false;
                            const html = downloadDetails({bytes:1500000,total:3000000,speed:2000000});
                            if (!html.includes('50%') || !html.includes('1.50 MB of 3.00 MB') ||
                                !html.includes('2.00 MB/s') || !html.includes('1s left')) return false;
                        }
                        if (page === 'Diagnostics') {
                            if (!document.querySelector('.diag-kv')) return false;
                            const texts = [...document.querySelectorAll('main button')].map(b => b.textContent);
                            if (!texts.includes('Copy report') || !texts.includes('Restore Windows taskbar')) return false;
                        }
                        if (page === 'Settings') {
                            const texts = [...document.querySelectorAll('main button')].map(b => b.textContent);
                            const bodyText = document.querySelector('main').textContent;
                            if (!texts.includes('Export backup (.zip)') || !texts.includes('Restore backup…')) return false;
                            if (!bodyText.includes('Close to system tray') || !bodyText.includes('Coordinated / staggered startup')) return false;
                            if (!bodyText.includes('Power & performance') || !bodyText.includes('Gaming mode') ||
                                !bodyText.includes('Low-memory mode (4 GB RAM tuning)')) return false;
                        }
                        if (tab !== page || !document.querySelector('main h1')) return false;
                    }
                    document.querySelector('[title="Aurora"]').click();
                    if (t !== 1 || document.querySelectorAll('input[type=range]').length !== 2) return false;
                    document.querySelector('[title="Clear Glass"]').click();
                    if (!cardTabs || fenceRadius !== 18 || opacity !== 22) return false;
                    const slide = (name, value) => {
                        const input = document.querySelector('input[aria-label="'+name+'"]');
                        input.value = value;
                        input.dispatchEvent(new Event('input', { bubbles: true }));
                    };
                    const css = selector => getComputedStyle(document.querySelector(selector));
                    const before = css('.sample').backgroundColor;
                    slide('Glass opacity', 74);
                    slide('KinBar corner radius', 3);
                    if (css('.sample').backgroundColor === before || css('.rail>div').borderTopLeftRadius !== '3px') return false;
                    slide('KinBar corner radius', 24);
                    document.querySelector('.cards .sampleTabs button:last-child').click();
                    if (previewTab !== 1) return false;
                    document.querySelector('.studioSections button:nth-child(2)').click();
                    const click = name => [...document.querySelectorAll('main button')].find(b => b.textContent === name).click();
                    slide('Fence corner radius', 13);
                    if (css('.sample').borderTopLeftRadius !== '13px') return false;
                    click('Square');
                    if (fenceRadius !== 0 || radius !== 24 || !cardTabs) return false;
                    click('Pills');
                    return !cardTabs && !document.querySelector('.sample.cards') && themeDefs[t].preset === 'ClearGlass';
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
            var sample = new KinSharedThemeState("ClearGlass", 45, "#78dfff", true, true, false, "kinstudio", DateTimeOffset.UtcNow, 17, FenceRadius: 0, CardTabs: true);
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
