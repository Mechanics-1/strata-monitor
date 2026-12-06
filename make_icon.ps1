param([string]$Out = "app.ico")
Add-Type -AssemblyName System.Drawing

function Render([int]$size) {
    $bmp = New-Object Drawing.Bitmap($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $s = $size / 32.0
    $g.Clear([Drawing.Color]::Transparent)
    $r = 7 * $s; $x = 1 * $s; $w = 30 * $s; $d = $r * 2
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $x, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $x, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $x + $w - $d, $d, $d, 0, 90)
    $path.AddArc($x, $x + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $plate = New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(255, 38, 50, 56))
    $g.FillPath($plate, $path)
    $pen = New-Object Drawing.Pen([Drawing.Color]::FromArgb(90, 0, 0, 0), [Math]::Max(1.0, 1.5 * $s))
    $g.DrawPath($pen, $path)
    $padY = 7 * $s; $gap = 3 * $s; $bh = 7 * $s; $bx = 7 * $s; $bw = 18 * $s
    $dim = New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(140, 69, 90, 100))
    $gpen = New-Object Drawing.Pen([Drawing.Color]::FromArgb(210, 67, 160, 71), [Math]::Max(1.0, 1.2 * $s))
    $g.FillRectangle($dim, $bx, $padY, $bw, $bh)
    $g.DrawRectangle($gpen, $bx, $padY, $bw, $bh)
    $gb = New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(255, 67, 160, 71))
    $g.FillRectangle($gb, $bx, $padY + $bh + $gap, $bw, $bh)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = @(16, 32, 48, 256)
$pngs = @()
foreach ($sz in $sizes) { $pngs += ,(Render $sz) }

$fs = [IO.File]::Create($Out)
$bw = New-Object IO.BinaryWriter($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $b = $pngs[$i]
    $bw.Write([Byte]$(if ($sz -ge 256) { 0 } else { $sz }))
    $bw.Write([Byte]$(if ($sz -ge 256) { 0 } else { $sz }))
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$b.Length); $bw.Write([UInt32]$offset)
    $offset += $b.Length
}
foreach ($b in $pngs) { $bw.Write($b) }
$bw.Close()
Write-Output ("ICO: " + $Out + " (" + (Get-Item $Out).Length + " bytes)")
