# Builds tray\bin\MonitorSwitchTray.exe from Tray.cs and ..\extension\DisplayHost.cs, with the
# C# compiler that ships with Windows' .NET Framework 4. Nothing to install.
#
#   powershell -NoProfile -File tray\build.ps1

$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw "No .NET Framework 4 C# compiler at $csc" }

$here = $PSScriptRoot
$bin = Join-Path $here 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null
$out = Join-Path $bin 'MonitorSwitchTray.exe'

& $csc /nologo /target:winexe /optimize+ "/out:$out" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
  (Join-Path $here 'Tray.cs') (Join-Path $here '..\extension\DisplayHost.cs')
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Host "built $out"
