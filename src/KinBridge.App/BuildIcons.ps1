$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
foreach($name in 'KinBridge','KinStudio'){
    $mark = if($name -eq 'KinBridge'){
        '<Path Fill="{StaticResource Frost}" Data="M15 64L38 16H55L32 64ZM43 39L68 16H88L62 39L80 64H59Z"/>
         <Path Stroke="{StaticResource Light}" StrokeThickness="7" Data="M5 78 Q25 63 50 77T95 73"/>
         <Path Stroke="White" Opacity=".85" StrokeThickness="1.6" Data="M5 77 Q25 62 50 76T95 72"/>'
    } else {
        '<Path Fill="{StaticResource Light}" Data="M46 10 Q51 41 84 49 Q52 56 46 90 Q39 57 9 49 Q40 43 46 10"/>
         <Path Fill="{StaticResource Frost}" Data="M46 25 Q49 46 68 49 Q48 52 46 74 Q43 52 24 49 Q43 46 46 25 M77 9 Q79 22 91 24 Q79 26 77 39 Q74 26 63 24 Q74 22 77 9 M74 65L77 73L86 76L77 79L74 87L71 79L62 76L71 73Z"/>'
    }
    $visual=[Windows.Markup.XamlReader]::Parse(@"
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
    $visual.Measure([Windows.Size]::new(100,100));$visual.Arrange([Windows.Rect]::new(0,0,100,100));$visual.UpdateLayout()
    $sizes=16,20,24,32,40,48,64,96,128,256
    $writer=[IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot/Assets/$name.ico"))
    try{
        $writer.Write([int]65536);$writer.Write([int16]$sizes.Count)
        $offset=6+16*$sizes.Count
        $images=foreach($n in $sizes){
            $b=[Windows.Media.Imaging.RenderTargetBitmap]::new($n,$n,$n*.96,$n*.96,[Windows.Media.PixelFormats]::Pbgra32)
            $b.Render($visual)
            $p=[Windows.Media.Imaging.PngBitmapEncoder]::new()
            $p.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
            $m=[IO.MemoryStream]::new();$p.Save($m)
            if($n -eq 256){[IO.File]::WriteAllBytes("$PSScriptRoot/Assets/$name.png",$m.ToArray())}
            $writer.Write([int](($n%256)*257));$writer.Write([int]2097153)
            $writer.Write([int]$m.Length);$writer.Write([int]$offset);$offset+=$m.Length
            ,$m.ToArray()
        }
        foreach($bytes in $images){$writer.Write([byte[]]$bytes)}
    }finally{$writer.Close()}
}
