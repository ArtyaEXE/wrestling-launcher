param(
    [string]$Arcade = (Join-Path $PSScriptRoot '..\..\arcade'),
    [string]$GameBuild = '',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$arcade = (Resolve-Path $Arcade).Path
$build = if ($GameBuild) { (Resolve-Path $GameBuild).Path } else { Join-Path $arcade 'build\game' }
$builder = Join-Path $arcade 'tools\build_game.cmd'

if (-not $SkipBuild) {
    Write-Host "сборка игры: $builder"
    cmd /c "`"$builder`""
    if ($LASTEXITCODE -ne 0) {
        throw "build_game.cmd завершился с кодом $LASTEXITCODE"
    }
}

$commit = (git -C $arcade rev-parse --short HEAD 2>$null)
if (-not $commit) { $commit = 'unknown' }
$dirty = if ((git -C $arcade status --porcelain 2>$null)) { '1' } else { '0' }

$lines = @(
    "commit=$commit",
    "dirty=$dirty",
    "builtUtc=$((Get-Date).ToUniversalTime().ToString('o'))",
    "sourceTree=$arcade"
)
Set-Content -Path (Join-Path $build 'build-info.txt') -Value $lines -Encoding ASCII
Write-Host "build-info: commit=$commit dirty=$dirty"
