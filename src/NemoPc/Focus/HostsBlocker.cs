using System.Diagnostics;
using System.Text.Json;

namespace NemoPc.Focus;

/// <summary>
/// Mode exclusion (« maison ») : bloque des domaines via le fichier hosts
/// (<c>C:\Windows\System32\drivers\etc\hosts</c>), qui demande les droits admin — nemo-pc tourne
/// sans élévation (voir app.manifest). Contournement classique : une tâche planifiée SECONDE
/// (<see cref="TaskName"/>), enregistrée en <c>RunLevel=HighestAvailable</c>, installée par UNE
/// élévation UAC ponctuelle (<see cref="TryCreateElevatedTask"/>) au premier besoin réel ; ensuite,
/// <c>schtasks /run</c> la déclenche sans reprompt (Task Scheduler gère l'élévation lui-même).
///
/// Flux : le process normal écrit la liste de domaines voulue dans <see cref="AppPaths.HostsDomains"/>
/// puis déclenche la tâche ; la tâche relance NemoPc.exe avec <c>--apply-hosts</c> (voir App.xaml.cs),
/// qui tourne alors élevé et appelle <see cref="ApplyElevated"/> — lit ce fichier, réécrit UNIQUEMENT
/// le bloc délimité par des marqueurs dans hosts, jamais le reste.
/// </summary>
internal static class HostsBlocker
{
    private const string TaskName = "NemoPcHostsHelper";
    private const string StartMarker = "# NEMO-FOCUS-START";
    private const string EndMarker = "# NEMO-FOCUS-END";
    private static readonly string HostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    /// <summary>null = jamais tenté cette session, true = tâche disponible, false = élévation refusée/impossible
    /// (compte non admin, UAC annulé…) — ne redemande alors plus jusqu'au prochain lancement de l'app, pour ne
    /// jamais spammer une invite UAC toutes les 15 s.</summary>
    private static bool? _taskAvailable;

    /// <summary>Appelé depuis FocusRunner (process normal, pas élevé) : demande d'appliquer EXACTEMENT cette
    /// liste de domaines (liste vide = tout débloquer). Jamais bloquant pour l'appelant au-delà de l'attente du
    /// process schtasks lui-même — à lancer depuis une tâche de fond (Task.Run), jamais sur le thread UI.</summary>
    public static void RequestApply(IReadOnlyList<string> domains)
    {
        if (_taskAvailable == false) return;
        try
        {
            WriteDomainsFile(domains);
            if (_taskAvailable != true)
            {
                _taskAvailable = TaskExists() || TryCreateElevatedTask();
                if (_taskAvailable != true) return;
            }
            var (exitCode, _) = RunSchtasks($"/Run /TN \"{TaskName}\"");
            if (exitCode != 0) Log.Warn("Mode exclusion : déclenchement du blocage des sites en échec.");
        }
        catch (Exception ex)
        {
            Log.Warn("Mode exclusion : blocage des sites impossible : " + ex.Message);
        }
    }

    private static void WriteDomainsFile(IReadOnlyList<string> domains)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var temp = AppPaths.HostsDomains + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(domains));
        File.Move(temp, AppPaths.HostsDomains, overwrite: true);
    }

    private static bool TaskExists() => RunSchtasks($"/Query /TN \"{TaskName}\"").ExitCode == 0;

    private static bool TryCreateElevatedTask()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
        // /SC ONCE avec une date passee (/SD) : la tache n'a jamais de declenchement naturel, seulement
        // /Run a la demande — mais /RL HIGHEST exige quand meme un type de planification a la creation.
        var args = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --apply-hosts\" /SC ONCE /ST 00:00 /SD 01/01/2020 /RL HIGHEST /F";
        try
        {
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = true, Verb = "runas" });
            process?.WaitForExit();
            var created = process?.ExitCode == 0;
            Log.Info(created
                ? "Tâche élevée 'NemoPcHostsHelper' installée : blocage de sites disponible."
                : "Installation de la tâche élevée 'NemoPcHostsHelper' en échec.");
            return created;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Elevation UAC refusee/annulee, ou compte non administrateur.
            Log.Warn("Élévation pour le blocage de sites refusée ou impossible : " + ex.Message);
            return false;
        }
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("schtasks.exe introuvable.");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    /// <summary>Le seul code qui tourne ÉLEVÉ (invoqué via --apply-hosts par la tâche planifiée) : lit la liste
    /// de domaines voulue, réécrit UNIQUEMENT le bloc délimité par des marqueurs dans le fichier hosts — jamais
    /// une seule autre ligne. Ne lève jamais (appelé depuis App.xaml.cs juste avant un Shutdown immédiat).</summary>
    public static void ApplyElevated()
    {
        try
        {
            var domains = ReadRequestedDomains();
            var lines = File.Exists(HostsPath) ? File.ReadAllLines(HostsPath).ToList() : new List<string>();
            var startIdx = lines.FindIndex(l => l.Trim() == StartMarker);
            var endIdx = lines.FindIndex(l => l.Trim() == EndMarker);
            if (startIdx >= 0 && endIdx > startIdx) lines.RemoveRange(startIdx, endIdx - startIdx + 1);

            if (domains.Count > 0)
            {
                lines.Add(StartMarker);
                foreach (var domain in domains) lines.Add($"127.0.0.1 {domain}");
                lines.Add(EndMarker);
            }

            WriteHostsWithRetry(lines);
            Log.Info($"Fichier hosts mis à jour : {domains.Count} domaine(s) bloqué(s).");
        }
        catch (Exception ex)
        {
            Log.Error("Mise à jour du fichier hosts impossible", ex);
        }
    }

    private static List<string> ReadRequestedDomains()
    {
        try
        {
            return File.Exists(AppPaths.HostsDomains)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(AppPaths.HostsDomains)) ?? new List<string>()
                : new List<string>();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new List<string>();
        }
    }

    /// <summary>hosts est parfois verrouillé brièvement (antivirus, autre outil) : quelques essais espacés
    /// plutôt qu'abandonner sur le premier échec.</summary>
    private static void WriteHostsWithRetry(List<string> lines)
    {
        var dir = Path.GetDirectoryName(HostsPath)!;
        var temp = Path.Combine(dir, "hosts.nemo.tmp");
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.WriteAllLines(temp, lines);
                File.Copy(temp, HostsPath, overwrite: true);
                File.Delete(temp);
                return;
            }
            catch (IOException ex)
            {
                last = ex;
                Thread.Sleep(300);
            }
        }
        throw last ?? new IOException("Écriture du fichier hosts impossible.");
    }
}
