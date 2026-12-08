# Gera Assets\logo.png (256x256) e Assets\app.ico (PNG embutido, multi-tamanho) do Windows Boost Pro.
param([string]$OutDir = "$PSScriptRoot\..\src\WindowsBoostPro.App\Assets")
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function New-LogoBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = $size * 0.22
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $path.AddArc($rect.X, $rect.Y, $r * 2, $r * 2, 180, 90)
    $path.AddArc($rect.Right - $r * 2, $rect.Y, $r * 2, $r * 2, 270, 90)
    $path.AddArc($rect.Right - $r * 2, $rect.Bottom - $r * 2, $r * 2, $r * 2, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $r * 2, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 34, 211, 238)), ([System.Drawing.Color]::FromArgb(255, 139, 92, 246)), 45
    $g.FillPath($brush, $path)
    $s = $size / 100.0
    $bolt = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF (56 * $s), (12 * $s)),
        (New-Object System.Drawing.PointF (24 * $s), (56 * $s)),
        (New-Object System.Drawing.PointF (47 * $s), (56 * $s)),
        (New-Object System.Drawing.PointF (40 * $s), (88 * $s)),
        (New-Object System.Drawing.PointF (76 * $s), (40 * $s)),
        (New-Object System.Drawing.PointF (53 * $s), (40 * $s)),
        (New-Object System.Drawing.PointF (60 * $s), (12 * $s))
    )
    $g.FillPolygon([System.Drawing.Brushes]::White, $bolt)
    $g.Dispose()
    return $bmp
}

$logo = New-LogoBitmap 256
$logo.Save("$OutDir\logo.png", [System.Drawing.Imaging.ImageFormat]::Png)

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($sz in $sizes) {
    $b = New-LogoBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $b.Dispose()
    , $ms.ToArray()
}
$fs = [System.IO.File]::Create("$OutDir\app.ico")
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $data = $pngs[$i]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $pngs) { $bw.Write($data) }
$bw.Close()
Write-Output "Ícone gerado em $OutDir"
