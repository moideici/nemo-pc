<#
  Installe (ou met à jour) Nemo PC depuis le DERNIER BUILD GITHUB réussi (workflow « Nemo PC », branche par défaut) dans
  un dossier STABLE (le démarrage automatique de Windows pointe vers l'exécutable) puis le lance. L'app n'est plus
  compilée sur la machine (décision du 12/10/2026, même règle que les APK) : pousse ton code, attends le build, installe.

  Usage :  powershell -ExecutionPolicy Bypass -File scripts\install.ps1
  Options: -Run <id>               un build précis (gh run list -R moideici/nemo-pc) au lieu du dernier réussi
           -InstallDir <dossier>   (défaut : %LOCALAPPDATA%\Programs\NemoPc)
           -NoStart                ne lance pas l'application après l'installation
           -Silent                 mise à jour sans fenêtre ni question (c'est ce que lance le bouton « Mettre à jour » de l'app) : le résultat est écrit
                                   dans %LOCALAPPDATA%\NemoPc\update-result.json et l'app l'annonce à son prochain démarrage
  Sécurité : l'ancienne version est gardée dans <dossier d'installation>.previous ; si la nouvelle ne démarre pas dans les 25 secondes (ou si la copie
  échoue), l'ancienne est remise en place et relancée.
  Prérequis : gh (GitHub CLI) connecté (dépôt privé), runtime .NET 9 Desktop.
#>
param(
    [string]$Run,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\NemoPc'),
    [switch]$NoStart,
    [switch]$Silent
)
$ErrorActionPreference = 'Stop'
$resultFile = Join-Path $env:LOCALAPPDATA 'NemoPc\update-result.json'
function Write-UpdateResult([bool]$ok, [string]$message, [string]$version) {
    try {
        New-Item -ItemType Directory -Force (Split-Path $resultFile) | Out-Null
        @{ ok = $ok; message = $message; version = $version; at = (Get-Date).ToString('o') } | ConvertTo-Json | Set-Content -Path $resultFile -Encoding UTF8
    } catch { }
}
$installedVersion = ''
$restored = $false
$repo = 'moideici/nemo-pc'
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
if (Test-Path $versionFile) { $installedVersion = (Get-Content $versionFile -Raw).Trim(); Write-Host ("Version : " + $installedVersion) }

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
$previous = "$InstallDir.previous"
$hadPrevious = Test-Path (Join-Path $InstallDir 'NemoPc.exe')
if ($hadPrevious) {
    # l'ancienne version est gardée pour le retour en arrière (une seule : la précédente)
    if (Test-Path $previous) { Remove-Item $previous -Recurse -Force }
    Copy-Item $InstallDir $previous -Recurse -Force
}
function Restore-Previous([string]$why) {
    if (-not $hadPrevious) { return $false }
    Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or $_.Path -like "$InstallDir*" } | ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction Stop } catch { } }
    Start-Sleep -Seconds 1
    Copy-Item (Join-Path $previous '*') $InstallDir -Recurse -Force
    Write-UpdateResult $false "La nouvelle version n'a pas démarré ($why) : l'ancienne a été remise en place." $installedVersion
    Write-Host "Retour à la version précédente ($why)."
    return $true
}
New-Item -ItemType Directory -Force $InstallDir | Out-Null
try {
    Copy-Item (Join-Path $download '*') $InstallDir -Recurse -Force
} catch {
    if (Restore-Previous "copie impossible : $($_.Exception.Message)") { $restored = $true } else { throw }
}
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
if (Get-ScheduledTask -TaskName NemoPcHostsHelper -ErrorAction SilentlyContinue) {
    & schtasks.exe /Run /TN NemoPcHostsHelper | Out-Null
    Write-Host 'Surveillant du blocage de sites relancé.'
}

if (-not $NoStart) {
    # Par la tâche de démarrage quand elle existe : l'app tourne alors dans le contexte Windows normal, même si ce script
    # est lancé depuis une application « packagée » (Claude Desktop, par exemple) qui voit une copie privée de
    # %LOCALAPPDATA% — une instance lancée directement de là utiliserait une autre configuration et un autre journal.
    if (Get-ScheduledTask -TaskName NemoPc -ErrorAction SilentlyContinue) { & schtasks.exe /Run /TN NemoPc | Out-Null }
    else { Start-Process -FilePath "$InstallDir\NemoPc.exe" }
    Write-Host "Lancé. Au premier démarrage, l'app demande l'adresse du serveur et ton jeton, puis active le démarrage avec Windows."

    # ---- 4. Vérifier que la nouvelle version démarre (sinon : retour à la précédente) ----
    # Elle doit encore tourner 25 s après le lancement (un plantage au démarrage est le cas typique d'un mauvais build). Pas de version précédente (première
    # installation) : rien à restaurer, on garde ce qui est installé.
    if ($hadPrevious -and -not $restored) {
        $alive = $false
        $deadline = (Get-Date).AddSeconds(25)
        Start-Sleep -Seconds 8
        while ((Get-Date) -lt $deadline) {
            $alive = [bool](Get-Process -Name NemoPc -ErrorAction SilentlyContinue)
            if (-not $alive) { break }
            Start-Sleep -Seconds 1
        }
        if (-not $alive) {
            if (Restore-Previous 'arrêt dans les 25 secondes') {
                $restored = $true
                if (Get-ScheduledTask -TaskName NemoPc -ErrorAction SilentlyContinue) { & schtasks.exe /Run /TN NemoPc | Out-Null } else { Start-Process -FilePath "$InstallDir\NemoPc.exe" }
            }
        }
    }
}
if (-not $restored) { Write-UpdateResult $true "Nemo PC est à jour." $installedVersion }
if ($restored) { exit 3 }
