<#
  Désinstalle Nemo PC et REMET LE SYSTÈME EN ÉTAT : plus aucune ligne Nemo dans le fichier hosts, plus de stratégie « DNS
  sécurisé désactivé » posée par Nemo (Edge, Chrome, Brave, Firefox), plus de tâche planifiée, plus de surveillant dans
  %ProgramFiles%\NemoPc. Une fenêtre UAC (le fichier hosts et les stratégies machine demandent les droits administrateur).

  Usage :  powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1 [-InstallDir <dossier>] [-RemoveData]
           -RemoveData   efface aussi %LOCALAPPDATA%\NemoPc (configuration, jeton chiffré, journal, profils WebView2)
  Sans -RemoveData, tes réglages restent : une réinstallation les retrouve.
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\NemoPc'),
    [switch]$RemoveData,
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'NemoPc'),
    [string]$StartMenu = (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Nemo PC.lnk'),
    [switch]$Elevated
)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    # Les chemins de l'ÉLÈVE sont passés tels quels : la fenêtre UAC peut ouvrir une session administrateur d'un autre compte.
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Elevated -InstallDir `"$InstallDir`" -DataDir `"$DataDir`" -StartMenu `"$StartMenu`""
    if ($RemoveData) { $arguments += ' -RemoveData' }
    # La tâche de démarrage de l'élève est à son nom : on la retire ici, avant l'élévation.
    & schtasks.exe /End /TN NemoPc 2>$null | Out-Null
    & schtasks.exe /Delete /TN NemoPc /F 2>$null | Out-Null
    # La garde du verrou (relance l'app pendant un créneau) d'abord supprimée, sinon elle relancerait l'app arrêtée ici.
    & schtasks.exe /Delete /TN NemoPcGarde /F 2>$null | Out-Null
    Get-Process -Name NemoPc -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\*" } | ForEach-Object { try { Stop-Process -Id $_.Id -Force } catch { } }
    Write-Host 'Désinstallation : accepte la fenêtre Windows (UAC)...'
    $p = Start-Process powershell.exe -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    exit $p.ExitCode
}

Write-Host 'Arrêt et suppression des tâches...'
foreach ($task in 'NemoPcGarde', 'NemoPcHostsHelper', 'NemoPc') {
    & schtasks.exe /End /TN $task 2>$null | Out-Null
    & schtasks.exe /Delete /TN $task /F 2>$null | Out-Null
}
Get-Process -Name NemoPcHostsHelper, NemoPc -ErrorAction SilentlyContinue | ForEach-Object { try { Stop-Process -Id $_.Id -Force } catch { } }
Start-Sleep -Seconds 1

Write-Host 'Nettoyage du fichier hosts...'
$hosts = Join-Path ([Environment]::GetFolderPath('System')) 'drivers\etc\hosts'
if (Test-Path $hosts) {
    $kept = New-Object System.Collections.Generic.List[string]
    $inBlock = $false
    foreach ($line in [IO.File]::ReadAllLines($hosts)) {
        $t = $line.Trim()
        if ($t -eq '# NEMO-FOCUS-START') { $inBlock = $true; continue }
        if ($t -eq '# NEMO-FOCUS-END') { $inBlock = $false; continue }
        if ($inBlock) { continue }
        $kept.Add($line)
    }
    [IO.File]::WriteAllLines($hosts, $kept)
    Remove-Item (Join-Path (Split-Path $hosts) 'hosts.nemo.tmp') -ErrorAction SilentlyContinue
}

Write-Host 'Retrait de la stratégie « DNS sécurisé désactivé »...'
foreach ($key in 'HKLM:\SOFTWARE\Policies\Microsoft\Edge', 'HKLM:\SOFTWARE\Policies\Google\Chrome', 'HKLM:\SOFTWARE\Policies\BraveSoftware\Brave') {
    if ((Get-ItemProperty -Path $key -Name DnsOverHttpsMode -ErrorAction SilentlyContinue).DnsOverHttpsMode -eq 'off') {
        Remove-ItemProperty -Path $key -Name DnsOverHttpsMode -ErrorAction SilentlyContinue
    }
}
$firefox = 'HKLM:\SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS'
if (Test-Path $firefox) {
    Remove-ItemProperty -Path $firefox -Name Enabled, Locked -ErrorAction SilentlyContinue
    $left = Get-Item $firefox
    if ($left.ValueCount -eq 0 -and $left.SubKeyCount -eq 0) { Remove-Item $firefox -ErrorAction SilentlyContinue }
}

Write-Host 'Suppression des fichiers...'
$programRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'NemoPc'
foreach ($dir in $programRoot, $InstallDir, "$InstallDir.previous") {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue }
}
Remove-Item $StartMenu -ErrorAction SilentlyContinue
if ($RemoveData -and (Test-Path $DataDir)) { Remove-Item $DataDir -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host 'Nemo PC est désinstallé : fichier hosts et stratégies navigateur remis en état.'
if ($Elevated) { Start-Sleep -Seconds 3 }
