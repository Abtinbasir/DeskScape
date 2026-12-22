Add-Type -AssemblyName System.Drawing

$assetDirectory = Join-Path $PSScriptRoot '..\assets'
New-Item -ItemType Directory -Force -Path $assetDirectory | Out-Null
$bitmap = [System.Drawing.Bitmap]::new(512, 512, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

$tile = [System.Drawing.Drawing2D.GraphicsPath]::new()
$tile.AddArc(24, 24, 88, 88, 180, 90)
$tile.AddArc(400, 24, 88, 88, 270, 90)
$tile.AddArc(400, 400, 88, 88, 0, 90)
$tile.AddArc(24, 400, 88, 88, 90, 90)
$tile.CloseFigure()
$gradient = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
    [System.Drawing.Rectangle]::new(24, 24, 464, 464),
    [System.Drawing.Color]::FromArgb(74, 145, 255),
    [System.Drawing.Color]::FromArgb(36, 91, 214),
    45
)
$graphics.FillPath($gradient, $tile)

$font = [System.Drawing.Font]::new('Segoe UI', 318, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$format = [System.Drawing.StringFormat]::new()
$format.Alignment = [System.Drawing.StringAlignment]::Center
$format.LineAlignment = [System.Drawing.StringAlignment]::Center
$letterBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
$graphics.DrawString('D', $font, $letterBrush, [System.Drawing.RectangleF]::new(48, 31, 416, 416), $format)

$horizon = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(105, 220, 255), 19)
$horizon.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$horizon.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$graphics.DrawLine($horizon, 142, 398, 370, 398)
$pngPath = Join-Path $assetDirectory 'DeskScape.png'
$icoPath = Join-Path $assetDirectory 'DeskScape.ico'
$bitmap.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = [System.IO.File]::ReadAllBytes($pngPath)
$icoStream = [System.IO.File]::Create($icoPath)
$writer = [System.IO.BinaryWriter]::new($icoStream)
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]1)
$writer.Write([Byte]0)
$writer.Write([Byte]0)
$writer.Write([Byte]0)
$writer.Write([Byte]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]32)
$writer.Write([UInt32]$pngBytes.Length)
$writer.Write([UInt32]22)
$writer.Write($pngBytes)
$writer.Dispose()
$icoStream.Dispose()

$horizon.Dispose()
$letterBrush.Dispose()
$format.Dispose()
$font.Dispose()
$gradient.Dispose()
$tile.Dispose()
$graphics.Dispose()
$bitmap.Dispose()
