# Builds DeskDock with the .NET Framework compiler that ships with Windows (nothing to install).
# Usage:  powershell -ExecutionPolicy Bypass -File .\build.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw   = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc  = Join-Path $fw "csc.exe"
$ico  = Join-Path $root "app.ico"
$out  = Join-Path $root "DeskDock.exe"

# --- app icon (only if missing): a light plate with three coloured dots ---
if (-not (Test-Path -LiteralPath $ico)) {
    Add-Type -AssemblyName System.Drawing
    function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $r * 2
        $p.AddArc($x, $y, $d, $d, 180, 90)
        $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        return $p
    }
    $sizes = 16, 24, 32, 48, 64, 256
    $pngs = @()
    foreach ($s in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap $s, $s
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.Clear([System.Drawing.Color]::Transparent)
        $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 34, 38, 48))
        $m = [single]($s * 0.04)
        $g.FillPath($bg, (New-RoundedPath $m $m ($s - 2 * $m) ($s - 2 * $m) ($s * 0.24)))
        $plate = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 236, 238, 244))
        $pw = [single]($s * 0.74); $ph = [single]($s * 0.30)
        $px = [single](($s - $pw) / 2); $py = [single]($s * 0.52)
        $g.FillPath($plate, (New-RoundedPath $px $py $pw $ph ($ph * 0.34)))
        $cols = @(@(255, 95, 86), @(255, 189, 46), @(40, 200, 64))
        $dot = [single]($ph * 0.56); $gap = [single](($pw - 3 * $dot) / 4)
        for ($i = 0; $i -lt 3; $i++) {
            $c = $cols[$i]
            $b = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, $c[0], $c[1], $c[2]))
            $g.FillEllipse($b, [single]($px + $gap + $i * ($dot + $gap)), [single]($py + ($ph - $dot) / 2), $dot, $dot)
        }
        $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $pngs += , $ms.ToArray()
    }
    $fs = [System.IO.File]::Create($ico)
    $bw = New-Object System.IO.BinaryWriter $fs
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]
        $dim = if ($s -ge 256) { 0 } else { $s }
        $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $bw.Write($p) }
    $bw.Close(); $fs.Close()
    Write-Host "icon created: $ico"
}

# --- compile ---
$src = Get-ChildItem -LiteralPath (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }
$cscArgs = @(
    "/nologo", "/target:winexe", "/platform:x64", "/optimize+", "/codepage:65001", "/utf8output",
    "/out:$out", "/win32icon:$ico",
    "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Data.dll", "/r:Microsoft.VisualBasic.dll"
) + $src
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { Write-Host "BUILD FAILED (exit $LASTEXITCODE)"; exit $LASTEXITCODE }
Write-Host ("built: {0}  ({1:N0} KB)" -f $out, ((Get-Item -LiteralPath $out).Length / 1KB))
