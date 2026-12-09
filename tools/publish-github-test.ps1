param(
    [Parameter(Mandatory = $true)][ValidateRange(1, 2147483647)][int]$Version,
    [string]$Repository = 'ArtyaEXE/wrestling',
    [string]$SourceRoot,
    [switch]$PrepareOnly
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$Repository -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw 'Укажите репозиторий в формате владелец/имя.'
}
if (!$SourceRoot) {
    $homeDir = $env:WWF_LAUNCHER_HOME
    if (!$homeDir) { $homeDir = Join-Path $env:LOCALAPPDATA 'WWF' }
    $SourceRoot = Join-Path $homeDir 'source'
}
$package = (Resolve-Path -LiteralPath (Join-Path $SourceRoot ('test\' + $Version))).Path
$output = Join-Path $repo ('.local\github-release\' + $Repository.Replace('/','--') + '\test-' + $Version)
$tag = 'test-' + $Version

if (!(Test-Path -LiteralPath (Join-Path $output 'wwf-test-release.jws')) -or
    !(Test-Path -LiteralPath (Join-Path $output 'wwf-test-win-x64.zip'))) {
    dotnet run --project (Join-Path $repo 'src\WwfLauncher.Publish') -c Release -- --github-test $Repository $Version $package $output
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($PrepareOnly) { Write-Host $output; exit 0 }

$actual = gh repo view $Repository --json nameWithOwner --jq '.nameWithOwner'
if ($LASTEXITCODE -ne 0 -or $actual -ne $Repository) {
    throw 'Не удалось подтвердить репозиторий публикации.'
}
$archive = Join-Path $output 'wwf-test-win-x64.zip'
$signature = Join-Path $output 'wwf-test-release.jws'
gh release create $tag $archive $signature --repo $Repository --target master --prerelease --title "WWF Test $Version" --notes "WWF Test $Version"
exit $LASTEXITCODE
