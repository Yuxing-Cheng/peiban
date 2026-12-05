$ErrorActionPreference='Stop'
# Draws the app icon (a white ring with a small yellow circle beside it, on a green rounded
# square) and writes FamilySync\app.ico and the extension's icon16/32/48/128.png. Run it again
# only when the design changes; the outputs are committed.
Add-Type -AssemblyName System.Drawing
$root=Split-Path $PSScriptRoot -Parent
function New-IconBitmap([int]$size){
    $bitmap=New-Object Drawing.Bitmap $size,$size,([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g=[Drawing.Graphics]::FromImage($bitmap)
    try{
        $g.SmoothingMode='AntiAlias';$g.PixelOffsetMode='HighQuality'
        $g.Clear([Drawing.Color]::Transparent)
        $s=$size/64.0
        # Rounded square, radius 14 of 64.
        $r=14*$s;$d=2*$r;$path=New-Object Drawing.Drawing2D.GraphicsPath
        $path.AddArc(0,0,$d,$d,180,90);$path.AddArc($size-$d,0,$d,$d,270,90);$path.AddArc($size-$d,$size-$d,$d,$d,0,90);$path.AddArc(0,$size-$d,$d,$d,90,90);$path.CloseFigure()
        $green=New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x1f,0x6a,0x58))
        $g.FillPath($green,$path)
        # Ring: centre (29,35), radius 17, stroke 6. Small sizes get a slightly heavier stroke.
        $stroke=6*$s;if($size -le 24){$stroke=7*$s}
        $pen=New-Object Drawing.Pen ([Drawing.Color]::White),$stroke
        $g.DrawEllipse($pen,(29-17)*$s,(35-17)*$s,34*$s,34*$s)
        # Small circle: centre (48,17), radius 7.
        $yellow=New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0xf6,0xc4,0x53))
        $g.FillEllipse($yellow,(48-7)*$s,(17-7)*$s,14*$s,14*$s)
        $green.Dispose();$pen.Dispose();$yellow.Dispose();$path.Dispose()
    }finally{$g.Dispose()}
    $bitmap
}
function Get-PngBytes($bitmap){$m=New-Object IO.MemoryStream;$bitmap.Save($m,[Drawing.Imaging.ImageFormat]::Png);$m.ToArray()}
# 32-bit BMP icon image: BITMAPINFOHEADER (height doubled), BGRA rows bottom-up, then an empty AND mask.
function Get-DibBytes($bitmap){
    $n=$bitmap.Width;$m=New-Object IO.MemoryStream;$w=New-Object IO.BinaryWriter $m
    $w.Write([int]40);$w.Write([int]$n);$w.Write([int]($n*2));$w.Write([int16]1);$w.Write([int16]32);$w.Write([int]0);$w.Write([int]0);$w.Write([int]0);$w.Write([int]0);$w.Write([int]0);$w.Write([int]0)
    for($y=$n-1;$y -ge 0;$y--){for($x=0;$x -lt $n;$x++){$c=$bitmap.GetPixel($x,$y);$w.Write([byte]$c.B);$w.Write([byte]$c.G);$w.Write([byte]$c.R);$w.Write([byte]$c.A)}}
    $maskRow=[int]([Math]::Ceiling($n/32.0)*4)
    $w.Write((New-Object byte[] ($maskRow*$n)))
    $w.Flush();$m.ToArray()
}
$images=@()
foreach($size in 16,20,24,32,40,48,64,256){
    $bitmap=New-IconBitmap $size
    try{if($size -eq 256){$images+=,@($size,(Get-PngBytes $bitmap))}else{$images+=,@($size,(Get-DibBytes $bitmap))}}finally{$bitmap.Dispose()}
}
$ico=New-Object IO.MemoryStream;$w=New-Object IO.BinaryWriter $ico
$w.Write([int16]0);$w.Write([int16]1);$w.Write([int16]$images.Count)
$offset=6+16*$images.Count
foreach($image in $images){
    $size=$image[0];$bytes=$image[1];$dim=[byte]($size % 256)
    $w.Write($dim);$w.Write($dim);$w.Write([byte]0);$w.Write([byte]0);$w.Write([int16]1);$w.Write([int16]32);$w.Write([int]$bytes.Length);$w.Write([int]$offset)
    $offset+=$bytes.Length
}
foreach($image in $images){$w.Write([byte[]]$image[1])}
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $root 'FamilySync\app.ico'),$ico.ToArray())
foreach($size in 16,32,48,128){
    $bitmap=New-IconBitmap $size
    try{[IO.File]::WriteAllBytes((Join-Path $root ('YouTubeUsage\extension\icon'+$size+'.png')),(Get-PngBytes $bitmap))}finally{$bitmap.Dispose()}
}
Write-Host 'Wrote FamilySync\app.ico and YouTubeUsage\extension\icon16/32/48/128.png'
