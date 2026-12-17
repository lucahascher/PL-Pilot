<#
.SYNOPSIS
  Derives every logo file of PL/Pilot from the two originals in docs\images\logo\source (unchanged as delivered):
    PLpilot_full.svg   wide logo (wings spread)          PLpilot_small.svg   square logo (round crop)

  All variants use PL/Pilot's blue – the blue of the chat window's and the website's buttons (#005fb8), in light and
  dark mode alike (the user's choice) – instead of the colour of the originals. Only the README's dark variant uses the
  lighter blue (#4daafc): GitHub's dark page would swallow the darker one.

  Writes (run it again after the originals change, then commit the results):
    docs\images\logo\plpilot-*.svg, *-dark.svg      README (light / dark mode on GitHub)
    src\PlsqlDevAgent.Core\UI\Web\logo-*.svg        chat window (inline, colour from the page: currentColor)
    src\PlsqlDevAgent.Core\UI\Icons\plpilot.ico     chat window title bar
    src\Shim\plpilot-toolbar.svg                    PL/SQL Developer toolbar / ribbon button (IDE icon colour)
    website\src\lib\assets\logo-*.svg               website (inline, currentColor)
    website\static\favicon.svg                      browser tab

  Colours and sizes are written as SVG attributes, not as style="…": a strict Content-Security-Policy blocks inline
  styles (the website has one – with style attributes the logo turned black there), and simple SVG renderers such as
  PL/SQL Developer's understand attributes best.

  The .ico files are rendered with Microsoft Edge (headless); without Edge they are left as they are.
#>
param([string]$Root = (Split-Path $PSScriptRoot -Parent))

$ErrorActionPreference = "Stop"
$logoDir = Join-Path $Root "docs\images\logo"
$sourceDir = Join-Path $logoDir "source"
$original = "rgb(51,53,183)"   # the colour of the originals
$blue = "#005fb8"              # PL/Pilot's blue (chat window, window icon, website, favicon – light and dark mode)
$blueDark = "#4daafc"          # the lighter blue, only for the README on GitHub's dark page
$ideColor = "#434A54"          # PL/SQL Developer recolours this one for its dark themes
$utf8 = New-Object Text.UTF8Encoding($false)

function Write-Text([string]$path, [string]$text) {
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    [IO.File]::WriteAllText($path, $text, $utf8)
    Write-Host "  $path"
}

# style="fill:x;stroke-width:9px" -> fill="x" stroke-width="9"
function To-Attributes([string]$svg) {
    [regex]::Replace($svg, '\sstyle="([^"]*)"', {
        param($m)
        $out = ""
        foreach ($decl in $m.Groups[1].Value.Split(';')) {
            $p = $decl.Split(':', 2)
            if ($p.Count -ne 2 -or -not $p[0].Trim()) { continue }
            $name = $p[0].Trim()
            $value = $p[1].Trim()
            if ($name -eq "stroke-width") { $value = $value -replace 'px$', '' }
            $out += " $name=`"$value`""
        }
        $out
    })
}

function Read-Original([string]$name) {
    $svg = [IO.File]::ReadAllText((Join-Path $sourceDir $name), [Text.Encoding]::UTF8)
    if (-not $svg.Contains($original)) { throw "$name no longer uses $original - adjust `$original in this script." }
    $svg = To-Attributes $svg
    if ($svg -match '\sstyle=') { throw "$name still has style attributes after the conversion." }
    $svg
}

# inline use: no XML prolog / doctype, no fixed size, the colour from CSS (currentColor)
function To-Inline([string]$svg) {
    $s = $svg -replace '(?s)^.*?(<svg\b)', '$1'
    $s = $s -replace ' width="100%" height="100%"', ''
    $s = $s.Replace($original, "currentColor")
    $s = $s -replace '<svg\b', '<svg role="img" aria-label="PL/Pilot" focusable="false"'
    $s.Trim() + "`n"
}

$full = Read-Original "PLpilot_full.svg"
$small = Read-Original "PLpilot_small.svg"

Write-Host "== Logo variants"
Write-Text (Join-Path $logoDir "plpilot-full.svg") $full.Replace($original, $blue)
Write-Text (Join-Path $logoDir "plpilot-small.svg") $small.Replace($original, $blue)
Write-Text (Join-Path $logoDir "plpilot-full-dark.svg") $full.Replace($original, $blueDark)
Write-Text (Join-Path $logoDir "plpilot-small-dark.svg") $small.Replace($original, $blueDark)
foreach ($target in "src\PlsqlDevAgent.Core\UI\Web", "website\src\lib\assets") {
    Write-Text (Join-Path $Root "$target\logo-full.svg") (To-Inline $full)
    Write-Text (Join-Path $Root "$target\logo-small.svg") (To-Inline $small)
}

# browser tab: the blue of the website's download button, in light and dark browsers alike (like the logo on the site);
# the colour attribute of <svg> is what currentColor means
$fav = (To-Inline $small).Replace(' role="img" aria-label="PL/Pilot" focusable="false"', " color=`"$blue`"")
Write-Text (Join-Path $Root "website\static\favicon.svg") $fav

# PL/SQL Developer button: 21 x 21 raster, the IDE's icon colour (recoloured in dark themes like its own icons); no clip
# path (the wings then end at the square instead of the circle - the same at this size)
$ide = $small.Replace($original, $ideColor) -replace 'width="100%" height="100%"', 'width="21px" height="21px"'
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
    # one icon for light and dark title bars (the user wanted the website's blue everywhere in the application)
    foreach ($variant in @(@{ Name = "plpilot.ico"; Color = $blue })) {
        [IO.File]::WriteAllText((Join-Path $work "logo.svg"), $small.Replace($original, $variant.Color), $utf8)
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
            Remove-Item $shot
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
