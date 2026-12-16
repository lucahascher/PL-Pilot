<#
.SYNOPSIS
  Derives every logo file of PL/Pilot from the two originals in docs\images\logo:
    plpilot-full.svg   wide logo (wings spread)          plpilot-small.svg   square logo (round crop)

  Writes (run it again after the originals change, then commit the results):
    docs\images\logo\*-dark.svg                     for dark backgrounds (README on GitHub in dark mode)
    src\PlsqlDevAgent.Core\UI\Web\logo-*.svg        chat window (inline, colour from the page: currentColor)
    src\PlsqlDevAgent.Core\UI\Icons\plpilot*.ico    chat window title bar / taskbar (light and dark title bar)
    src\Shim\plpilot-toolbar.svg                    PL/SQL Developer toolbar / ribbon button (IDE icon colour)
    website\src\lib\assets\logo-*.svg               website (inline, currentColor)
    website\static\favicon.svg                      browser tab (follows the browser's light / dark mode)

  The .ico files are rendered with Microsoft Edge (headless); without Edge they are left as they are.
#>
param([string]$Root = (Split-Path $PSScriptRoot -Parent))

$ErrorActionPreference = "Stop"
$logoDir = Join-Path $Root "docs\images\logo"
$brand = "rgb(51,53,183)"      # the colour of the originals (#3335B7)
$light = "#9496F7"             # the same blue, light enough for dark backgrounds
$ideColor = "#434A54"          # PL/SQL Developer recolours this one for its dark themes
$utf8 = New-Object Text.UTF8Encoding($false)

function Read-Svg([string]$name) { [IO.File]::ReadAllText((Join-Path $logoDir $name), [Text.Encoding]::UTF8) }
function Write-Text([string]$path, [string]$text) {
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    [IO.File]::WriteAllText($path, $text, $utf8)
    Write-Host "  $path"
}
# inline use: no XML prolog / doctype, no fixed size, the colour from CSS (currentColor)
function To-Inline([string]$svg, [string]$label) {
    $s = $svg -replace '(?s)^.*?(<svg\b)', '$1'
    $s = $s -replace ' width="100%" height="100%"', ''
    $s = $s.Replace($brand, "currentColor")
    $s = $s -replace '<svg\b', "<svg role=`"img`" aria-label=`"$label`" focusable=`"false`""
    $s.Trim() + "`n"
}

$full = Read-Svg "plpilot-full.svg"
$small = Read-Svg "plpilot-small.svg"
if (-not $full.Contains($brand) -or -not $small.Contains($brand)) { throw "The originals no longer use $brand - adjust `$brand in this script." }

Write-Host "== Logo variants"
Write-Text (Join-Path $logoDir "plpilot-full-dark.svg") $full.Replace($brand, $light)
Write-Text (Join-Path $logoDir "plpilot-small-dark.svg") $small.Replace($brand, $light)
foreach ($target in "src\PlsqlDevAgent.Core\UI\Web", "website\src\lib\assets") {
    Write-Text (Join-Path $Root "$target\logo-full.svg") (To-Inline $full "PL/Pilot")
    Write-Text (Join-Path $Root "$target\logo-small.svg") (To-Inline $small "PL/Pilot")
}

# browser tab: the square logo in the brand colour, lighter when the browser is dark
$fav = (To-Inline $small "PL/Pilot").Replace(' role="img" aria-label="PL/Pilot" focusable="false"', '')
$fav = $fav -replace '(<svg\b[^>]*>)', "`$1<style>svg{color:#3335B7}@media (prefers-color-scheme:dark){svg{color:$light}}</style>"
Write-Text (Join-Path $Root "website\static\favicon.svg") $fav

# PL/SQL Developer button: 21 x 21 raster, the IDE's icon colour (recoloured in dark themes like its own icons); no clip
# path (simple SVG for the IDE's renderer: the wings then end at the square instead of the circle - the same at this size)
$ide = $small.Replace($brand, $ideColor) -replace 'width="100%" height="100%"', 'width="21px" height="21px"'
$ide = $ide -replace '(?s)<clipPath id="_clip1">.*?</clipPath>', '' -replace ' clip-path="url\(#_clip1\)"', ''
Write-Text (Join-Path $Root "src\Shim\plpilot-toolbar.svg") $ide

# ---------------------------------------------------------------- window icons (.ico with PNG images)
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { Write-Warning "Microsoft Edge not found: the .ico files were not rendered."; return }
Add-Type -AssemblyName System.Drawing
$work = Join-Path ([IO.Path]::GetTempPath()) ("plpilot-logo-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
    foreach ($variant in @(@{ Name = "plpilot.ico"; Color = "#3335B7" }, @{ Name = "plpilot-dark.ico"; Color = $light })) {
        $svgFile = Join-Path $work "logo.svg"
        [IO.File]::WriteAllText($svgFile, $small.Replace($brand, $variant.Color), $utf8)
        $pngs = @()
        foreach ($n in $sizes) {
            # one render per size: Chromium rasterizes the vector at that size (crisper than scaling a large bitmap down)
            $html = Join-Path $work "r$n.html"
            [IO.File]::WriteAllText($html, "<html><body style='margin:0;background:transparent'><img src='logo.svg' width='$n' height='$n' style='display:block'></body></html>", $utf8)
            $shot = Join-Path $work "r$n.png"
            # Start-Process: Edge reports on stderr, which Windows PowerShell 5.1 would turn into an error
            Start-Process -FilePath $edge -Wait -WindowStyle Hidden -RedirectStandardError (Join-Path $work "edge.err") -ArgumentList @(
                "--headless=new", "--disable-gpu", "--hide-scrollbars", "--default-background-color=00000000", "--force-device-scale-factor=1",
                "--screenshot=`"$shot`"", "--window-size=300,300", ("file:///" + $html.Replace('\', '/')))
            for ($i = 0; $i -lt 50 -and -not (Test-Path $shot); $i++) { Start-Sleep -Milliseconds 100 }
            $img = [Drawing.Image]::FromFile($shot)
            try {
                $bmp = New-Object Drawing.Bitmap $n, $n, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
                $g = [Drawing.Graphics]::FromImage($bmp)
                $g.DrawImage($img, (New-Object Drawing.Rectangle 0, 0, $n, $n), (New-Object Drawing.Rectangle 0, 0, $n, $n), [Drawing.GraphicsUnit]::Pixel)
                $g.Dispose()
                $ms = New-Object IO.MemoryStream
                $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
                $bmp.Dispose()
                $pngs += , @($n, $ms.ToArray())
            }
            finally { $img.Dispose() }
        }
        # ICO: header, one 16-byte entry per image, then the PNG data (Windows Vista and later read PNG entries)
        $out = New-Object IO.MemoryStream
        $w = New-Object IO.BinaryWriter $out
        $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
        $offset = 6 + 16 * $pngs.Count
        foreach ($p in $pngs) {
            $n = $p[0]; $data = $p[1]
            $w.Write([byte]($n % 256)); $w.Write([byte]($n % 256)); $w.Write([byte]0); $w.Write([byte]0)
            $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
            $offset += $data.Length
        }
        foreach ($p in $pngs) { $w.Write([byte[]]$p[1]) }
        $w.Flush()
        $target = Join-Path $Root "src\PlsqlDevAgent.Core\UI\Icons\$($variant.Name)"
        [IO.File]::WriteAllBytes($target, $out.ToArray())
        Write-Host "  $target ($($pngs.Count) sizes)"
    }
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
