# Rebuild the native-size installer artwork. The progress bar isn't drawn here:
# Velopack draws the real one along the bottom edge (--splashProgressColor in release.yml),
# so the bottom corners stay square for it to sit flush.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$bitmap = [Drawing.Bitmap]::new(760, 420)
$g = [Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
function Brush([string]$hex) { [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($hex)) }
function Rounded([float]$x,[float]$y,[float]$w,[float]$h,[float]$r,[Drawing.Brush]$fill) {
    $p = [Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $p.AddArc($x,$y,$d,$d,180,90); $p.AddArc(($x+$w-$d),$y,$d,$d,270,90)
    $p.AddArc(($x+$w-$d),($y+$h-$d),$d,$d,0,90); $p.AddArc($x,($y+$h-$d),$d,$d,90,90)
    $p.CloseFigure(); $g.FillPath($fill,$p); $p.Dispose()
}
function Text([string]$value,[float]$size,[float]$x,[float]$y,[Drawing.Brush]$brush,[Drawing.FontStyle]$style = [Drawing.FontStyle]::Regular) {
    $font = [Drawing.Font]::new('Segoe UI',$size,$style,[Drawing.GraphicsUnit]::Pixel)
    $g.DrawString($value,$font,$brush,$x,$y); $font.Dispose()
}
$ink = Brush '#F4F4F2'; $muted = Brush '#92948E'; $lime = Brush '#C8FF3E'
$surface = Brush '#10110F'; $panel = Brush '#171A14'; $black = Brush '#050605'
try {
    $g.Clear([Drawing.Color]::Transparent)
    Rounded 0 0 760 420 24 $surface
    $g.FillRectangle($surface, 0, 396, 760, 24)   # square bottom edge for the progress bar
    Rounded 32 32 36 36 11 $lime
    Rounded 38 44 24 12 6 $black
    Rounded 44 47 3 6 1.5 $lime; Rounded 49 45 3 10 1.5 $lime; Rounded 54 48 3 4 1.5 $lime
    Text 'NotchWave' 21 80 34 $ink ([Drawing.FontStyle]::Bold)
    Text 'WINDOWS, IN TUNE.' 11 34 110 $muted ([Drawing.FontStyle]::Bold)
    Text 'Your music.' 48 30 139 $ink ([Drawing.FontStyle]::Bold)
    Text 'A little closer.' 48 30 195 $ink ([Drawing.FontStyle]::Bold)
    Text 'Installing NotchWave' 16 34 314 $ink
    Text 'Your notch will be ready in a moment.' 13 34 342 $muted
    Rounded 484 102 238 186 18 $panel
    $line = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#30372A'),1)
    $g.DrawLine($line,500,145,706,145)
    Rounded 532 131 142 52 18 $black
    $heights = @(10,22,32,18,28,12)
    for ($i=0;$i -lt $heights.Count;$i++) {
        $height=$heights[$i]; Rounded (568+$i*11) (157-$height/2) 5 $height 2.5 $lime
    }
    Text 'LESS IN THE WAY.' 11 512 227 $muted ([Drawing.FontStyle]::Bold)
    Text 'MORE IN THE MOMENT.' 11 512 245 $muted ([Drawing.FontStyle]::Bold)
    $line.Dispose()
    $bitmap.Save((Join-Path $PSScriptRoot 'installer-splash.png'),[Drawing.Imaging.ImageFormat]::Png)
}
finally {
    $g.Dispose(); $bitmap.Dispose()
    foreach ($b in @($ink,$muted,$lime,$surface,$panel,$black)) { $b.Dispose() }
}
