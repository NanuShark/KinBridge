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
            foreach (var size in new[] { 16, 20, 24, 32, 40, 48, 64 })
            {
                using var icon = BridgeTrayService.BuildIcon(size);
                if (icon.Width != size || icon.Height != size) return 8;
            }
            foreach (var size in new[] { 16, 20, 24, 28, 32, 36, 40, 48, 64 })
            {
                using var dark = BridgeTrayService.BuildTrayIcon(size, false);
                using var light = BridgeTrayService.BuildTrayIcon(size, true);
                if (dark.Width != size || light.Width != size) return 9;
                using var white = dark.ToBitmap();
                using var black = light.ToBitmap();
                // The bare tray glyph has transparent space above the arch.
                if (white.GetPixel(size / 2, size / 8).A != 0 || black.GetPixel(size / 2, size / 8).A != 0)
                    return 10;
                int deck = size * 11 / 16;
                if (white.GetPixel(size / 3, deck).R < 200 || black.GetPixel(size / 3, deck).R > 70)
                    return 11;
                var signal = white.GetPixel(size * 14 / 16, size * 14 / 16);
                if (signal.A < 120 || signal.R <= signal.B) return 12;
            }
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(Path.GetTempPath(), "KinBridge-WebCheck"));
            await view.EnsureCoreWebView2Async(env);
            var core = view.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("kinbridge.local", Path.Combine(AppContext.BaseDirectory, "Web"),
                Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Deny);
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var restart = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source != "https://kinbridge.local/index.html") return;
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                var action = message.RootElement.GetProperty("action").GetString();
                if (action == "ready") ready.TrySetResult(true);
                if (action == "restart") restart.TrySetResult(true);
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
            var image = Manager.EncodeWallpaper(Path.Combine(AppContext.BaseDirectory, "Web", "valley.jpg"));
            if (string.IsNullOrEmpty(image) || Manager.EncodeWallpaper("") != null) return 13;
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { desktopPreview = image, desktopColor = "#223344" }));
            core.PostWebMessageAsJson("""{"complete":true,"result":""}""");
            await Task.Delay(600);
            var ok = await core.ExecuteScriptAsync("""
                (() => {
                    if (document.querySelectorAll('.product').length !== 3 ||
                        [...document.images].some(image => !image.naturalWidth)) return false;
                    if (!['KinBar','KinDeck','KinPulse'].every(name =>
                            document.querySelector('.product img[src="Assets/'+name+'.svg"]')) ||
                        !document.querySelector('aside img[src="Assets/KinStudio.svg"]')) return false;
                    if (!document.querySelector('.overview .theme-name') ||
                        !document.querySelector('.brand img[src="Assets/KinBridge.svg"]')) return false;
                    if ([...document.querySelectorAll('.overview .product button')].some(b=>b.textContent==='Uninstall')) return false;
                    for (const page of ['Applications','Updates','Diagnostics','Settings','Setup','KinStudio']) {
                        document.querySelector('button[title="'+page+'"]').click();
                        if (page === 'Applications' && document.querySelectorAll('.library .danger').length !== 3) return false;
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
                            if (document.querySelectorAll('.diag-app').length !== 3 || document.querySelector('.attention')) return false;
                            const original = state;
                            state = {...state, apps:state.apps.map((a,i)=>({...a,running:i===0,installed:i!==2,pingOk:false})),
                                diagnostics:{...state.diagnostics,taskbar:{needsAttention:true,hiddenTaskbars:1},
                                    recentKinBarLogs:['<img src=x>'],lastPipeError:'<b>error</b>'}};
                            document.querySelector('#diag-log summary').click();
                            render();
                            const labels=[...document.querySelectorAll('.diag-app .tag')].map(t=>t.textContent);
                            if (labels.join('|') !== 'Ping failed|Offline|Not installed' ||
                                !document.querySelector('.diag-taskbar.attention .primary') ||
                                !document.querySelector('#diag-log[open]') ||
                                document.querySelector('.diag-log').textContent !== '<img src=x>' ||
                                document.querySelector('#diag-connections .diag-kv b b')) return false;
                            state=original;
                            render();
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
                    const button = id => document.getElementById(id);
                    const backdrop = () => getComputedStyle(document.querySelector('#scene .hero'),'::before');
                    const wallpaper = backdrop().backgroundImage;
                    if (!wallpaper.includes('data:image/jpeg;base64,') || backdrop().filter !== 'none') return false;
                    button('wallpaper').click();
                    if (!backdrop().backgroundImage.includes('Dusk.png')) return false;
                    button('wallpaper').click();
                    if (!backdrop().backgroundImage.includes('valley.jpg')) return false;
                    button('wallpaper').click();
                    if (backdrop().backgroundImage !== wallpaper) return false;
                    if (!button('compare').disabled || !button('revert').disabled) return false;
                    for (const [name,preset,opacityValue,surface,ink] of [
                        ['Folio Porcelain','FolioPorcelain',94,'#f8f1e7','#40343e'],
                        ['Folio Smoked Glass','FolioSmokedGlass',84,'#261d2b','#f3ece4']
                    ]) {
                        document.querySelector('[title="'+name+'"]').click();
                        if (themeDefs[t].preset !== preset || opacity !== opacityValue ||
                            radius !== 26 || fenceRadius !== 22 || !cardTabs || wallpaperEdges || circadianGlass ||
                            resolveThemeIndex(preset,themeDefs[t].color) !== t ||
                            !document.querySelector('#scene .preview-folio') ||
                            getComputedStyle(document.body).getPropertyValue('--surface').trim() !== surface ||
                            getComputedStyle(document.body).getPropertyValue('--preview-ink').trim() !== ink) return false;
                    }
                    button('revert').click();
                    const savedValue = getComputedStyle(document.querySelector('.rail>div')).borderTopLeftRadius;
                    document.querySelector('[title="Clear Glass"]').click();
                    button('compare').click();
                    if (button('compare').getAttribute('aria-pressed') !== 'true' ||
                        getComputedStyle(document.querySelector('.rail>div')).borderTopLeftRadius !== savedValue) return false;
                    button('compare').click();
                    if (getComputedStyle(document.querySelector('.rail>div')).borderTopLeftRadius !== '24px') return false;
                    button('revert').click();
                    if (!button('revert').disabled || getComputedStyle(document.querySelector('.rail>div')).borderTopLeftRadius !== savedValue) return false;
                    document.querySelector('.scope button').click();
                    if (!document.querySelector('.rail') || document.querySelector('.fences,.hud-pill')) return false;
                    document.querySelector('.scope button:last-child').click();
                    document.querySelector('[title="Aurora"]').click();
                    if (backdrop().backgroundImage !== wallpaper || backdrop().filter !== 'none') return false;
                    state.staged=true;
                    refreshRestartPrompt();
                    if (!button('restartPrompt') || t !== 1 || button('revert').disabled) return false;
                    state.staged=false;
                    refreshRestartPrompt();
                    if (button('restartPrompt')) return false;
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
                    if (cardTabs || document.querySelector('.sample.cards') || themeDefs[t].preset !== 'ClearGlass') return false;
                    circadianGlass=true;
                    drawScene();
                    if (backdrop().backgroundImage !== wallpaper || backdrop().filter !== 'none') return false;
                    setDesktopPreview({desktopPreview:null,desktopColor:'#223344'});
                    if (!backdrop().backgroundImage.includes('rgb(34, 51, 68)') || fenceRadius !== 0) return false;
                    state.staged=true;
                    go('Updates');
                    const restart=document.querySelector('#restartPrompt .primary');
                    if (restart?.textContent !== 'Restart KinBridge') return false;
                    restart.click();
                    return true;
                })()
                """);
            if (ok != "true") return 5;
            return await Task.WhenAny(restart.Task, Task.Delay(1500)) == restart.Task ? 0 : 14;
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
