# Adds or removes a shortcut to MonitorSwitchTray.exe in your own Startup folder
# (shell:startup), so the tray app starts when you log in. Nothing system-wide.
#
#   powershell -NoProfile -File tray\startup.ps1            # add
#   powershell -NoProfile -File tray\startup.ps1 -Remove    # remove

param([switch]$Remove)
$ErrorActionPreference = 'Stop'

$link = Join-Path ([Environment]::GetFolderPath('Startup')) 'monitor-switch tray.lnk'
if ($Remove) {
  if (Test-Path $link) { Remove-Item $link; Write-Host "removed $link" } else { Write-Host "no shortcut at $link" }
  return
}

$exe = Join-Path $PSScriptRoot 'bin\MonitorSwitchTray.exe'
if (-not (Test-Path $exe)) { throw "Build it first: $exe is missing (run tray\build.ps1)" }

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = Split-Path $exe
$shortcut.Description = 'monitor-switch tray: turn the shared monitor on or off in Windows'
$shortcut.Save()
Write-Host "added $link -> $exe"
