$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$ico=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'Line.ico')))
$sizes=@(16,24,32,48,64,128,256)
$ico.Write([uint16]0);$ico.Write([uint16]1);$ico.Write([uint16]$sizes.Count)
$offset=6+16*$sizes.Count
$buf=[IO.MemoryStream]::new()
foreach($n in $sizes){
 $im=[Drawing.Bitmap]::new($n,$n)
 $g=[Drawing.Graphics]::FromImage($im);$g.SmoothingMode='AntiAlias';$g.ScaleTransform($n/40.0,$n/40.0)
 $r=[Drawing.Drawing2D.GraphicsPath]::new();$r.AddArc(1,1,20,20,180,90);$r.AddArc(19,1,20,20,270,90)
 $r.AddArc(19,19,20,20,0,90);$r.AddArc(1,19,20,20,90,90);$r.CloseFigure()
 $green=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#087969'))
 $lime=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#B7F4AC'))
 $g.FillPath($green,$r);$pen=[Drawing.Pen]::new([Drawing.Color]::White,2.9);$pen.StartCap='Round';$pen.EndCap='Round'
 $g.DrawBezier($pen,10,29,10,8,30,27,30,10);$g.DrawBezier($pen,10,29,10,21,29,19,29,29)
 $g.FillEllipse([Drawing.Brushes]::White,6,25,8,8);$g.FillEllipse($lime,26,6,8,8);$g.FillEllipse([Drawing.Brushes]::White,26,26,6,6)
 $s=[IO.MemoryStream]::new();$im.Save($s,[Drawing.Imaging.ImageFormat]::Png)
 $ico.Write([byte]($n%256));$ico.Write([byte]($n%256));$ico.Write([uint16]0);$ico.Write([uint16]1);$ico.Write([uint16]32);$ico.Write([uint32]$s.Length);$ico.Write([uint32]$offset)
 $s.WriteTo($buf);$offset+=$s.Length;$s.Dispose();$pen.Dispose();$green.Dispose();$lime.Dispose();$r.Dispose();$g.Dispose();$im.Dispose()
}
$ico.Write($buf.ToArray());$buf.Dispose();$ico.Dispose()
