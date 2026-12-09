param(
    [string]$Target = (Join-Path $env:LOCALAPPDATA 'WWF\launcher-app'),
    [string]$StartMenuDir = (Join-Path ([Environment]::GetFolderPath('Programs')) 'WWF WrestleMania'),
    [string]$DesktopDir = ([Environment]::GetFolderPath('Desktop')),
    [switch]$NoShortcuts,
    [switch]$NoRegistry,
    [switch]$PurgeGameData
)

$ErrorActionPreference = 'Stop'
$Target = [System.IO.Path]::GetFullPath($Target)

Get-Process -Name WwfLauncher -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($Target, [StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force

if (-not $NoShortcuts) {
    $shortcuts = @(
        (Join-Path $StartMenuDir 'WWF Лаунчер.lnk'),
        (Join-Path $DesktopDir 'WWF Лаунчер.lnk')
    )
    foreach ($shortcutPath in $shortcuts) {
        if (Test-Path $shortcutPath) { Remove-Item $shortcutPath -Force }
    }
}

if (-not $NoRegistry) {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WWFLauncher'
    if (Test-Path $key) { Remove-Item $key -Recurse -Force }
}

if ($PurgeGameData) {
    $data = Join-Path $env:LOCALAPPDATA 'WWF'
    if (Test-Path $data) { Remove-Item $data -Recurse -Force }
}

if (Test-Path $Target) {
    try {
        Remove-Item $Target -Recurse -Force
    } catch {
        $script = "Start-Sleep -Seconds 1; Remove-Item -LiteralPath '$Target' -Recurse -Force -ErrorAction SilentlyContinue"
        Start-Process powershell -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-Command', $script | Out-Null
    }
}

Write-Host "лаунчер удалён: $Target"
