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

# Le surveillant du blocage de sites (--hosts-watch) tourne EN ADMINISTRATEUR depuis ce même dossier et en verrouille
# les fichiers. On lui demande de s'arrêter par un fichier signal (il le surveille, voir HostsBlocker.RunWatchElevated) :
# pas de fenêtre UAC. Il est relancé à la fin (tâche NemoPcHostsHelper).
$dataDir = Join-Path $env:LOCALAPPDATA 'NemoPc'
if (Test-Path $dataDir) {
    New-Item -ItemType File -Force (Join-Path $dataDir 'hosts-watch.stop') | Out-Null
    Start-Sleep -Seconds 2
}

# Une instance élevée encore là (ancienne version sans fichier signal) n'expose pas son chemin à un PowerShell normal
# ($_.Path vide) et refuse Stop-Process : chemin illisible = on la considère comme la nôtre ; refus d'arrêt = on
# redemande avec élévation (fenêtre UAC), une dernière fois.
$running = Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or $_.Path -like "$InstallDir*" }
if ($running) {
    Write-Host 'Nemo PC tourne déjà : arrêt avant mise à jour...'
    foreach ($p in $running) {
        try {
            Stop-Process -Id $p.Id -Force -ErrorAction Stop
        } catch {
            Write-Host "Nemo PC (PID $($p.Id)) tourne en administrateur : arrêt avec élévation (accepte la fenêtre Windows)..."
            Start-Process -FilePath taskkill.exe -ArgumentList "/PID $($p.Id) /F" -Verb RunAs -Wait -WindowStyle Hidden
        }
    }
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Process -Id $running.Id -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    if (Get-Process -Id $running.Id -ErrorAction SilentlyContinue) { throw "Nemo PC n'a pas pu être arrêté : quitte-le (icône > Quitter) puis relance ce script." }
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

Remove-Item (Join-Path $dataDir 'hosts-watch.stop') -ErrorAction SilentlyContinue
& schtasks.exe /Query /TN NemoPcHostsHelper 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) {
    & schtasks.exe /Run /TN NemoPcHostsHelper | Out-Null
    Write-Host 'Surveillant du blocage de sites relancé.'
}

if (-not $NoStart) {
    Start-Process -FilePath "$InstallDir\NemoPc.exe"
    Write-Host "Lancé. Au premier démarrage, l'app demande l'adresse du serveur et ton jeton, puis active le démarrage avec Windows."
}
