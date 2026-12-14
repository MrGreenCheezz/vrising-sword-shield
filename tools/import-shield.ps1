# A shield model (his generator's .glb, or any .glb / .fbx / .obj) -> a light one -> the game's shield folder, so the
# workshop (Num *) lists it at once, with no rebuild of the mod and no restart of the game.
#
#   powershell -ExecutionPolicy Bypass -File tools\import-shield.ps1 -Model C:\Users\Administrator\Downloads\Shields\models\shield_11.glb
#   ... -Name copper_round          the name in the workshop (default: the file's name)
#   ... -Words "fire=0.15 cutkeep thick=0.008 reach=0.06"   the optimizer's words (see tools\shield_optimize.py)
#   ... -NoCopy                     only optimize (into exports\generated-shields\<name>), copy nothing into the game
#
# 1. Blender (his, headless) runs tools\shield_optimize.py: about 1500 triangles, 512 px maps, 0.7 m;
# 2. report.json is read: a model in tens of pieces after the remesh is a shredded one (thin sheets): said loudly;
# 3. the five files the mod reads (part0.vtx, part0.idx, shield_bc.png, shield_mask.png, shield_n_game.png) and
#    model.json go to <game>\BepInEx\SwordShield\models\<name>\. A model of the same name is replaced: the mod reads it
#    anew when it changed.
param(
    [Parameter(Mandatory = $true)][string]$Model,
    [string]$Name = '',
    [string]$Words = 'thick=0.008 reach=0.06',
    [int]$Triangles = 1500,
    [int]$Texture = 512,
    [double]$Size = 0.7,
    [string]$Blender = 'E:\SteamLibrary\steamapps\common\Blender\blender.exe',
    [string]$Game = 'D:\SteamLibrary\steamapps\common\VRising',
    [string]$Root = 'C:\Users\Administrator\Desktop\VrisingModServer',
    [switch]$NoCopy
)
$ErrorActionPreference = 'Stop'
$Model = (Resolve-Path $Model).Path
if ($Name -eq '') { $Name = [IO.Path]::GetFileNameWithoutExtension($Model) }
if ($Name -notmatch '^[A-Za-z0-9_\-]+$') { throw "the name '$Name': latin letters, digits, _ and - only" }
if (-not (Test-Path $Blender)) { throw "no Blender at $Blender (give -Blender <path to blender.exe>)" }
$script = Join-Path $Root 'mods\SwordShield\tools\shield_optimize.py'
$out = Join-Path $Root "exports\generated-shields\$Name"
New-Item -ItemType Directory -Force $out | Out-Null

Write-Host "1. optimizing $Model -> $out"
$inv = [Globalization.CultureInfo]::InvariantCulture
$list = @('--background', '--factory-startup', '--python', $script, '--', $Model, $out, "$Triangles", "$Texture", $Size.ToString($inv), '0.006', '40') + ($Words -split '\s+' | Where-Object { $_ -ne '' })
$line = ($list | ForEach-Object { '"' + $_ + '"' }) -join ' '
$log = Join-Path $out 'blender.log'
$p = Start-Process -FilePath $Blender -ArgumentList $line -NoNewWindow -Wait -PassThru -RedirectStandardOutput $log -RedirectStandardError (Join-Path $out 'blender.err.log')
if ($p.ExitCode -ne 0) { Get-Content $log -Tail 20; throw "Blender ended with $($p.ExitCode) (its log: $log)" }

$need = 'part0.vtx', 'part0.idx', 'shield_bc.png', 'shield_mask.png', 'shield_n_game.png'
foreach ($f in $need) { if (-not (Test-Path (Join-Path $out $f))) { Get-Content $log -Tail 20; throw "the optimizer wrote no $f (its log: $log)" } }

$report = Join-Path $out 'report.json'
if (Test-Path $report) {
    $r = Get-Content $report -Raw | ConvertFrom-Json
    Write-Host ("2. {0} -> {1} triangles; pieces after the remesh: {2}" -f $r.input_triangles, $r.output_triangles, $r.remesh_parts)
    if ($r.remesh_parts -gt 10) {
        Write-Warning "the model came out in $($r.remesh_parts) pieces: thin sheets were shredded. Try -Words 'thick=0.008 reach=0.06' or a larger thick=."
    }
}

if ($NoCopy) { Write-Host "3. not copied (-NoCopy): $out"; exit 0 }
$dest = Join-Path $Game "BepInEx\SwordShield\models\$Name"
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($f in $need + 'model.json') { $src = Join-Path $out $f; if (Test-Path $src) { Copy-Item $src $dest -Force } }
# part0.vtx last: its write time is what tells the mod the model changed
Copy-Item (Join-Path $out 'part0.vtx') $dest -Force
Write-Host "3. in the game: $dest"
Write-Host "   in the game: Num * opens the workshop, 'Модель' < > picks '$Name'."
