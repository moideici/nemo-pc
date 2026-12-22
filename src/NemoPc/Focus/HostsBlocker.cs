using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NemoPc.Core.Security;

namespace NemoPc.Focus;

/// <summary>
/// Mode exclusion (« maison ») : bloque des domaines par le fichier hosts, qui demande les droits administrateur. L'app,
/// elle, tourne SANS élévation (voir app.manifest) et n'écrit plus rien elle-même : elle envoie la liste voulue au
/// surveillant <c>NemoPcHostsHelper.exe</c> par un tube nommé local (<see cref="HostsHelperProtocol"/>).
///
/// Le surveillant (projet src/NemoPc.HostsHelper) vit dans <c>%ProgramFiles%\NemoPc\HostsHelper</c>, que seuls les
/// administrateurs peuvent modifier, et tourne sous le compte SYSTEM (tâche planifiée <c>NemoPcHostsHelper</c>). Il revalide
/// chaque domaine, n'accepte de demande que du compte de l'élève et de cet exécutable, et ne s'arrête pas sur demande de
/// l'élève. Avant le 15/11/2026, c'était NemoPc.exe lui-même, lancé en administrateur depuis le dossier de l'élève (faille
/// d'élévation de privilèges) ; <see cref="MigrateLegacyIfNeeded"/> remplace cette ancienne tâche.
///
/// Une fenêtre UAC au plus : à l'installation du surveillant (premier besoin de blocage, ou migration), jamais à chaque
/// blocage. Refusée, l'app ne redemande plus jusqu'à son prochain lancement.
/// </summary>
internal static class HostsBlocker
{
    private enum SendResult { Ok, Refused, NotRunning, Impostor }

    /// <summary>null = rien tenté, false = installation refusée ou impossible pendant ce lancement (pas d'UAC en boucle).</summary>
    private static bool? _installAllowed;
    private static readonly object InstallGate = new();

    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    /// <summary>Demande d'appliquer EXACTEMENT cette liste (vide = tout débloquer). À lancer depuis une tâche de fond, jamais sur
    /// le fil d'interface (une invite UAC peut apparaître la première fois). Vrai seulement si le surveillant a CONFIRMÉ.</summary>
    public static bool RequestApply(IReadOnlyList<string> domains)
    {
        if (BuildFlags.PerfProbe) return true; // instance de mesure : jamais le vrai surveillant ni le vrai fichier hosts
        try
        {
            var (accepted, rejected) = HostsDomains.Sanitize(domains);
            if (rejected.Count > 0) Log.Warn($"Blocage de sites : {rejected.Count} domaine(s) ignoré(s) (format invalide) : {string.Join(", ", rejected)}");
            var request = HostsHelperProtocol.ApplyRequest(accepted);
            var result = Send(request, out var message);
            // Rien à bloquer et pas de surveillant : rien à faire si le fichier hosts (lisible par tous) n'a pas de bloc Nemo —
            // pas de fenêtre UAC pour rien.
            if (result == SendResult.NotRunning && accepted.Count == 0 && !HostsHasNemoBlock()) return true;
            if (result == SendResult.NotRunning && EnsureHelperInstalled("premier besoin de blocage"))
            {
                result = Send(request, out message);
                // Installé « avec succès » mais toujours injoignable : sans cette garde, l'app relançait l'installation (et une fenêtre UAC)
                // à chaque synchro, toutes les 10 s (constaté le 18/11/2026). Une seule tentative par lancement de l'app.
                if (result != SendResult.Ok && result != SendResult.Refused)
                {
                    Log.Warn("Surveillant installé mais injoignable : pas de nouvelle installation avant le prochain lancement de l'app.");
                    _installAllowed = false;
                }
            }
            if (result == SendResult.Refused) Log.Warn("Blocage de sites refusé par le surveillant : " + message);
            return result == SendResult.Ok;
        }
        catch (Exception ex)
        {
            Log.Warn("Mode exclusion : blocage des sites impossible : " + ex.Message);
            return false;
        }
    }

    /// <summary>Au démarrage : une ancienne tâche <c>NemoPcHostsHelper</c> qui lance un programme hors du dossier protégé
    /// (NemoPc.exe du dossier de l'élève, avec élévation) est remplacée par la nouvelle installation (une fenêtre UAC).
    /// Les fichiers d'échange de l'ancien mécanisme sont effacés.</summary>
    public static void MigrateLegacyIfNeeded()
    {
        if (BuildFlags.PerfProbe) return;
        try
        {
            foreach (var name in new[] { "hosts-domains.json", "hosts-domains.json.tmp", "hosts-watch.stop" })
                try { File.Delete(Path.Combine(AppPaths.DataDir, name)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            var command = LegacyTaskCommand();
            if (command is null || HelperLocation.IsProtectedHelperExe(command, ProgramFiles)) return;
            Log.Warn($"Ancienne tâche de blocage trouvée ({command}) : elle lance un programme d'un dossier modifiable avec des droits administrateur. Remplacement.");
            EnsureHelperInstalled("migration de l'ancienne tâche");
        }
        catch (Exception ex)
        {
            Log.Warn("Vérification de l'ancienne tâche de blocage impossible : " + ex.Message);
        }
    }

    /// <summary>La commande de la tâche NemoPcHostsHelper si elle est lisible par l'élève (c'est le cas de l'ancienne, créée à
    /// son nom ; la nouvelle, sous SYSTEM, ne l'est en général pas), sinon null.</summary>
    private static string? LegacyTaskCommand()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), $"/Query /TN \"{HelperLocation.TaskName}\" /XML")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        });
        if (process is null) return null;
        var xml = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) return null;
        var match = System.Text.RegularExpressions.Regex.Match(xml, "<Command>(.*?)</Command>", System.Text.RegularExpressions.RegexOptions.Singleline);
        return match.Success ? System.Net.WebUtility.HtmlDecode(match.Groups[1].Value.Trim().Trim('"')) : null;
    }

    private static bool HostsHasNemoBlock()
    {
        try
        {
            var hosts = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
            return File.Exists(hosts) && HostsFile.HasNemoBlock(File.ReadLines(hosts));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // illisible : dans le doute, on passe par le surveillant
        }
    }

    private static SendResult Send(string requestJson, out string? message)
    {
        message = null;
        using var pipe = new NamedPipeClientStream(".", HostsHelperProtocol.PipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
        try
        {
            pipe.Connect(2000);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return SendResult.NotRunning;
        }

        // Le tube porte le bon nom, mais est-ce bien le surveillant protégé ? (un programme de l'élève pourrait l'avoir créé
        // avant lui pour « avaler » les demandes) : on ne parle qu'au processus lancé depuis le dossier protégé.
        // Le chemin du serveur est illisible pour un compte normal (le surveillant est SYSTEM) : on contrôle alors le PROPRIÉTAIRE du tube.
        var serverExe = ServerImagePath(pipe.SafePipeHandle);
        var ownerSid = serverExe is null ? PipeOwnerSid(pipe) : null;
        if (!HelperLocation.IsTrustedPipeServer(serverExe, ownerSid, ProgramFiles))
        {
            Log.Warn($"Tube du blocage de sites tenu par un autre programme (exe {serverExe ?? "illisible"}, propriétaire {ownerSid ?? "inconnu"}) : demande non envoyée.");
            return SendResult.Impostor;
        }

        var request = Encoding.UTF8.GetBytes(requestJson + "\n");
        pipe.Write(request);
        pipe.Flush();
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        var readTask = reader.ReadLineAsync();
        if (!readTask.Wait(TimeSpan.FromSeconds(10))) return SendResult.NotRunning;
        var response = HostsHelperProtocol.ParseResponse(readTask.Result);
        message = response?.Message;
        if (response?.Ok == true)
        {
            if (response.Message != "pong") Log.Info($"Blocage de sites appliqué : {response.Applied} domaine(s).");
            return SendResult.Ok;
        }
        return SendResult.Refused;
    }

    /// <summary>Installe (ou répare) le surveillant protégé avec UNE invite UAC, depuis les fichiers livrés avec l'app
    /// (contrôlés contre le manifeste de la CI par le surveillant lui-même avant toute copie). Une seule tentative par
    /// lancement de l'app si elle est refusée.</summary>
    private static bool EnsureHelperInstalled(string reason)
    {
        lock (InstallGate)
        {
            if (_installAllowed == false) return false;
            if (Send(HostsHelperProtocol.PingRequest(), out _) == SendResult.Ok) return true; // installé entre-temps (autre appel)
            var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            var installer = Path.Combine(baseDir, HelperLocation.ArtifactFolder, HelperLocation.ExeName);
            var uiExe = Environment.ProcessPath;
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (!File.Exists(installer) || uiExe is null || sid is null)
            {
                Log.Warn("Surveillant du blocage de sites absent de ce build (" + installer + ") : blocage impossible.");
                _installAllowed = false;
                return false;
            }
            // Revue sécurité tour 3 (M4) : les fichiers du surveillant doivent être ceux du build (empreinte gravée dans NemoPc.exe par la CI),
            // sinon pas d'invite UAC — un surveillant remplacé dans ce dossier modifiable ne sera pas lancé en administrateur par Nemo.
            string digest;
            try
            {
                digest = HelperDigest.Compute(HelperDigest.ReadFolder(Path.Combine(baseDir, HelperLocation.ArtifactFolder)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Fichiers du surveillant illisibles : pas d'invite UAC. " + ex.Message);
                _installAllowed = false;
                return false;
            }
            var (allowed, why) = HelperDigest.Decide(BuildInfo.HelperDigest, digest, releaseBuild: !BuildFlags.DevToolsAllowed);
            if (!allowed)
            {
                Log.Warn("Surveillant du blocage de sites NON lancé avec élévation : " + why + ". Réinstalle Nemo PC depuis la source officielle (README).");
                _installAllowed = false;
                return false;
            }
            try
            {
                Log.Info($"Installation du surveillant du blocage de sites ({reason}, {why}) : fenêtre UAC.");
                using var process = Process.Start(new ProcessStartInfo(installer, $"--install --source \"{baseDir}\" --ui-exe \"{uiExe}\" --user-sid {sid} --expect-digest {digest}")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                process?.WaitForExit();
                var ok = process?.ExitCode == 0;
                if (ok) Log.Info("Surveillant du blocage de sites installé (dossier protégé, compte SYSTEM).");
                else Log.Warn($"Installation du surveillant en échec (code {process?.ExitCode}) : voir %ProgramFiles%\\NemoPc\\logs.");
                _installAllowed = ok ? null : false;
                return ok;
            }
            catch (Win32Exception ex)
            {
                // UAC refusée ou compte non administrateur.
                Log.Warn("Élévation pour le blocage de sites refusée ou impossible : " + ex.Message);
                _installAllowed = false;
                return false;
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder buffer, ref uint size);

    /// <summary>SID du propriétaire du tube (SYSTEM pour le vrai surveillant), ou null s'il n'est pas lisible.</summary>
    private static string? PipeOwnerSid(NamedPipeClientStream pipe)
    {
        try
        {
            return pipe.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or System.Security.SecurityException)
        {
            Log.Warn("Propriétaire du tube illisible : " + ex.Message);
            return null;
        }
    }

    private static string? ServerImagePath(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out var pid)) return null;
        using var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process.IsInvalid) return null;
        var buffer = new StringBuilder(32768);
        var size = (uint)buffer.Capacity;
        return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : null;
    }
}
