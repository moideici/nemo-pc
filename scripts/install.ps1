<#
  Installe (ou met à jour) Nemo PC depuis le DERNIER BUILD GITHUB réussi (workflow « Nemo PC », branche par défaut) dans
  un dossier STABLE (le démarrage automatique de Windows pointe vers l'exécutable) puis le lance. L'app n'est plus
  compilée sur la machine (décision du 12/10/2026, même règle que les APK) : pousse ton code, attends le build, installe.

  Usage :  powershell -ExecutionPolicy Bypass -File scripts\install.ps1
  Options: -Run <id>               un build précis (gh run list -R moidefr/nemo-pc) au lieu du dernier réussi
           -InstallDir <dossier>   (défaut : %LOCALAPPDATA%\Programs\NemoPc)
           -NoStart                ne lance pas l'application après l'installation
  Prérequis : gh (GitHub CLI) connecté (dépôt privé), runtime .NET 9 Desktop.
#>
param(
    [string]$Run,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\NemoPc'),
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'
$repo = 'moidefr/nemo-pc'
$workflow = 'Nemo PC'

# ---- 1. Télécharger AVANT de toucher à l'app en place : un échec ne laisse jamais le PC sans surveillance ----
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "gh (GitHub CLI) introuvable : winget install GitHub.cli, puis 'gh auth login'." }
& gh auth status 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "gh n'est pas connecté : lance 'gh auth login' (le dépôt nemo-pc est privé)." }
if (-not $Run) {
    $branch = (& gh repo view $repo --json defaultBranchRef --jq '.defaultBranchRef.name' | Out-String).Trim()
    $last = (& gh run list -R $repo --workflow $workflow --branch $branch --status success -L 1 --json databaseId,headSha,createdAt | Out-String | ConvertFrom-Json) | Select-Object -First 1
    if (-not $last) { throw "Aucun build réussi de '$workflow' sur $branch (https://github.com/$repo/actions)." }
    $Run = "$($last.databaseId)"
    Write-Host "Dernier build réussi : $Run (commit $($last.headSha.Substring(0,7)), $($last.createdAt))."
}
$download = Join-Path ([IO.Path]::GetTempPath()) "nemo-pc-$Run"
if (Test-Path $download) { Remove-Item $download -Recurse -Force }
& gh run download $Run -R $repo -n nemo-pc-win-x64 -D $download
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $download 'NemoPc.exe'))) { throw "Téléchargement du build $Run impossible (artefact expiré ?)." }
$versionFile = Join-Path $download 'version.txt'
if (Test-Path $versionFile) { Write-Host ("Version : " + (Get-Content $versionFile -Raw).Trim()) }

# ---- 2. Arrêter ce qui tourne depuis le dossier d'installation ----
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

# ---- 3. Copier, raccourci, relancer ----
New-Item -ItemType Directory -Force $InstallDir | Out-Null
Copy-Item (Join-Path $download '*') $InstallDir -Recurse -Force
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
    # Par la tâche de démarrage quand elle existe : l'app tourne alors dans le contexte Windows normal, même si ce script
    # est lancé depuis une application « packagée » (Claude Desktop, par exemple) qui voit une copie privée de
    # %LOCALAPPDATA% — une instance lancée directement de là utiliserait une autre configuration et un autre journal.
    & schtasks.exe /Query /TN NemoPc 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { & schtasks.exe /Run /TN NemoPc | Out-Null }
    else { Start-Process -FilePath "$InstallDir\NemoPc.exe" }
    Write-Host "Lancé. Au premier démarrage, l'app demande l'adresse du serveur et ton jeton, puis active le démarrage avec Windows."
}
