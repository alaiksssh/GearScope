# Builds src\GearScope\app.ico (multi-size PNG icon) with System.Drawing
param([string]$Out = (Join-Path $PSScriptRoot '..\src\GearScope\app.ico'))
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$s) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([Drawing.Color]::Transparent)
    $r = [single]($s * 0.22)
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $w = [single]($s - 1)
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($w - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($w - 2 * $r, $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc(0, $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 0x0D, 0x0F, 0x14))), $path)
    $thick = [single][Math]::Max(2, $s * 0.11)
    $m = [single]($s * 0.2)
    $d = [single]($s - 2 * $m)
    $track = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(40, 255, 255, 255)), $thick
    $g.DrawEllipse($track, $m, $m, $d, $d)
    $arc = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE)), $thick
    $arc.StartCap = 'Round'; $arc.EndCap = 'Round'
    $g.DrawArc($arc, $m, $m, $d, $d, -90, 250)
    $arc2 = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 0x81, 0x8C, 0xF8)), $thick
    $arc2.StartCap = 'Round'; $arc2.EndCap = 'Round'
    $g.DrawArc($arc2, $m, $m, $d, $d, 175, 60)
    $c = [single]($s * 0.11)
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 0xF4, 0x72, 0xB6))), ($s / 2 - $c), ($s / 2 - $c), 2 * $c, 2 * $c)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    $ms = New-Object IO.MemoryStream
    $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $b.Dispose()
    , $ms.ToArray()
}
$fs = [IO.File]::Create($Out)
$bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
Write-Host "Icon written: $Out"
