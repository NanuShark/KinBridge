param([ValidateSet('KinBridge','KinStudio','KinDeck','KinBar','KinPulse')][string[]]$Product = @('KinBridge','KinStudio'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework

# Pull the exact SVGs displayed in the standalone review. The browser is only
# needed to regenerate the checked-in artwork, never to build or run KinBridge.
function Export-StandaloneIcons([string]$target) {
    $browser = @(
        "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
        "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
        "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft\Edge\Application\msedge.exe"
    ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$browser) { throw 'Regenerating standalone icons requires Chrome or Edge.' }
    $source = [IO.File]::ReadAllText("$PSScriptRoot/../../docs/previews/kin-standalone.html")
    $export = @'
<script>
(async () => {
  const root = document.getElementById('kin-one');
  const svg = selector => decodeURIComponent(root.querySelector(selector).src.split(',')[1]);
  const target = '__TARGET__', output = {logos:{}};
  let desktop, small, dark, light;
  for (const name of ['KinBridge','KinBar','KinDeck','KinPulse','KinStudio']) {
    if (root.querySelector('.copy h2').textContent !== name) throw Error('Expected ' + name);
    // The KinStudio navigation button is 20px. The product cards are 40px.
    output.logos[name] = btoa(svg(name === 'KinStudio' ? '.open img' : '.main img'));
    if (name === target) {
      desktop = svg('.main img'); small = svg('.open img'); dark = svg('.tray img');
      root.querySelector('[data-cmd=light]').click();
      light = svg('.tray img');
      root.querySelector('[data-cmd=light]').click();
    }
    root.querySelector('[data-cmd=next]').click();
  }
  if (!desktop || dark === light || desktop === small) throw Error('Missing standalone variants');
  async function render(source, n) {
    const image = new Image();
    const scaled = source.replace(/width="\d+" height="\d+"/, 'width="'+n+'" height="'+n+'"');
    image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(scaled);
    await image.decode();
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = n;
    canvas.getContext('2d').drawImage(image,0,0,n,n);
    return canvas.toDataURL().split(',')[1];
  }
  for (const [name, source] of [[target,desktop],[target+'.TrayDark',dark],[target+'.TrayLight',light]]) {
    const sizes = name === target ? [16,20,24,32,40,48,64,96,128,256] : [16,20,24,28,32,36,40,48,64];
    output[name] = {};
    await Promise.all(sizes.map(async n => {
      output[name][n] = await render(source === desktop && n <= 32 ? small : source,n);
    }));
  }
  document.body.innerHTML = '<pre id="frames">'+JSON.stringify(output)+'</pre>';
})();
</script>
'@
    $temp = Join-Path ([IO.Path]::GetTempPath()) ("KinBridgeIcons-" + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    try {
        $page = Join-Path $temp 'export.html'
        [IO.File]::WriteAllText($page, $source.Replace('</body>', $export.Replace('__TARGET__',$target) + '</body>'))
        $argsList = @('--headless','--disable-gpu','--disable-background-networking','--no-first-run',
            "--user-data-dir=""$temp\profile""",'--virtual-time-budget=5000','--dump-dom',([uri]$page).AbsoluteUri)
        $result = Start-Process -FilePath $browser -ArgumentList $argsList -Wait -WindowStyle Hidden -PassThru -RedirectStandardOutput "$temp\output.html"
        $html = [IO.File]::ReadAllText("$temp\output.html")
        if ($result.ExitCode -ne 0 -or $html -notmatch '<pre id="frames">(\{[^<]+\})</pre>') {
            throw 'Could not read the standalone desktop and tray artwork.'
        }
        $data = $Matches[1] | ConvertFrom-Json
        $assets = "$PSScriptRoot/../$target.App/Assets"
        foreach ($name in $target,"$target.TrayDark","$target.TrayLight") {
            $frames = @{}
            foreach ($prop in $data.$name.PSObject.Properties) {
                $frames[[int]$prop.Name] = [Convert]::FromBase64String($prop.Value)
            }
            Write-IconSet $name $frames $assets
        }
        foreach ($name in 'KinBridge','KinBar','KinDeck','KinPulse','KinStudio') {
            if ($target -eq 'KinBridge' -or $name -eq $target) {
                [IO.File]::WriteAllBytes("$assets/$name.svg",[Convert]::FromBase64String($data.logos.$name))
            }
        }
    } finally {
        # Only the isolated browser profile created above belongs to this run.
        $root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
        if ([IO.Path]::GetDirectoryName($temp) -eq $root -and [IO.Path]::GetFileName($temp) -match '^KinBridgeIcons-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $temp -Recurse -Force
        }
    }
}

function Write-IconSet($name, $frames, $assets = "$PSScriptRoot/Assets") {
    $sizes = @($frames.Keys | Sort-Object)
    if (!$frames[16] -or !$frames[64]) { throw "Incomplete icon set for $name" }
    $stream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($stream)
    try {
        $writer.Write([int]65536)
        $writer.Write([int16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        foreach ($n in $sizes) {
            $writer.Write([int](($n % 256) * 257))
            $writer.Write([int]2097153)
            $writer.Write([int]$frames[$n].Length)
            $writer.Write([int]$offset)
            $offset += $frames[$n].Length
        }
        foreach ($n in $sizes) { $writer.Write([byte[]]$frames[$n]) }
        [IO.File]::WriteAllBytes("$assets/$name.ico",$stream.ToArray())
        if ($frames[256]) { [IO.File]::WriteAllBytes("$assets/$name.png",$frames[256]) }
    } finally { $writer.Dispose() }
}

function New-StudioVisual {
    $mark = '<Path Fill="{StaticResource Light}" Data="M46 10 Q51 41 84 49 Q52 56 46 90 Q39 57 9 49 Q40 43 46 10"/>
         <Path Fill="{StaticResource Frost}" Data="M46 25 Q49 46 68 49 Q48 52 46 74 Q43 52 24 49 Q43 46 46 25 M77 9 Q79 22 91 24 Q79 26 77 39 Q74 26 63 24 Q74 22 77 9 M74 65L77 73L86 76L77 79L74 87L71 79L62 76L71 73Z"/>'
    [Windows.Markup.XamlReader]::Parse(@"
<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="100" Height="100">
<Grid.Resources>
<LinearGradientBrush x:Key="Frost" EndPoint=".3,1"><GradientStop Color="White"/><GradientStop Color="#BCFAFF" Offset=".43"/><GradientStop Color="#AB9DFF" Offset="1"/></LinearGradientBrush>
<LinearGradientBrush x:Key="Light" EndPoint="1,.4"><GradientStop Color="#66FFF4"/><GradientStop Color="#46BDFF" Offset=".36"/><GradientStop Color="#A386FF" Offset=".7"/><GradientStop Color="#FF9CF5" Offset="1"/></LinearGradientBrush>
</Grid.Resources>
<Border Margin="1.5" CornerRadius="23" BorderBrush="{StaticResource Light}" BorderThickness="2">
<Border.Background><LinearGradientBrush EndPoint=".65,1"><GradientStop Color="#9EE7FF"/><GradientStop Offset=".29" Color="#214C95"/><GradientStop Offset=".58" Color="#101942"/><GradientStop Offset=".82" Color="#472487"/><GradientStop Offset="1" Color="#CB8DFF"/></LinearGradientBrush></Border.Background></Border>
$mark
</Grid>
"@)
}

if ($Product -contains 'KinBridge') { Export-StandaloneIcons 'KinBridge' }
if ($Product -contains 'KinDeck') { Export-StandaloneIcons 'KinDeck' }
if ($Product -contains 'KinBar') { Export-StandaloneIcons 'KinBar' }
if ($Product -contains 'KinPulse') { Export-StandaloneIcons 'KinPulse' }
if ($Product -contains 'KinStudio') {
    $visual = New-StudioVisual
    $visual.Measure([Windows.Size]::new(100,100))
    $visual.Arrange([Windows.Rect]::new(0,0,100,100))
    $visual.UpdateLayout()
    $frames = @{}
    foreach ($n in 16,20,24,32,40,48,64,96,128,256) {
        $b=[Windows.Media.Imaging.RenderTargetBitmap]::new($n,$n,$n*.96,$n*.96,[Windows.Media.PixelFormats]::Pbgra32)
        $b.Render($visual)
        $p=[Windows.Media.Imaging.PngBitmapEncoder]::new()
        $p.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
        $m=[IO.MemoryStream]::new();$p.Save($m)
        $frames[$n]=$m.ToArray()
        $m.Dispose()
    }
    Write-IconSet 'KinStudio' $frames
}
