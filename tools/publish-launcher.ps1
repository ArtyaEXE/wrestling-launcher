param(
    [string]$Version = '0.2.0',
    [string]$UpdateRoot = '',
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $UpdateRoot) { $UpdateRoot = Join-Path $env:LOCALAPPDATA 'WWF\launcher-updates' }

$parsed = [Version]$Version
if ($parsed.Build -lt 0) { $parsed = [Version]::new($parsed.Major, $parsed.Minor, 0, 0) }
if ($parsed.Revision -lt 0) { $parsed = [Version]::new($parsed.Major, $parsed.Minor, [Math]::Max($parsed.Build, 0), 0) }
$normalized = $parsed.ToString()

$out = Join-Path $repo "dist\win-x64-$normalized"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

Push-Location $repo
try {
    if ($FrameworkDependent) {
        dotnet publish src/WwfLauncher -c Release -p:Version=$normalized -o $out
    } else {
        dotnet publish src/WwfLauncher -c Release -r win-x64 --self-contained true -p:Version=$normalized -o $out
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }
} finally {
    Pop-Location
}

$destination = Join-Path $UpdateRoot $normalized
if (Test-Path $destination) { Remove-Item $destination -Recurse -Force }
New-Item -ItemType Directory -Force $destination | Out-Null
Copy-Item (Join-Path $out '*') $destination -Recurse -Force
Copy-Item (Join-Path $PSScriptRoot 'uninstall-launcher.ps1') $destination -Force

$files = @(Get-ChildItem $destination -Recurse -File | ForEach-Object {
    [ordered]@{
        path = $_.FullName.Substring($destination.Length + 1).Replace('\', '/')
        size = $_.Length
        sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
if ($files.Count -eq 0) { throw "нечего публиковать: $destination" }

$manifest = [ordered]@{
    product = 'WWF-WrestleMania launcher'
    version = $normalized
    createdUtc = (Get-Date).ToUniversalTime().ToString('o')
    files = $files
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $destination 'launcher-update.json') -Encoding UTF8

Write-Host "обновление лаунчера опубликовано: $destination"
Write-Host "  версия:    $normalized"
Write-Host "  файлов:    $($files.Count)"
Write-Host "  обновлять: WWF_LAUNCHER_UPDATE_SOURCE=$UpdateRoot"
