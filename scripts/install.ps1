<#
  Installe (ou met à jour) Nemo PC depuis le DERNIER BUILD GITHUB réussi (workflow « Nemo PC », branche par défaut) dans
  un dossier STABLE (le démarrage automatique de Windows pointe vers l'exécutable) puis le lance. L'app n'est plus
  compilée sur la machine (décision du 12/10/2026, même règle que les APK) : pousse ton code, attends le build, installe.

  Usage :  powershell -ExecutionPolicy Bypass -File scripts\install.ps1
  Options: -Source <dossier>       installe un paquet DÉJÀ TÉLÉCHARGÉ ET EXTRAIT (sans gh) : c'est ce que lance le bouton « Installer » de l'app,
                                   après avoir téléchargé le zip depuis le serveur Nemo et vérifié sa taille et son SHA-256 (voir SelfUpdater)
           -Run <id>               un build précis (gh run list -R moideici/nemo-pc) au lieu du dernier réussi
           -InstallDir <dossier>   (défaut : %LOCALAPPDATA%\Programs\NemoPc)
           -NoStart                ne lance pas l'application après l'installation
           -Silent                 mise à jour sans fenêtre ni question (c'est ce que lance le bouton « Mettre à jour » de l'app) : le résultat est écrit
                                   dans %LOCALAPPDATA%\NemoPc\update-result.json et l'app l'annonce à son prochain démarrage
  Intégrité : chaque fichier téléchargé est comparé à manifest.json (empreintes SHA-256 calculées par la CI) avant d'installer quoi que ce soit.
  Sécurité : l'ancienne version est gardée dans <dossier d'installation>.previous ; si la NOUVELLE interface (processus NemoPc.exe lancé après
  l'installation) ne tourne plus 25 secondes après le lancement (ou si la copie échoue), l'ancienne est remise en place et relancée.
  Surveillant du blocage de sites : le seul programme élevé, installé dans %ProgramFiles%\NemoPc\HostsHelper (dossier des administrateurs)
  et lancé sous le compte SYSTEM. Une fenêtre UAC n'apparaît que s'il doit être installé, mis à jour ou migré depuis l'ancienne tâche.
  Prérequis : runtime .NET 9 Desktop ; sans -Source, gh (GitHub CLI) connecté (dépôt privé ; jeton en LECTURE SEULE conseillé, voir README).
#>
param(
    [string]$Source,
    [string]$Run,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\NemoPc'),
    [switch]$NoStart,
    [switch]$Silent
)
$ErrorActionPreference = 'Stop'
$resultFile = Join-Path $env:LOCALAPPDATA 'NemoPc\update-result.json'
$notes = New-Object System.Collections.Generic.List[string]
function Write-UpdateResult([bool]$ok, [string]$message, [string]$version) {
    try {
        if ($notes.Count -gt 0) { $message = ($message + ' ' + ($notes -join ' ')).Trim() }
        New-Item -ItemType Directory -Force (Split-Path $resultFile) | Out-Null
        @{ ok = $ok; message = $message; version = $version; at = (Get-Date).ToString('o') } | ConvertTo-Json | Set-Content -Path $resultFile -Encoding UTF8
    } catch { }
}
$installedVersion = ''
$restored = $false
$repo = 'moideici/nemo-pc'
$workflow = 'Nemo PC'
$InstallDir = $InstallDir.TrimEnd('\')
$uiExe = Join-Path $InstallDir 'NemoPc.exe'
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$helperDir = Join-Path $programFiles 'NemoPc\HostsHelper'
$helperExe = Join-Path $helperDir 'NemoPcHostsHelper.exe'

# Compare chaque fichier de $dir à manifest.json : présent, même SHA-256, aucun fichier en plus. Renvoie le manifeste.
function Test-Manifest([string]$dir) {
    $manifestPath = Join-Path $dir 'manifest.json'
    if (-not (Test-Path $manifestPath)) { throw "manifest.json absent de l'artefact : build trop ancien ou incomplet, rien n'est installé." }
    $manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $expected = @{}
    foreach ($p in $manifest.files.PSObject.Properties) { $expected[$p.Name] = "$($p.Value)".ToLowerInvariant() }
    if ($expected.Count -eq 0) { throw 'manifest.json vide : rien n''est installé.' }
    $root = (Resolve-Path $dir).Path.TrimEnd('\')
    foreach ($f in Get-ChildItem $root -Recurse -File -Force) {
        $relative = $f.FullName.Substring($root.Length + 1).Replace('\', '/')
        if ($relative -eq 'manifest.json') { continue }
        if (-not $expected.ContainsKey($relative)) { throw "Fichier inattendu dans l'artefact : $relative. Rien n'est installé." }
        $hash = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $expected[$relative]) { throw "Empreinte SHA-256 différente pour $relative : artefact corrompu ou modifié. Rien n'est installé." }
        $expected.Remove($relative)
    }
    if ($expected.Count -gt 0) { throw "Fichier(s) manquant(s) dans l'artefact : $(@($expected.Keys)[0..4] -join ', '). Rien n'est installé." }
    return $manifest
}

# Un jeton gh qui peut pousser du code ne devrait pas rester sur le PC de l'élève : on le signale (sans bloquer).
function Test-GhTokenScope {
    try {
        $lines = & gh api -i "repos/$repo" 2>$null
        $scopeLine = $lines | Where-Object { $_ -match '^X-Oauth-Scopes:' } | Select-Object -First 1
        if (-not $scopeLine) { return } # jeton fine-grained : pas de portées classiques, c'est ce qu'on conseille
        $scopes = ($scopeLine -replace '^X-Oauth-Scopes:\s*', '').Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ }
        $risky = @($scopes | Where-Object { $_ -in @('repo', 'workflow', 'delete_repo', 'write:packages') -or $_ -like 'admin:*' })
        if ($risky.Count -gt 0) {
            $msg = "Le jeton gh de ce PC a des droits d'écriture ($($risky -join ', ')) : remplace-le par un jeton en lecture seule limité à nemo-pc (README, « Jeton GitHub en lecture seule »)."
            Write-Warning $msg
            $notes.Add($msg)
        }
    } catch { }
}

# État du surveillant protégé : 'current', 'outdated', 'absent' ou 'legacy' (ancienne tâche qui lance un programme d'un dossier
# modifiable avec des droits administrateur, ou ancien surveillant NemoPc.exe élevé encore en cours).
function Get-HelperState($manifest, [string]$download) {
    $xml = & schtasks.exe /Query /TN NemoPcHostsHelper /XML 2>$null
    if ($LASTEXITCODE -eq 0 -and $xml) {
        $command = ([regex]::Match(($xml -join "`n"), '<Command>(.*?)</Command>')).Groups[1].Value.Trim('"')
        if ($command -and $command -ne $helperExe) { return 'legacy' }
    }
    if (Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { -not $_.Path }) { return 'legacy' }
    if (-not (Test-Path $helperExe)) { return 'absent' }
    foreach ($p in $manifest.files.PSObject.Properties) {
        if (-not $p.Name.StartsWith('hosts-helper/')) { continue }
        $installed = Join-Path $helperDir ($p.Name.Substring('hosts-helper/'.Length).Replace('/', '\'))
        if (-not (Test-Path $installed)) { return 'outdated' }
        if ((Get-FileHash $installed -Algorithm SHA256).Hash.ToLowerInvariant() -ne "$($p.Value)".ToLowerInvariant()) { return 'outdated' }
    }
    return 'current'
}

# ---- 1. Télécharger et vérifier AVANT de toucher à l'app en place : un échec ne laisse jamais le PC sans surveillance ----
try {
if ($Source) {
    # Paquet fourni par l'app (téléchargé depuis le serveur Nemo, taille et SHA-256 déjà vérifiés) : pas de gh. Chaque fichier est revérifié ci-dessous.
    $download = (Resolve-Path $Source).Path.TrimEnd([char]92)
    if (-not (Test-Path (Join-Path $download 'NemoPc.exe'))) { throw "Paquet incomplet dans $download : NemoPc.exe absent. Rien n'est installé." }
} else {
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "gh (GitHub CLI) introuvable : winget install GitHub.cli, puis 'gh auth login'." }
& gh auth status 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "gh n'est pas connecté : lance 'gh auth login' (le dépôt nemo-pc est privé)." }
Test-GhTokenScope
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
}
$manifest = Test-Manifest $download
} catch {
    # Mode silencieux (bouton de l'app) : l'échec est annoncé au prochain démarrage, rien n'a été touché.
    if ($Silent) { Write-UpdateResult $false ("Mise à jour annulée, rien n'a été modifié : " + $_.Exception.Message) '' }
    throw
}
Write-Host 'Intégrité vérifiée : chaque fichier correspond au manifeste de la CI.'
$versionFile = Join-Path $download 'version.txt'
if (Test-Path $versionFile) { $installedVersion = (Get-Content $versionFile -Raw).Trim(); Write-Host ("Version : " + $installedVersion) }

# ---- 2. Surveillant du blocage de sites (seule étape élevée, une fenêtre UAC au plus) ----
# Il n'est installé ici que s'il est déjà là (mise à jour) ou s'il faut migrer l'ancienne tâche ; sinon l'app l'installera
# au premier besoin de blocage. L'étape élevée lit les fichiers du surveillant dans le téléchargement, revérifie leurs
# empreintes en mémoire, les copie dans %ProgramFiles%\NemoPc\HostsHelper, arrête l'ancien surveillant (y compris un ancien
# NemoPc.exe élevé) et remplace la tâche NemoPcHostsHelper par une tâche SYSTEM.
$helperState = Get-HelperState $manifest $download
if ($helperState -in @('legacy', 'outdated')) {
    $installer = Join-Path $download 'hosts-helper\NemoPcHostsHelper.exe'
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    # Empreinte de l'ensemble des fichiers du surveillant, vérifiés plus haut contre le manifeste : l'étape élevée la recalcule sur ce qu'elle
    # copie (--expect-digest, revue sécurité tour 3 M4 ; même calcul que NemoPc.Core.Security.HelperDigest).
    $lines = @($manifest.files.PSObject.Properties | Where-Object { $_.Name.StartsWith('hosts-helper/') } | ForEach-Object {
        $_.Name.Substring('hosts-helper/'.Length).ToLowerInvariant() + ':' + "$($_.Value)".ToLowerInvariant() + "`n" })
    $sorted = [string[]]$lines; [Array]::Sort($sorted, [StringComparer]::Ordinal)
    $sha = [Security.Cryptography.SHA256]::Create()
    $helperDigest = (($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($sorted -join ''))) | ForEach-Object { $_.ToString('x2') }) -join '')
    Write-Host ($(if ($helperState -eq 'legacy') { 'Migration du blocage de sites vers le dossier protégé' } else { 'Mise à jour du surveillant du blocage de sites' }) + ' : accepte la fenêtre Windows (UAC)...')
    try {
        $p = Start-Process -FilePath $installer -ArgumentList "--install --source `"$($download.TrimEnd('\'))`" --ui-exe `"$uiExe`" --user-sid $sid --expect-digest $helperDigest" -Verb RunAs -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -eq 0) { Write-Host "Surveillant installé : $helperExe (compte SYSTEM)." }
        else { $msg = "Surveillant du blocage de sites non installé (code $($p.ExitCode), voir $programFiles\NemoPc\logs)."; $notes.Add($msg); Write-Warning $msg }
    } catch {
        $msg = 'Fenêtre UAC refusée : le surveillant du blocage de sites n''a pas été ' + $(if ($helperState -eq 'legacy') { 'migré (l''ancienne tâche reste en place ; l''app redemandera).' } else { 'mis à jour.' })
        $notes.Add($msg)
        Write-Warning $msg
    }
}

# ---- 3. Arrêter l'interface qui tourne depuis le dossier d'installation ----
$dataDir = Join-Path $env:LOCALAPPDATA 'NemoPc'
Remove-Item (Join-Path $dataDir 'hosts-watch.stop') -ErrorAction SilentlyContinue # signal de l'ancien mécanisme, plus utilisé
# La garde du verrou (tâche NemoPcGarde, relance l'app arrêtée pendant un créneau) est suspendue pendant la copie, puis réactivée.
$guard = [bool](Get-ScheduledTask -TaskName NemoPcGarde -ErrorAction SilentlyContinue)
if ($guard) { & schtasks.exe /Change /TN NemoPcGarde /DISABLE 2>$null | Out-Null }

# Une instance élevée encore là (ancien surveillant, migration refusée) n'expose pas son chemin à un PowerShell normal
# ($_.Path vide) et refuse Stop-Process : chemin illisible = on la considère comme la nôtre ; refus d'arrêt = on
# redemande avec élévation (fenêtre UAC), une dernière fois.
$running = Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or $_.Path -like "$InstallDir\*" }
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

# ---- 4. Copier, raccourci, relancer ----
$previous = "$InstallDir.previous"
$hadPrevious = Test-Path $uiExe
if ($hadPrevious) {
    # l'ancienne version est gardée pour le retour en arrière (une seule : la précédente)
    if (Test-Path $previous) { Remove-Item $previous -Recurse -Force }
    Copy-Item $InstallDir $previous -Recurse -Force
}
function Restore-Previous([string]$why) {
    if (-not $hadPrevious) { return $false }
    Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\*" } | ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction Stop } catch { } }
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
Write-Host "Installé : $uiExe"
if ($guard) { & schtasks.exe /Change /TN NemoPcGarde /ENABLE 2>$null | Out-Null }

$startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$shortcutPath = Join-Path $startMenuDir 'Nemo PC.lnk'
$wshell = New-Object -ComObject WScript.Shell
$shortcut = $wshell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $uiExe
$shortcut.WorkingDirectory = $InstallDir
$shortcut.IconLocation = "$uiExe,0"
$shortcut.Description = 'Nemo - révision espacée'
$shortcut.Save()
Write-Host "Raccourci menu Démarrer : $shortcutPath"

function Start-Ui {
    # Par la tâche de démarrage quand elle existe : l'app tourne alors dans le contexte Windows normal, même si ce script
    # est lancé depuis une application « packagée » (Claude Desktop, par exemple) qui voit une copie privée de
    # %LOCALAPPDATA% — une instance lancée directement de là utiliserait une autre configuration et un autre journal.
    if (Get-ScheduledTask -TaskName NemoPc -ErrorAction SilentlyContinue) { & schtasks.exe /Run /TN NemoPc | Out-Null }
    else { Start-Process -FilePath $uiExe }
}

# L'interface lancée APRÈS $since depuis le dossier d'installation (jamais un surveillant : ni NemoPcHostsHelper.exe, ni un
# ancien NemoPc.exe --hosts-watch), et qui tourne depuis au moins $minAge secondes.
function Test-UiAlive([datetime]$since, [int]$minAge) {
    $now = Get-Date
    $ui = Get-CimInstance Win32_Process -Filter "Name = 'NemoPc.exe'" -ErrorAction SilentlyContinue | Where-Object {
        $_.ExecutablePath -and $_.ExecutablePath -ieq $uiExe -and $_.CommandLine -notmatch '--hosts-' -and
        $_.CreationDate -ge $since -and $_.CreationDate -le $now.AddSeconds(-$minAge)
    }
    return [bool]$ui
}

if (-not $NoStart) {
    $launchedAt = (Get-Date).AddSeconds(-1)
    Start-Ui
    Write-Host "Lancé. Au premier démarrage, l'app demande l'adresse du serveur et ton jeton, puis active le démarrage avec Windows."

    # ---- 5. Vérifier que la NOUVELLE interface démarre (sinon : retour à la précédente) ----
    # Elle doit tourner encore 25 s après le lancement (un plantage au démarrage est le cas typique d'un mauvais build). On suit
    # le processus NemoPc.exe lancé après l'installation, pas « un NemoPc quelconque » : avant, le surveillant élevé (même exe)
    # suffisait à faire passer le contrôle et le retour arrière ne se déclenchait jamais. Pas de version précédente
    # (première installation) : rien à restaurer, on garde ce qui est installé.
    if ($hadPrevious -and -not $restored) {
        Start-Sleep -Seconds 25
        if (-not (Test-UiAlive $launchedAt 15)) {
            if (Restore-Previous 'interface arrêtée dans les 25 secondes') {
                $restored = $true
                Start-Ui
            }
        }
    }
}
if (-not $restored) { Write-UpdateResult $true "Nemo PC est à jour." $installedVersion }
if ($restored) { exit 3 }
