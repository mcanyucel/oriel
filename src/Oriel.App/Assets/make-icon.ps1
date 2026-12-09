# Rebuilds oriel.ico from oriel.svg, plus the installer's wizard images (installer/wizard-*.png). Needs Inkscape and ImageMagick 7 on PATH.
# Sizes up to 24 px come from oriel-small.svg, which drops details that blur at that size.
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$tmp = Join-Path ([IO.Path]::GetTempPath()) "oriel-icon-$PID"
New-Item -ItemType Directory -Force $tmp | Out-Null
try {
    $pngs = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
        $svg = if ($size -le 24) { 'oriel-small.svg' } else { 'oriel.svg' }
        $png = Join-Path $tmp "$size.png"
        inkscape (Join-Path $dir $svg) --export-type=png --export-filename=$png -w $size -h $size 2>$null | Out-Null
        if (-not (Test-Path $png)) { throw "Inkscape did not render $size px" }
        $png
    }
    magick @pngs (Join-Path $dir 'oriel.ico')
    # Inno Setup picks the wizard image closest to the display scaling (55 px at 100%).
    $installer = Join-Path $dir '..\..\..\installer'
    foreach ($size in 55, 69, 83, 110, 138) {
        $out = Join-Path $installer "wizard-$size.png"
        inkscape (Join-Path $dir 'oriel.svg') --export-type=png --export-filename=$out -w $size -h $size 2>$null | Out-Null
    }
    # The finish page's tall panel: the tile's dusk gradient with the icon on it (164x314 at 100%, 328x628 at 200%).
    foreach ($scale in 1, 2) {
        $w = 164 * $scale; $h = 314 * $scale; $icon = Join-Path $tmp "panel-icon-$scale.png"
        inkscape (Join-Path $dir 'oriel.svg') --export-type=png --export-filename=$icon -w (112 * $scale) -h (112 * $scale) 2>$null | Out-Null
        magick -size "${w}x${h}" gradient:'#4F46E5-#1E2A78' $icon -gravity center -composite (Join-Path $installer "wizard-panel-$w.png")
    }
    Write-Host "Wrote oriel.ico ($((Get-Item (Join-Path $dir 'oriel.ico')).Length) bytes)"
}
finally { Remove-Item -Recurse -Force $tmp }
