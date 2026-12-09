param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')][string]$Version = '0.4.1',
    [string]$Compiler,
    [string]$DotNet = 'dotnet',
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$publishDir = Join-Path $repo "dist\win-x64-$Version"
if (!$Compiler) {
    $installed = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($installed) { $Compiler = $installed.Source }
    else { $Compiler = Join-Path $repo '.local\installer-toolchain\inno-setup\ISCC.exe' }
}
$Compiler = (Resolve-Path -LiteralPath $Compiler).Path

if (!$SkipPublish) {
    Push-Location -LiteralPath $repo
    try {
        & $DotNet publish src/WwfLauncher -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $publishDir
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } finally {
        Pop-Location
    }
}

$launcher = Get-Item -LiteralPath (Join-Path $publishDir 'WwfLauncher.exe')
if (!$launcher.VersionInfo.ProductVersion.StartsWith($Version + '+') -and
    $launcher.VersionInfo.ProductVersion -ne $Version) {
    throw "Сборка лаунчера не соответствует $Version"
}
foreach ($file in 'hostpolicy.dll','coreclr.dll','WwfLauncher.runtimeconfig.json') {
    if (!(Test-Path -LiteralPath (Join-Path $publishDir $file) -PathType Leaf)) {
        throw "В автономной сборке нет $file"
    }
}

& $Compiler "/DAppVersion=$Version" "/DPublishDir=$publishDir" (Join-Path $repo 'installer\WwfLauncher.iss')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$setup = Get-Item -LiteralPath (Join-Path $repo "dist\WWF-Launcher-Setup-$Version-x64.exe")
$hash = (Get-FileHash -LiteralPath $setup.FullName).Hash.ToLowerInvariant()
$checksum = Join-Path $repo "dist\WWF-Launcher-Setup-$Version-x64.sha256"
Set-Content -LiteralPath $checksum -Value "$hash  $($setup.Name)" -Encoding ASCII
Write-Host "Установщик: $($setup.FullName)"
Write-Host "SHA-256: $hash"
