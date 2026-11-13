<#
.SYNOPSIS
  Generates every image of the PlatformerDemo example from code, so the art is original and reproducible.
.DESCRIPTION
  Draws pixel art with System.Drawing and writes PNG files into ..\Assets\. No external images, fonts or random
  numbers are used: the same script always produces the same pixels. The .meta files next to the PNGs are written
  by hand and are not touched.

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-art.ps1

  Files written (all 32-bit RGBA PNG):
    Assets\Sprites\wick.png            240 x 24   player sheet, 10 cells of 24 x 24 (idle 0-1, run 2-7, jump 8, fall 9)
    Assets\Sprites\glow-seed.png        64 x 16   pickup, 4 cells of 16 x 16 (spin)
    Assets\Sprites\crate.png            16 x 16   pushable box
    Assets\Sprites\raft.png             48 x 8    moving platform
    Assets\Tiles\moss-tiles.png         72 x 54   tileset, 4 x 3 cells of 16 x 16, margin 1, spacing 2 (edges extruded)
    Assets\Backgrounds\sky.png         256 x 144  dusk sky, fixed to the camera
    Assets\Backgrounds\mountains.png   256 x 96   far parallax layer, tiles horizontally
    Assets\Backgrounds\hills.png       256 x 64   near parallax layer, tiles horizontally
#>
param([string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "Assets"))
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

# ---------------------------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------------------------
$script:colors = @{}
function Col([string]$hex) {
    if (-not $script:colors.ContainsKey($hex)) {
        $h = $hex.TrimStart('#')
        $a = 255
        if ($h.Length -eq 8) { $a = [Convert]::ToInt32($h.Substring(6, 2), 16) }
        $script:colors[$hex] = [System.Drawing.Color]::FromArgb($a,
            [Convert]::ToInt32($h.Substring(0, 2), 16), [Convert]::ToInt32($h.Substring(2, 2), 16), [Convert]::ToInt32($h.Substring(4, 2), 16))
    }
    return $script:colors[$hex]
}

function New-Canvas([int]$w, [int]$h) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::FromArgb(0, 0, 0, 0))
    $g.Dispose()
    return $bmp
}

# Sets one pixel; coordinates outside the canvas are ignored. $hex = '' leaves the pixel alone.
function P($bmp, [int]$x, [int]$y, [string]$hex) {
    if ($hex -eq '' -or $x -lt 0 -or $y -lt 0 -or $x -ge $bmp.Width -or $y -ge $bmp.Height) { return }
    $bmp.SetPixel($x, $y, (Col $hex))
}

function Rect($bmp, [int]$x, [int]$y, [int]$w, [int]$h, [string]$hex) {
    for ($j = 0; $j -lt $h; $j++) { for ($i = 0; $i -lt $w; $i++) { P $bmp ($x + $i) ($y + $j) $hex } }
}

# Draws rows of characters; $palette maps a character to a color, '.' and unknown characters are transparent.
function Blit($bmp, [int]$x, [int]$y, [string[]]$rows, [hashtable]$palette) {
    for ($j = 0; $j -lt $rows.Length; $j++) {
        $row = $rows[$j]
        for ($i = 0; $i -lt $row.Length; $i++) {
            $c = [string]$row[$i]
            if ($palette.ContainsKey($c)) { P $bmp ($x + $i) ($y + $j) $palette[$c] }
        }
    }
}

# Deterministic integer hash 0..(mod-1) of a cell; replaces random numbers.
function Hash([int]$x, [int]$y, [int]$seed, [int]$mod) {
    [long]$h = ([long]$x * 73856093L) -bxor ([long]$y * 19349663L) -bxor ([long]$seed * 83492791L)
    $h = (($h -bxor ($h -shr 13)) -band 0xFFFFFL) * 1274126177L      # masked first so the product fits in 64 bits
    $h = $h -band 0x7FFFFFFFL
    return [int](($h -shr 7) % $mod)
}

function Lerp-Hex([string]$a, [string]$b, [double]$t) {
    $ca = Col $a; $cb = Col $b
    $r = [int][Math]::Round($ca.R + ($cb.R - $ca.R) * $t)
    $g = [int][Math]::Round($ca.G + ($cb.G - $ca.G) * $t)
    $bl = [int][Math]::Round($ca.B + ($cb.B - $ca.B) * $t)
    return ('#{0:X2}{1:X2}{2:X2}' -f $r, $g, $bl)
}

function Save($bmp, [string]$relative) {
    $path = Join-Path $OutDir $relative
    New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    "{0,-34} {1} x {2}" -f $relative, $bmp.Width, $bmp.Height
    $bmp.Dispose()
}

# ---------------------------------------------------------------------------------------------------------------
# Player: "Wick", a hooded wanderer with an ember scarf. Faces right. 10 cells of 24 x 24.
# The feet touch the bottom pixel row of the cell, so the sprite's bottom edge is the ground line.
# ---------------------------------------------------------------------------------------------------------------
# PowerShell's @{} literals ignore case, so the palette is a case-sensitive Hashtable ('H' and 'h' are different colors).
$wickPalette = New-Object System.Collections.Hashtable ([System.StringComparer]::Ordinal)
foreach ($entry in @(@('O', '#161523'), @('H', '#1F4E5A'), @('h', '#2F7C86'), @('F', '#F2D9B1'), @('f', '#D9B48C'),
                     @('E', '#161523'), @('S', '#F28C28'), @('s', '#C8601C'), @('T', '#3D4480'), @('t', '#5A63B0'))) {
    $wickPalette[$entry[0]] = $entry[1]
}
$wickBody = @(
    '.......OO...............',
    '......OHHOOOOO..........',
    '......OHHhhhhhOO........',
    '.......OHhhhhhhhO.......',
    '.......OHhhhhhhhhO......',
    '......OHHhFFFFFFhO......',
    '......OHHFFFFEFFEO......',
    '......OHHFFFFEFFEO......',
    '......OHHFFFFFFFfO......',
    '.......OHhFFFFffO.......',
    '.......SSSSSSSSSO.......',
    '.......OsssssssO........',
    '.......OTTTTtTTO........',
    '.......OTTTTtTTO........',
    '.......OTTTTtTTO........',
    '.......OTTTTTTTO........'
)
$legDark = '#22243F'; $legLight = '#2E3158'; $boot = '#7A4A2B'; $bootDark = '#5A351F'

# One leg: from the hip down to the foot, then a boot whose toe points right. $lift raises the foot.
function Draw-Leg($bmp, [int]$ox, [int]$hipX, [int]$hipY, [int]$footX, [int]$lift, [string]$color, [string]$bootColor) {
    $footY = 21 - $lift
    $steps = [Math]::Max(1, $footY - $hipY)
    for ($i = 0; $i -le $steps; $i++) {
        $t = $i / [double]$steps
        $x = [int][Math]::Round($hipX + ($footX - $hipX) * $t)
        $y = $hipY + $i
        if ($y -gt $footY) { break }
        P $bmp ($ox + $x) $y $color
        P $bmp ($ox + $x + 1) $y $color
    }
    Rect $bmp ($ox + $footX) ($footY + 1) 3 2 $bootColor
    P $bmp ($ox + $footX + 3) ($footY + 2) $bootColor
}

# Scarf tail: a list of pixels relative to the knot behind the neck; drawn two pixels tall.
function Draw-Tail($bmp, [int]$ox, [int]$oy, [int[][]]$points) {
    foreach ($p in $points) {
        P $bmp ($ox + $p[0]) ($oy + $p[1]) '#F28C28'
        P $bmp ($ox + $p[0]) ($oy + $p[1] + 1) '#C8601C'
    }
}

function Draw-Wick($bmp, [int]$cell, [int]$bob, [int[]]$backLeg, [int[]]$frontLeg, [int[][]]$tail, [bool]$armUp) {
    $ox = $cell * 24
    $top = 2 + $bob                    # body rows 0..15 land on y = top .. top+15
    $hipY = $top + 16
    Draw-Leg $bmp $ox 9 $hipY (9 + $backLeg[0]) $backLeg[1] $legDark $bootDark
    Draw-Leg $bmp $ox 12 $hipY (12 + $frontLeg[0]) $frontLeg[1] $legLight $boot
    Draw-Tail $bmp $ox ($top + 10) $tail
    Blit $bmp $ox $top $wickBody $wickPalette
    # Hand: resting at the side, or raised while in the air.
    if ($armUp) { Rect $bmp ($ox + 16) ($top + 10) 2 2 '#F2D9B1' } else { Rect $bmp ($ox + 15) ($top + 14) 2 2 '#F2D9B1' }
}

$wick = New-Canvas 240 24
# idle (two frames: breathing; the scarf tail hangs)
Draw-Wick $wick 0 0 @(0, 0) @(0, 0) @(@(6, 1), @(5, 2), @(5, 3), @(4, 4)) $false
Draw-Wick $wick 1 1 @(0, 0) @(0, 0) @(@(6, 1), @(5, 2), @(4, 3), @(4, 4)) $false
# run (six frames: the legs swing in opposite phase, the body bobs, the tail streams behind and waves)
for ($i = 0; $i -lt 6; $i++) {
    $a = 2 * [Math]::PI * $i / 6.0
    $fx = [int][Math]::Round(3 * [Math]::Cos($a)); $fl = [int][Math]::Max(0, [Math]::Round(2 * [Math]::Sin($a)))
    $bx = [int][Math]::Round(-3 * [Math]::Cos($a)); $bl = [int][Math]::Max(0, [Math]::Round(-2 * [Math]::Sin($a)))
    $bobRun = 0; if ($i % 3 -eq 1) { $bobRun = -1 }
    $w0 = [int][Math]::Round([Math]::Sin($a)); $w1 = [int][Math]::Round([Math]::Sin($a + 1.6))
    Draw-Wick $wick (2 + $i) $bobRun @($bx, $bl) @($fx, $fl) @(@(6, 0), @(5, 0), @(4, $w0), @(3, $w0), @(2, $w1), @(1, $w1)) $false
}
# jump (legs tucked, tail streams down) and fall (legs spread, tail streams up)
Draw-Wick $wick 8 -1 @(-2, 2) @(2, 3) @(@(6, 1), @(5, 2), @(4, 3), @(3, 4), @(2, 5)) $true
Draw-Wick $wick 9 0 @(-3, 0) @(3, 1) @(@(6, -1), @(5, -2), @(4, -3), @(3, -4), @(2, -5)) $true
Save $wick 'Sprites\wick.png'

# ---------------------------------------------------------------------------------------------------------------
# Pickup: a spinning "glow seed" (4 cells of 16 x 16). The width changes per frame to fake a rotation.
# ---------------------------------------------------------------------------------------------------------------
$seed = New-Canvas 64 16
$halfWidths = @(5, 3, 1, 3)
for ($f = 0; $f -lt 4; $f++) {
    $cx = $f * 16 + 8; $hw = $halfWidths[$f]
    for ($y = 2; $y -le 13; $y++) {
        # Teardrop outline: pointed at the top, round at the bottom.
        $ty = ($y - 2) / 11.0
        $shape = [Math]::Sin([Math]::PI * [Math]::Pow($ty, 0.65))
        $w = [int][Math]::Round($hw * $shape)
        for ($x = -$w; $x -le $w; $x++) {
            $edge = ($x -eq -$w -or $x -eq $w -or $y -eq 2 -or $y -eq 13)
            $c = '#FFD95A'
            if ($x -lt 0) { $c = '#FFF2A8' }
            if ($x -gt [int]($w / 2)) { $c = '#E8A735' }
            if ($edge) { $c = '#8A5A12' }
            P $seed ($cx + $x) $y $c
        }
    }
    P $seed $cx 1 '#8A5A12'
    P $seed $cx 0 '#6FBF5A'; P $seed ($cx + 1) 0 '#6FBF5A'    # tiny sprout on top
}
Save $seed 'Sprites\glow-seed.png'

# ---------------------------------------------------------------------------------------------------------------
# Pushable crate (16 x 16) and the moving raft (48 x 8)
# ---------------------------------------------------------------------------------------------------------------
$crate = New-Canvas 16 16
Rect $crate 0 0 16 16 '#4A2F1C'
Rect $crate 1 1 14 14 '#B07A45'
for ($y = 1; $y -lt 15; $y++) { for ($x = 1; $x -lt 15; $x++) {
    if (($x - 1) % 5 -eq 4) { P $crate $x $y '#946236' }                          # plank seams
    elseif ((Hash $x $y 11 9) -eq 0) { P $crate $x $y '#C28C55' }                 # wood grain
} }
Rect $crate 1 1 14 2 '#7A5230'; Rect $crate 1 13 14 2 '#7A5230'                   # top and bottom rails
Rect $crate 1 1 2 14 '#7A5230'; Rect $crate 13 1 2 14 '#7A5230'                   # side rails
for ($i = 3; $i -lt 13; $i++) { P $crate $i $i '#7A5230'; P $crate ($i + 1) $i '#7A5230' }   # diagonal brace
foreach ($c in @(@(2, 2), @(13, 2), @(2, 13), @(13, 13))) { P $crate $c[0] $c[1] '#D9C7A3' } # nails
Save $crate 'Sprites\crate.png'

$raft = New-Canvas 48 8
Rect $raft 0 0 48 8 '#4A2F1C'
Rect $raft 1 1 46 3 '#C89858'
Rect $raft 1 4 46 3 '#9A6C3A'
for ($x = 1; $x -lt 47; $x++) {
    if ($x % 8 -eq 0) { Rect $raft $x 1 1 6 '#6E4A28' }                           # gaps between the logs
    elseif ((Hash $x 3 5 6) -eq 0) { P $raft $x 2 '#DDB377' }
}
Rect $raft 3 0 2 8 '#E9DFC2'; Rect $raft 43 0 2 8 '#E9DFC2'                       # rope bindings
Save $raft 'Sprites\raft.png'

# ---------------------------------------------------------------------------------------------------------------
# Tileset: 4 x 3 cells of 16 x 16. Each cell is surrounded by a 1-pixel copy of its own edge ("extrusion"), which is
# why the .meta uses margin 1 and spacing 2: texture sampling at a cell edge can then never pick up a neighbour.
#   0 grass   1 grass left end   2 grass right end   3 dirt
#   4 dirt with pebbles   5 mossy stone   6 stone left end   7 stone right end
#   8 grass tuft   9 flower   10 glow mushroom   11 deep dirt
# ---------------------------------------------------------------------------------------------------------------
function New-Tile { return ,(New-Canvas 16 16) }

function Fill-Dirt($t, [int]$seedNo, [bool]$deep) {
    $base = '#6B4A3A'; $dark = '#573B2E'; $light = '#7D5947'
    if ($deep) { $base = '#573B2E'; $dark = '#46302A'; $light = '#644436' }
    for ($y = 0; $y -lt 16; $y++) { for ($x = 0; $x -lt 16; $x++) {
        $n = Hash $x $y $seedNo 14
        $c = $base
        if ($n -eq 0) { $c = $dark } elseif ($n -eq 1) { $c = $light }
        P $t $x $y $c
    } }
}

function Add-Grass($t) {
    for ($x = 0; $x -lt 16; $x++) {
        $depth = 4 + (Hash $x 0 3 3)                # ragged lower edge of the turf: 4..6 pixels
        for ($y = 0; $y -lt $depth; $y++) {
            $c = '#3F8F46'
            if ($y -eq 0) { $c = '#8EDB62' } elseif ($y -eq 1) { $c = '#5FB750' } elseif ($y -eq $depth - 1) { $c = '#2F6E3B' }
            P $t $x $y $c
        }
    }
}

function Fill-Stone($t) {
    Rect $t 0 0 16 16 '#7C8796'
    # Two rows of bricks with offset joints.
    Rect $t 0 9 16 1 '#565F6E'; Rect $t 0 15 16 1 '#565F6E'
    Rect $t 7 4 1 5 '#565F6E'; Rect $t 3 10 1 5 '#565F6E'; Rect $t 12 10 1 5 '#565F6E'
    for ($y = 4; $y -lt 15; $y++) { for ($x = 0; $x -lt 16; $x++) {
        if ((Hash $x $y 21 11) -eq 0 -and $t.GetPixel($x, $y).ToArgb() -eq (Col '#7C8796').ToArgb()) { P $t $x $y '#909BAA' }
    } }
    for ($x = 0; $x -lt 16; $x++) {                 # moss on top
        $depth = 3 + (Hash $x 1 8 2)
        for ($y = 0; $y -lt $depth; $y++) {
            $c = '#4C9A6A'
            if ($y -eq 0) { $c = '#9BE08A' } elseif ($y -eq $depth - 1) { $c = '#357552' }
            P $t $x $y $c
        }
    }
}

# Rounds the outer top corner and darkens the outer edge of an end tile. $left = which side is the outside.
function Shape-End($t, [bool]$left, [string]$edge) {
    $x0 = 15; if ($left) { $x0 = 0 }
    $x1 = 14; if ($left) { $x1 = 1 }
    $clear = [System.Drawing.Color]::FromArgb(0, 0, 0, 0)
    $t.SetPixel($x0, 0, $clear); $t.SetPixel($x0, 1, $clear); $t.SetPixel($x1, 0, $clear)
    for ($y = 2; $y -lt 16; $y++) { P $t $x0 $y $edge }
}

$tiles = @()
$t = New-Tile; Fill-Dirt $t 1 $false; Add-Grass $t; $tiles += $t                                   # 0
$t = New-Tile; Fill-Dirt $t 1 $false; Add-Grass $t; Shape-End $t $true '#46302A'; $tiles += $t     # 1
$t = New-Tile; Fill-Dirt $t 1 $false; Add-Grass $t; Shape-End $t $false '#46302A'; $tiles += $t    # 2
$t = New-Tile; Fill-Dirt $t 2 $false; $tiles += $t                                                 # 3
$t = New-Tile; Fill-Dirt $t 4 $false                                                               # 4
foreach ($p in @(@(3, 4), @(10, 3), @(6, 10), @(12, 11))) {
    Rect $t $p[0] $p[1] 3 2 '#A3927E'; P $t $p[0] ($p[1] + 1) '#857565'; P $t ($p[0] + 2) $p[1] '#BDAE9B'
}
$tiles += $t
$t = New-Tile; Fill-Stone $t; $tiles += $t                                                         # 5
$t = New-Tile; Fill-Stone $t; Shape-End $t $true '#565F6E'; $tiles += $t                           # 6
$t = New-Tile; Fill-Stone $t; Shape-End $t $false '#565F6E'; $tiles += $t                          # 7
$t = New-Tile                                                                                      # 8 grass tuft
foreach ($b in @(@(2, 4), @(4, 6), @(6, 3), @(9, 5), @(11, 7), @(13, 4))) {
    for ($i = 0; $i -lt $b[1]; $i++) {
        $c = '#3F8F46'; if ($i -ge $b[1] - 2) { $c = '#8EDB62' }
        P $t $b[0] (15 - $i) $c
    }
}
$tiles += $t
$t = New-Tile                                                                                      # 9 flower
Rect $t 7 7 1 9 '#3F8F46'; P $t 6 11 '#5FB750'; P $t 5 10 '#5FB750'; P $t 8 13 '#5FB750'; P $t 9 12 '#5FB750'
Rect $t 6 3 3 3 '#F5A3C7'; P $t 7 2 '#F5A3C7'; P $t 5 4 '#F5A3C7'; P $t 9 4 '#F5A3C7'; P $t 7 6 '#F5A3C7'
P $t 7 4 '#FFE27A'
Rect $t 12 12 1 4 '#3F8F46'; Rect $t 11 10 3 2 '#FFFFFF'; P $t 12 11 '#FFE27A'
$tiles += $t
$t = New-Tile                                                                                      # 10 glow mushroom
Rect $t 7 10 2 6 '#E8E2CF'; P $t 8 12 '#C9C1A8'; P $t 8 14 '#C9C1A8'
Rect $t 4 7 8 3 '#39B8B0'; Rect $t 5 5 6 2 '#39B8B0'; Rect $t 6 4 4 1 '#39B8B0'
Rect $t 4 9 8 1 '#237D7C'; Rect $t 6 5 2 1 '#B6FFF2'; P $t 9 7 '#B6FFF2'; P $t 5 8 '#B6FFF2'
Rect $t 2 13 1 3 '#E8E2CF'; Rect $t 1 12 3 1 '#39B8B0'; P $t 2 11 '#39B8B0'
$tiles += $t
$t = New-Tile; Fill-Dirt $t 6 $true; $tiles += $t                                                  # 11

$sheet = New-Canvas 72 54
for ($n = 0; $n -lt $tiles.Count; $n++) {
    $ox = 1 + ($n % 4) * 18; $oy = 1 + [int][Math]::Floor($n / 4) * 18
    $tile = $tiles[$n]
    for ($y = -1; $y -le 16; $y++) { for ($x = -1; $x -le 16; $x++) {
        $sx = [Math]::Min(15, [Math]::Max(0, $x)); $sy = [Math]::Min(15, [Math]::Max(0, $y))
        $sheet.SetPixel($ox + $x, $oy + $y, $tile.GetPixel($sx, $sy))
    } }
    $tile.Dispose()
}
Save $sheet 'Tiles\moss-tiles.png'

# ---------------------------------------------------------------------------------------------------------------
# Backgrounds
# ---------------------------------------------------------------------------------------------------------------
# Sky: dusk gradient in dithered bands, a low sun, a few clouds and stars near the top.
$sky = New-Canvas 256 144
$stops = @('#232A55', '#3B3F7A', '#6A5A9C', '#B26E94', '#E8937F', '#F7C89B')
$bands = 18
for ($y = 0; $y -lt 144; $y++) {
    for ($x = 0; $x -lt 256; $x++) {
        $v = $y / 143.0 * $bands
        $band = [Math]::Floor($v)
        # Checkerboard dither in the lower third of each band softens the steps.
        if (($v - $band) -gt 0.66 -and (($x + $y) % 2 -eq 0)) { $band++ }
        $t = [Math]::Min(1.0, $band / [double]$bands) * ($stops.Count - 1)
        $i = [int][Math]::Min($stops.Count - 2, [Math]::Floor($t))
        $sky.SetPixel($x, $y, (Col (Lerp-Hex $stops[$i] $stops[$i + 1] ($t - $i))))
    }
}
for ($n = 0; $n -lt 70; $n++) {                                                   # stars
    $sx = Hash $n 1 31 256; $sy = Hash $n 2 37 56
    $c = '#FFFFFF'; if ($n % 3 -eq 0) { $c = '#C9C6F2' }
    P $sky $sx $sy $c
    if ($n % 9 -eq 0) { P $sky ($sx + 1) $sy '#C9C6F2'; P $sky $sx ($sy + 1) '#C9C6F2' }
}
$sunX = 168; $sunY = 86
for ($y = -22; $y -le 22; $y++) { for ($x = -22; $x -le 22; $x++) {
    $d = [Math]::Sqrt($x * $x + $y * $y)
    if ($d -le 13) { P $sky ($sunX + $x) ($sunY + $y) '#FFF1C4' }
    elseif ($d -le 17 -and (($x + $y) % 2 -eq 0)) { P $sky ($sunX + $x) ($sunY + $y) '#FFD9A6' }
    elseif ($d -le 21 -and ($x % 2 -eq 0) -and ($y % 2 -eq 0)) { P $sky ($sunX + $x) ($sunY + $y) '#FFD9A6' }
} }
foreach ($c in @(@(40, 70, 26), @(58, 74, 18), @(118, 58, 22), @(206, 66, 30), @(226, 71, 16), @(92, 92, 20))) {   # clouds
    for ($row = 0; $row -lt 4; $row++) {
        $half = [int]($c[2] * (1 - [Math]::Abs($row - 1.5) / 3.0) / 1.2)
        $color = '#F9D7C0'; if ($row -ge 2) { $color = '#D9A2A8' }
        Rect $sky ($c[0] - $half) ($c[1] + $row) ($half * 2) 1 $color
    }
}
Save $sky 'Backgrounds\sky.png'

# Far mountains: a ridge line built from sine waves whose periods divide the width, so the image tiles seamlessly.
$mt = New-Canvas 256 96
function Ridge([int]$x) {
    $u = 2 * [Math]::PI * $x / 256.0
    $tri = [Math]::Abs((($x + 40) % 128) - 64) / 64.0          # 0..1 triangle wave: sharp peaks every 128 px
    return 30 + 34 * (1 - $tri) + 9 * [Math]::Sin(3 * $u + 0.6) + 4 * [Math]::Sin(11 * $u)
}
for ($x = 0; $x -lt 256; $x++) {
    $h = [int][Math]::Round((Ridge $x))
    $rising = (Ridge ($x + 1)) -gt (Ridge $x)                  # the slope facing the sun (right side) is lit
    for ($y = 96 - $h; $y -lt 96; $y++) {
        $depth = $y - (96 - $h)
        $c = '#4B4A80'
        if (-not $rising -and $depth -lt 14) { $c = '#6C68A6' }
        if ($h -gt 62 -and $depth -lt (($h - 62) + (Hash $x 0 9 3))) { $c = '#E7DDF2' }   # snow on the highest peaks
        if ($y -gt 78 -and (($x + $y) % 2 -eq 0)) { $c = '#5A5890' }                    # haze towards the base
        if ($y -gt 88) { $c = '#5A5890' }
        P $mt $x $y $c
    }
}
Save $mt 'Backgrounds\mountains.png'

# Near hills with pines; also periodic over the width.
$hl = New-Canvas 256 64
function Hill([int]$x) {
    $u = 2 * [Math]::PI * $x / 256.0
    return 26 + 9 * [Math]::Sin(2 * $u + 1.0) + 5 * [Math]::Sin(5 * $u + 2.2)
}
for ($x = 0; $x -lt 256; $x++) {
    $h = [int][Math]::Round((Hill $x))
    for ($y = 64 - $h; $y -lt 64; $y++) {
        $c = '#1E4A52'
        if ($y -lt 64 - $h + 2) { $c = '#2F6F6A' }
        P $hl $x $y $c
    }
}
for ($n = 0; $n -lt 16; $n++) {                                                   # one pine every 16 px
    $cx = $n * 16 + 4 + (Hash $n 0 13 8)
    $baseY = 64 - [int][Math]::Round((Hill $cx)) + 1
    $height = 9 + (Hash $n 1 17 10)
    for ($i = 0; $i -lt $height; $i++) {
        $half = [int][Math]::Floor(($i % 5 + $i / 3) / 2) + 1    # stepped silhouette: tiers that widen downwards
        $y = $baseY - $height + $i
        for ($x = -$half; $x -le $half; $x++) {
            $c = '#17393F'; if ($x -eq $half -and $i % 5 -ne 4) { $c = '#2F6F6A' }
            P $hl ((($cx + $x) % 256 + 256) % 256) $y $c
        }
    }
}
Save $hl 'Backgrounds\hills.png'
