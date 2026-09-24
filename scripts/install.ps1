<#
  Installe Nemo PC : compile en Release dans un dossier STABLE (le démarrage automatique de Windows pointe vers
  l'exécutable, il ne doit donc pas être dans un dossier de compilation) puis le lance.

  Usage :  powershell -ExecutionPolicy Bypass -File scripts\install.ps1
  Options: -InstallDir <dossier>   (défaut : %LOCALAPPDATA%\Programs\NemoPc)
           -NoStart                 ne lance pas l'application après l'installation
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\NemoPc'),
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$running = Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir*" }
if ($running) {
    Write-Host 'Nemo PC tourne déjà : arrêt avant mise à jour...'
    $running | Stop-Process -Force
    Start-Sleep -Seconds 1
}

Write-Host "Compilation vers $InstallDir ..."
dotnet publish "$root\src\NemoPc\NemoPc.csproj" -c Release -r win-x64 --self-contained false -o $InstallDir | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'La compilation a échoué.' }

Write-Host "Installé : $InstallDir\NemoPc.exe"

$startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$shortcutPath = Join-Path $startMenuDir 'Nemo PC.lnk'
$wshell = New-Object -ComObject WScript.Shell
$shortcut = $wshell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = "$InstallDir\NemoPc.exe"
$shortcut.WorkingDirectory = $InstallDir
$shortcut.IconLocation = "$InstallDir\NemoPc.exe,0"
$shortcut.Description = 'Nemo - révision espacée'
$shortcut.Save()
Write-Host "Raccourci menu Démarrer : $shortcutPath"

if (-not $NoStart) {
    Start-Process -FilePath "$InstallDir\NemoPc.exe"
    Write-Host "Lancé. Au premier démarrage, l'app demande l'adresse du serveur et ton jeton, puis active le démarrage avec Windows."
}
