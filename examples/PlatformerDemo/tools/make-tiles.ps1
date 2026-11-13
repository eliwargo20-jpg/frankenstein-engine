<#
.SYNOPSIS
  Turns the ASCII level map below into the "tiles" array of the Tilemap in Scenes\EmberHollow.scene.json.
.DESCRIPTION
  The scene file is the source of truth for the game; this script only saves typing 768 numbers by hand.
  Edit the map, run the script and paste the printed rows over the "tiles" value of the object "terrain".

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-tiles.ps1

  The map is 64 columns x 12 rows. The Tilemap object sits at [0, 8], so the top of row r is y = 8 - r and the
  walkable ground surface (top of row 8) is y = 0. Column c covers x = c .. c + 1.

  Legend (tile = frame of Assets\Tiles\moss-tiles.png):
    .  empty (-1)
    G  grass (0)          <  grass, left end (1)     >  grass, right end (2)
    D  dirt (3)           P  dirt with pebbles (4)   X  deep dirt (11)
    S  mossy stone (5)    [  stone, left end (6)     ]  stone, right end (7)
    t  grass tuft (8)     f  flowers (9)             m  glow mushrooms (10)     (decoration: not solid)
#>
$ErrorActionPreference = "Stop"

$map = @(
    '................................................................',   # y  8 ..  7
    '................................................................',   # y  7 ..  6
    '................................................................',   # y  6 ..  5
    '>..............................................................<',   # y  5 ..  4   tops of the end walls
    'D.....................................[S].......f..tt..........D',   # y  4 ..  3   high stone ledge
    'D...............t..............................<GGGGG>.........D',   # y  3 ..  2   plateau
    'D...........tf.<G>...............[S]...........DDDDDDD.........D',   # y  2 ..  1   second step, low stone ledge
    'D.t.f.t..f.<GGGDDD.tf...........t...ft......f..DDDPDDD.ft.f.tf.D',   # y  1 ..  0   first step
    'DGGGGGGGGGGDDDDDDDGGG>........<GGGGGGGGGGGGGGGGDDDDDDDGGGGGGGGGD',   # y  0 .. -1   ground surface, the hollow
    'DDDPDDDDDDDDDPDDDDDDPD.tm..mt.DDDDPDDDDDDDDDPDDDDDDDDDDDDPDDDDDD',   # y -1 .. -2
    'DDPDDDDPDDDDDDDDDDPDDDGGGGGGGGDPDDDDDDDPDDDDDDDDDDPDDDDDDDDDDPDD',   # y -2 .. -3   floor of the hollow
    'XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX'    # y -3 .. -4
)

$legend = New-Object System.Collections.Hashtable ([System.StringComparer]::Ordinal)
foreach ($entry in @(@('.', -1), @('G', 0), @('<', 1), @('>', 2), @('D', 3), @('P', 4), @('S', 5), @('[', 6), @(']', 7),
                     @('t', 8), @('f', 9), @('m', 10), @('X', 11))) { $legend[[string]$entry[0]] = $entry[1] }

$lines = @()
for ($r = 0; $r -lt $map.Length; $r++) {
    $row = $map[$r]
    if ($row.Length -ne 64) { throw "Row $r has $($row.Length) characters, expected 64." }
    $values = @()
    foreach ($ch in $row.ToCharArray()) {
        $key = [string]$ch
        if (-not $legend.ContainsKey($key)) { throw "Row ${r}: unknown map character '$key'." }
        $values += ('{0,2}' -f $legend[$key])
    }
    $lines += '            ' + ($values -join ',')
}
'"tiles": ['
$lines -join ",`n"
']'
