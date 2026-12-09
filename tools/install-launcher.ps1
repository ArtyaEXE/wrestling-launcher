param(
    [string]$Source = (Join-Path $PSScriptRoot '..\dist\win-x64'),
    [string]$Target = (Join-Path $env:LOCALAPPDATA 'WWF\launcher-app'),
    [string]$LogPath = '',
    [string]$StartMenuDir = (Join-Path ([Environment]::GetFolderPath('Programs')) 'WWF WrestleMania'),
    [string]$DesktopDir = ([Environment]::GetFolderPath('Desktop')),
    [switch]$NoShortcuts,
    [switch]$NoRegistry
)

$ErrorActionPreference = 'Stop'

$source = (Resolve-Path $Source).Path
$sourceExe = Join-Path $source 'WwfLauncher.exe'
if (-not (Test-Path $sourceExe)) {
    throw "Нет собранного лаунчера: $sourceExe (сначала dotnet publish)"
}

$Target = [System.IO.Path]::GetFullPath($Target)
$version = (Get-Item $sourceExe).VersionInfo.FileVersion
if (-not $version) { $version = '0.1.0.0' }
if (-not $LogPath) { $LogPath = Join-Path $Target 'install.log' }

function Write-Log([string]$text) {
    $line = "[{0:O}] {1}" -f (Get-Date).ToUniversalTime(), $text
    Write-Host $line
    try {
        $dir = Split-Path $LogPath -Parent
        if ($dir) { New-Item -ItemType Directory -Force $dir | Out-Null }
        Add-Content -Path $LogPath -Value $line
    } catch { }
}

Write-Log "установка лаунчера из $source в $Target"

Get-Process -Name WwfLauncher -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($Target, [StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force

New-Item -ItemType Directory -Force $Target | Out-Null
Copy-Item (Join-Path $source '*') $Target -Recurse -Force
Copy-Item (Join-Path $PSScriptRoot 'uninstall-launcher.ps1') $Target -Force
$targetExe = Join-Path $Target 'WwfLauncher.exe'
if (-not (Test-Path $targetExe)) { throw "Копирование не удалось: $targetExe" }

if (-not $NoShortcuts) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcutTargets = @(
        (Join-Path $StartMenuDir 'WWF Лаунчер.lnk'),
        (Join-Path $DesktopDir 'WWF Лаунчер.lnk')
    )
    foreach ($shortcutPath in $shortcutTargets) {
        New-Item -ItemType Directory -Force (Split-Path $shortcutPath -Parent) | Out-Null
        $link = $shell.CreateShortcut($shortcutPath)
        $link.TargetPath = $targetExe
        $link.WorkingDirectory = $Target
        $link.IconLocation = "$targetExe,0"
        $link.Description = 'WWF WrestleMania - лаунчер'
        $link.Save()
        Write-Log "ярлык: $shortcutPath"
    }
}

if (-not $NoRegistry) {
    try {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WWFLauncher'
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty -Path $key -Name DisplayName -Value 'WWF WrestleMania - лаунчер'
    Set-ItemProperty -Path $key -Name DisplayVersion -Value $version
    Set-ItemProperty -Path $key -Name InstallLocation -Value $Target
    Set-ItemProperty -Path $key -Name DisplayIcon -Value $targetExe
    Set-ItemProperty -Path $key -Name Publisher -Value 'ArtyaEXE'
    Set-ItemProperty -Path $key -Name UninstallString -Value ('powershell -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $Target 'uninstall-launcher.ps1') + '"')
    Set-ItemProperty -Path $key -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty -Path $key -Name NoRepair -Value 1 -Type DWord
    Write-Log 'запись в списке установленных приложений обновлена'
    } catch {
        Write-Log ('список установленных приложений не обновлён: ' + $_.Exception.Message)
    }
}

Write-Log "готово: $targetExe (версия $version)"
