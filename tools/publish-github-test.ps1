param(
    [Parameter(Mandatory = $true)][ValidateRange(1, 2147483647)][int]$Version,
    [string]$Repository = $env:WWF_GITHUB_TEST_REPO,
    [string]$SourceRoot,
    [string]$TokenFile,
    [switch]$PrepareOnly
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$Repository -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw 'Укажите приватный репозиторий через WWF_GITHUB_TEST_REPO или -Repository.'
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

$priorToken = $env:GH_TOKEN
if ($TokenFile) {
    $text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $TokenFile).Path)
    $matchesFound = [regex]::Matches($text, '\b(?:github_pat_[A-Za-z0-9_]+|gh[pousr]_[A-Za-z0-9_]+)\b')
    if ($matchesFound.Count -ne 1) { throw 'В файле должен быть ровно один токен GitHub.' }
    $env:GH_TOKEN = $matchesFound[0].Value
}
try {
    $visibility = gh repo view $Repository --json visibility --jq '.visibility'
    if ($LASTEXITCODE -ne 0 -or $visibility -ne 'PRIVATE') {
        throw 'Публикация Test требует доступа к приватному репозиторию.'
    }
    $archive = Join-Path $output 'wwf-test-win-x64.zip'
    $signature = Join-Path $output 'wwf-test-release.jws'
    gh release create $tag $archive $signature --repo $Repository --target master --prerelease --title "WWF Test $Version" --notes "WWF Test $Version"
    exit $LASTEXITCODE
} finally {
    $env:GH_TOKEN = $priorToken
}
