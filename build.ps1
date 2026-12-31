param(
    [string]$OutDir = "",
    [string]$OutName = ""
)

$ErrorActionPreference = "Stop"

$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$parentDir = Split-Path -Parent $srcDir

# Default output matches local portable naming: "FxSound 设备预设联动.exe" (ASCII-escaped for en-US PS 5.1 safety)
$defaultExeName = "FxSound " + [string]([char]0x8BBE) + [string]([char]0x5907) + [string]([char]0x9884) + [string]([char]0x8BBE) + [string]([char]0x8054) + [string]([char]0x52A8) + ".exe"
$targetDir = if ([string]::IsNullOrWhiteSpace($OutDir)) { $parentDir } else { $OutDir }
$targetName = if ([string]::IsNullOrWhiteSpace($OutName)) { $defaultExeName } else { $OutName }

if (-not (Test-Path $targetDir)) {
    New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
}

$outExe = Join-Path (Resolve-Path $targetDir).Path $targetName
$iconPath = Join-Path $srcDir "app.ico"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) {
    throw ".NET Framework 4.x compiler not found: $csc"
}

function New-AppIconFile {
    param([string]$OutPath)
    Add-Type -AssemblyName System.Drawing

    $sizes = @(16, 32, 48, 256)
    $frames = New-Object System.Collections.Generic.List[byte[]]

    foreach ($sz in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)

        $s = $sz / 32.0

        # Rounded dark background badge
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $x = 1.0 * $s; $y = 1.0 * $s; $w = 30.0 * $s; $h = 30.0 * $s; $r = 7.0 * $s; $d = $r * 2.0
        $path.AddArc($x, $y, $d, $d, 180, 90)
        $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $path.CloseFigure()

        $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(26, 30, 40))
        $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(79, 140, 255), [Math]::Max(1.0, 1.5 * $s))
        $g.FillPath($bgBrush, $path)
        $g.DrawPath($borderPen, $path)

        # Equalizer bars
        $blueBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(79, 140, 255))
        $greenBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(62, 207, 142))
        $g.FillRectangle($blueBrush, [float](7 * $s), [float](14 * $s), [float](4 * $s), [float](11 * $s))
        $g.FillRectangle($blueBrush, [float](14 * $s), [float](8 * $s), [float](4 * $s), [float](17 * $s))
        $g.FillRectangle($greenBrush, [float](21 * $s), [float](11 * $s), [float](4 * $s), [float](14 * $s))

        # Link indicator dot
        $g.FillEllipse($greenBrush, [float](22 * $s), [float](4 * $s), [float](6 * $s), [float](6 * $s))

        $bgBrush.Dispose(); $borderPen.Dispose(); $blueBrush.Dispose(); $greenBrush.Dispose(); $path.Dispose()
        $g.Dispose()

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames.Add($ms.ToArray())
        $ms.Dispose()
        $bmp.Dispose()
    }

    # Write standard multi-resolution ICO (PNG-encoded ARGB frames)
    $fs = [System.IO.File]::Open($OutPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([uint16]0)             # Reserved
    $bw.Write([uint16]1)             # Type = Icon
    $bw.Write([uint16]$sizes.Count)  # Image count

    $offset = 6 + (16 * $sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]
        $data = $frames[$i]
        $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz })) # Width
        $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz })) # Height
        $bw.Write([byte]0)                                       # Color count
        $bw.Write([byte]0)                                       # Reserved
        $bw.Write([uint16]1)                                     # Planes
        $bw.Write([uint16]32)                                    # Bit count
        $bw.Write([uint32]$data.Length)                          # Bytes in res
        $bw.Write([uint32]$offset)                               # Offset
        $offset += $data.Length
    }
    foreach ($data in $frames) {
        $bw.Write($data)
    }
    $bw.Dispose()
    $fs.Dispose()
}

Write-Host "Generating icon: $iconPath"
New-AppIconFile -OutPath $iconPath

$sources = @(
    (Join-Path $srcDir "ConfigStore.cs"),
    (Join-Path $srcDir "FxSoundInterop.cs"),
    (Join-Path $srcDir "PresetMonitorService.cs"),
    (Join-Path $srcDir "MainForm.cs"),
    (Join-Path $srcDir "Program.cs")
)

$wpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/win32icon:$iconPath",
    "/out:$outExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Xml.dll",
    "/r:System.Web.Extensions.dll",
    "/r:$wpfDir\UIAutomationClient.dll",
    "/r:$wpfDir\UIAutomationTypes.dll",
    "/r:$wpfDir\WindowsBase.dll"
) + $sources

Write-Host "Compiling: $outExe"
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code: $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Host ("Build succeeded: {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)

# Notify Explorer to refresh icon cache for updated exe
try {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ShellRefresh {
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
"@
    [ShellRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
} catch { }
