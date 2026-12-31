# アプリのアイコン Assets/Snail.ico を描きます。
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\SnailPlayer.App\Assets\Snail.ico'
function New-Mark([int]$size) {
    $b = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size / 240, $size / 240)
    function Brush($a, $r, $gg, $bb) { New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($a, $r, $gg, $bb)) }
    $g.Clear([System.Drawing.Color]::FromArgb(233, 85, 47))
    # 体
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(246,233,220)), 24
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddLine(34,190,152,186); $p.AddBezier(152,186,186,184,184,140,196,112)
    $g.DrawPath($pen, $p)
    $thin = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(246,233,220)), 9
    $g.DrawLine($thin, 194,110, 188,68); $g.DrawLine($thin, 198,110, 216,74)
    $g.FillEllipse((Brush 255 246 233 220), 179,57,18,18); $g.FillEllipse((Brush 255 246 233 220), 208,64,18,18)
    # レコードの殻
    $g.FillEllipse((Brush 255 35 38 45), 40,50,128,128)
    if ($size -ge 32) { foreach ($d in 108, 90) { $g.DrawEllipse((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(60,255,255,255)), 2), 104 - $d/2, 114 - $d/2, $d, $d) } }
        $g.FillEllipse((Brush 255 233 85 47), 78,88,52,52)
    $g.FillEllipse((Brush 255 246 233 220), 98,108,12,12)
    $g.Dispose()
    $m = New-Object System.IO.MemoryStream
    $b.Save($m, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , $m.ToArray()
}
$sizes = 16, 20, 24, 32, 48, 64, 256
$pngs = foreach ($s in $sizes) { , (New-Mark $s) }
$w = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($out))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = $sizes[$i] % 256
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p) }
$w.Close()
