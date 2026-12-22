# Mesure de légèreté de l'app PC (voir docs/perf-windows.md). Reproductible, isolée, environ 3 min 30 (démarrages à froid, puis 2 min de repos).
#   powershell -File scripts/perf.ps1 -Label avant
#   powershell -File scripts/perf.ps1 -Label apres -SkipBuild    (réutilise artifacts/perf-apres)
#
# Isolation : publication Release (comme la CI) avec -p:NemoPerfProbe=true (jamais celui de la CI), lancé avec NEMO_PC_DATA = dossier temporaire,
# faux serveur Nemo local (scripts/perf-fake-server.mjs) et port local de blocage à part. Le fichier hosts, le surveillant,
# le démarrage avec Windows et %LOCALAPPDATA%\NemoPc ne sont jamais touchés ; l'app installée peut tourner à côté.
# Seuls les processus lancés ici sont arrêtés.
param(
    [string]$Label = 'run',
    [int]$IdleSeconds = 120,
    [int]$ColdRuns = 5,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root "artifacts\perf-$Label\bin"
$work = Join-Path ([IO.Path]::GetTempPath()) ("nemo-perf-$Label-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$serverPort = 58801; $idlePort = 58802
$started = New-Object System.Collections.Generic.List[int]
Add-Type -AssemblyName System.Net.Http
Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class PerfWin {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    public static bool HasVisibleWindow(int pid, string title) {
        bool found = false;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == (uint)pid && IsWindowVisible(h)) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); if (sb.ToString() == title) found = true; }
            return !found;
        }, IntPtr.Zero);
        return found;
    }
}
'@

function Get-Tree([int]$rootPid) {
    $all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId, Name
    $ids = New-Object System.Collections.Generic.List[int]; $ids.Add($rootPid)
    for ($i = 0; $i -lt $ids.Count; $i++) { foreach ($c in $all) { if ($c.ParentProcessId -eq $ids[$i] -and -not $ids.Contains([int]$c.ProcessId)) { $ids.Add([int]$c.ProcessId) } } }
    $names = @{}; foreach ($c in $all) { $names[[int]$c.ProcessId] = $c.Name }
    return @{ Ids = $ids; Names = $names }
}

# Un instantané : mémoire privée, processeur cumulé, réveils (changements de contexte des fils) de l'app seule et de ses WebView2.
function Get-Snapshot([int]$appPid) {
    $tree = Get-Tree $appPid
    $wv = @($tree.Ids | Where-Object { $_ -ne $appPid -and $tree.Names[$_] -eq 'msedgewebview2.exe' })
    $snap = @{ At = [DateTime]::UtcNow; WebViewCount = $wv.Count; AppCpu = 0.0; WvCpu = 0.0; AppPrivateMB = 0.0; WvPrivateMB = 0.0; AppSwitches = 0.0; WvSwitches = 0.0 }
    foreach ($id in $tree.Ids) {
        $isApp = ($id -eq $appPid)
        try { $p = [Diagnostics.Process]::GetProcessById($id); $cpu = $p.TotalProcessorTime.TotalSeconds } catch { continue }
        $priv = (Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$id" -ErrorAction SilentlyContinue | Select-Object -First 1).WorkingSetPrivate / 1MB
        $sw = 0.0
        foreach ($t in @(Get-CimInstance Win32_PerfRawData_PerfProc_Thread -Filter "IDProcess=$id" -ErrorAction SilentlyContinue)) { $sw += [double]$t.ContextSwitchesPersec }
        if ($isApp) { $snap.AppCpu += $cpu; $snap.AppPrivateMB += $priv; $snap.AppSwitches += $sw }
        elseif ($tree.Names[$id] -eq 'msedgewebview2.exe') { $snap.WvCpu += $cpu; $snap.WvPrivateMB += $priv; $snap.WvSwitches += $sw }
    }
    return $snap
}

function Start-App([string]$name, [int]$port, [string[]]$appArgs) {
    $dir = Join-Path $work $name
    New-Item -ItemType Directory -Force $dir | Out-Null
    $psi = New-Object Diagnostics.ProcessStartInfo (Join-Path $bin 'NemoPc.exe')
    $psi.Arguments = ($appArgs -join ' ')
    $psi.UseShellExecute = $false
    $psi.WorkingDirectory = $bin
    $psi.EnvironmentVariables['NEMO_PC_DATA'] = $dir
    $psi.EnvironmentVariables['NEMO_PC_URL'] = "http://127.0.0.1:$serverPort"
    $psi.EnvironmentVariables['NEMO_PC_TOKEN'] = "perf-$name"
    $psi.EnvironmentVariables['NEMO_PC_PORT'] = "$port"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    $started.Add($p.Id)
    return @{ Process = $p; Dir = $dir; Clock = $sw; Log = (Join-Path $dir 'nemo-pc.log') }
}

function Stop-Tree([int]$id) { & taskkill /PID $id /T /F 2>&1 | Out-Null }

function Test-LogLine($app, [string]$text) { (Test-Path $app.Log) -and ((Get-Content $app.Log -Raw -ErrorAction SilentlyContinue) -like "*$text*") }

function Measure-Http([string]$url) {
    $http = New-Object System.Net.Http.HttpClient; $http.Timeout = [TimeSpan]::FromSeconds(30)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { $r = $http.GetAsync($url).GetAwaiter().GetResult(); $null = $r.Content.ReadAsStringAsync().GetAwaiter().GetResult(); $code = [int]$r.StatusCode } catch { $code = -1 }
    $http.Dispose()
    return @{ Ms = [math]::Round($sw.Elapsed.TotalMilliseconds); Code = $code }
}

function Get-Median($values) { $s = @($values | Sort-Object); if ($s.Count -eq 0) { return $null }; return $s[[int][math]::Floor(($s.Count - 1) / 2)] }

$server = $null
try {
    New-Item -ItemType Directory -Force $work | Out-Null
    if (-not $SkipBuild) {
        Write-Host "Build Release (sonde de mesure) -> $bin"
        # Même commande de publication que la CI (pc-build.yml), plus la sonde de mesure.
        & dotnet publish (Join-Path $root 'src\NemoPc\NemoPc.csproj') -c Release -r win-x64 --self-contained false -p:NemoPerfProbe=true -o $bin --nologo -v q | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'build en échec' }
    }
    if (-not (Test-Path (Join-Path $bin 'NemoPc.exe'))) { throw "NemoPc.exe introuvable dans $bin" }

    $counter = Join-Path $work 'requests.json'
    $server = Start-Process node -ArgumentList @((Join-Path $PSScriptRoot 'perf-fake-server.mjs'), $serverPort, $counter) -PassThru -WindowStyle Hidden
    $started.Add($server.Id)
    $serverClock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Milliseconds 700

    # --- démarrages à froid, l'un après l'autre (rien d'autre de lancé par ce script pendant la mesure) ---
    $cold = @()
    for ($i = 1; $i -le $ColdRuns; $i++) {
        $app = Start-App "cold$i" (58810 + $i) @()
        $logMs = $null; $homeMs = $null
        while ($app.Clock.Elapsed.TotalSeconds -lt 40 -and ($null -eq $logMs -or $null -eq $homeMs)) {
            if ($null -eq $logMs -and (Test-LogLine $app 'Démarré (')) { $logMs = [math]::Round($app.Clock.Elapsed.TotalMilliseconds) }
            if ($null -eq $homeMs -and [PerfWin]::HasVisibleWindow($app.Process.Id, 'Nemo')) { $homeMs = [math]::Round($app.Clock.Elapsed.TotalMilliseconds) }
            Start-Sleep -Milliseconds 40
        }
        $cold += [pscustomobject]@{ StartedMs = $logMs; HomeMs = $homeMs }
        Stop-Tree $app.Process.Id
        Start-Sleep -Milliseconds 500
    }

    # --- instance au repos (lancée comme au démarrage de Windows : --tray) ---
    $idle = Start-App 'idle' $idlePort @('--tray')
    while (-not (Test-LogLine $idle 'Démarré (') -and $idle.Clock.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 100 }
    $trayReadyMs = [math]::Round($idle.Clock.Elapsed.TotalMilliseconds)
    $t0 = [Diagnostics.Stopwatch]::StartNew()   # le « repos » se compte depuis ici
    $snap0 = Get-Snapshot $idle.Process.Id
    $logSize0 = (Get-Item $idle.Log).Length
    $serverT0 = $serverClock.Elapsed.TotalMilliseconds

    # --- repos : instantané à 60 s, sondes du serveur local, instantané à $IdleSeconds ---
    function Wait-Until([double]$s) { while ($t0.Elapsed.TotalSeconds -lt $s) { Start-Sleep -Milliseconds 200 } }
    Wait-Until 30
    $firstPing = Measure-Http "http://127.0.0.1:$idlePort/ping"
    $firstBlocklist = Measure-Http "http://127.0.0.1:$idlePort/blocklist"
    $blocklist = @(1..5 | ForEach-Object { (Measure-Http "http://127.0.0.1:$idlePort/blocklist").Ms })
    Wait-Until ([math]::Min(60, $IdleSeconds - 30))
    $snapMid = Get-Snapshot $idle.Process.Id
    $logSizeMid = (Get-Item $idle.Log).Length
    $serverMid = $serverClock.Elapsed.TotalMilliseconds
    Wait-Until $IdleSeconds
    $snap1 = Get-Snapshot $idle.Process.Id
    $logSize1 = (Get-Item $idle.Log).Length
    $serverEnd = $serverClock.Elapsed.TotalMilliseconds
    $logLines = @(Get-Content $idle.Log).Count
    Start-Sleep -Milliseconds 1200  # le faux serveur écrit ses compteurs chaque seconde
    $req = Get-Content $counter -Raw | ConvertFrom-Json
    $mine = $req.'perf-idle'
    $reqPerMin = @{}
    if ($mine) { foreach ($prop in $mine.PSObject.Properties) { $n = @($prop.Value | Where-Object { $_ -ge $serverMid -and $_ -le $serverEnd }).Count; $reqPerMin[$prop.Name] = [math]::Round($n * 60000.0 / ($serverEnd - $serverMid), 1) } }

    $steadyS = ($snap1.At - $snapMid.At).TotalSeconds
    $wholeS = ($snap1.At - $snap0.At).TotalSeconds
    $result = [ordered]@{
        label = $Label
        date = (Get-Date).ToString('s')
        idleSeconds = [math]::Round($wholeS)
        coldStartHomeMs = @($cold | ForEach-Object { $_.HomeMs })
        coldStartHomeMedianMs = Get-Median ($cold | ForEach-Object { $_.HomeMs })
        coldStartHomeMinMs = ($cold | ForEach-Object { $_.HomeMs } | Measure-Object -Minimum).Minimum
        coldStartRunnerMedianMs = Get-Median ($cold | ForEach-Object { $_.StartedMs })
        trayReadyMs = $trayReadyMs
        privateMB_app = [math]::Round($snap1.AppPrivateMB)
        privateMB_webview2 = [math]::Round($snap1.WvPrivateMB)
        privateMB_total = [math]::Round($snap1.AppPrivateMB + $snap1.WvPrivateMB)
        webview2Processes = $snap1.WebViewCount
        cpuPercentWhole_app = [math]::Round(100 * ($snap1.AppCpu - $snap0.AppCpu) / $wholeS, 2)
        cpuPercentWhole_webview2 = [math]::Round(100 * ($snap1.WvCpu - $snap0.WvCpu) / $wholeS, 2)
        cpuPercentSteady_app = [math]::Round(100 * ($snap1.AppCpu - $snapMid.AppCpu) / $steadyS, 2)
        cpuPercentSteady_webview2 = [math]::Round(100 * ($snap1.WvCpu - $snapMid.WvCpu) / $steadyS, 2)
        wakeupsPerMin_app = [math]::Round(($snap1.AppSwitches - $snapMid.AppSwitches) * 60 / $steadyS)
        wakeupsPerMin_webview2 = [math]::Round(($snap1.WvSwitches - $snapMid.WvSwitches) * 60 / $steadyS)
        logBytesPerHourSteady = [math]::Round(($logSize1 - $logSizeMid) * 3600 / $steadyS)
        logBytesAtStartup = $logSize0
        logLinesTotal = $logLines
        serverRequestsPerMin = $reqPerMin
        pingFirstMs = $firstPing.Ms
        blocklistFirstMs = $firstBlocklist.Ms
        blocklistMedianMs = Get-Median $blocklist
    }
    $outFile = Join-Path $root "artifacts\perf-$Label.json"
    $result | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $outFile
    $result | ConvertTo-Json -Depth 4
    Write-Host "Résultat : $outFile"
}
finally {
    foreach ($id in $started) { try { Stop-Tree $id } catch { } }
    Start-Sleep -Milliseconds 500
    if ($work -and (Test-Path $work) -and $work.StartsWith([IO.Path]::GetTempPath())) { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
}
