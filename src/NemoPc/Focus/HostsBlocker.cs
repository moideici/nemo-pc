using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace NemoPc.Focus;

/// <summary>
/// Mode exclusion (« maison ») : bloque des domaines via le fichier hosts
/// (<c>C:\Windows\System32\drivers\etc\hosts</c>), qui demande les droits admin — nemo-pc tourne
/// sans élévation (voir app.manifest).
///
/// Mécanisme (constaté en pratique — voir historique) : un déclenchement à la demande via
/// <c>schtasks /run</c> sur une tâche « Interactive » reste parfois bloqué en file d'attente sans
/// jamais s'exécuter, ce qui rendait le blocage totalement silencieux (aucune erreur, juste rien qui
/// se passe). À la place, même principe que les vrais logiciels de contrôle parental : un SURVEILLANT
/// ÉLEVÉ PERMANENT (<see cref="RunWatchElevated"/>), démarré une fois puis relancé automatiquement à
/// chaque connexion Windows (tâche planifiée <see cref="TaskName"/>, déclencheur « à la connexion »,
/// jamais de <c>schtasks /run</c> à la demande). Le process normal (non élevé) n'a plus qu'à écrire la
/// liste de domaines voulue dans un fichier ; le surveillant la reprend tout seul par surveillance de
/// fichier.
///
/// Une SEULE élévation UAC, au tout premier besoin réel (<see cref="EnsureWatcherRunning"/>) : lance
/// --hosts-setup, qui applique immédiatement, enregistre la tâche de connexion (pour les prochaines
/// sessions) ET démarre le surveillant pour la session en cours — tout en une fois, sans dépendre de
/// <c>schtasks /run</c> ensuite.
/// </summary>
internal static class HostsBlocker
{
    private const string TaskName = "NemoPcHostsHelper";
    private const string StartMarker = "# NEMO-FOCUS-START";
    private const string EndMarker = "# NEMO-FOCUS-END";
    private static readonly string HostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
    private static readonly string LockPath = Path.Combine(AppPaths.DataDir, "hosts-watch.lock");
    /// <summary>Créé par scripts\install.ps1 : le surveillant élevé s'arrête (voir RunWatchElevated).</summary>
    private static readonly string StopPath = Path.Combine(AppPaths.DataDir, "hosts-watch.stop");

    /// <summary>null = jamais tenté cette session, true = surveillant actif, false = élévation refusée/impossible
    /// (compte non admin, UAC annulé…) — ne redemande alors plus jusqu'au prochain lancement de l'app, pour ne
    /// jamais spammer une invite UAC toutes les 15 s.</summary>
    private static bool? _watcherStarted;

    // ---- Process normal (non élevé) : appelé par FocusRunner ----

    /// <summary>Demande d'appliquer EXACTEMENT cette liste de domaines (liste vide = tout débloquer). Écrit la
    /// demande puis s'assure que le surveillant tourne — jamais bloquant longtemps pour l'appelant au-delà de
    /// l'éventuelle invite UAC (une seule fois) ; à lancer depuis une tâche de fond (Task.Run), jamais sur le
    /// thread UI. Renvoie si le surveillant est CONFIRMÉ actif (donc la demande vraiment appliquée) — voir
    /// FocusRunner.SyncHosts, qui ne doit jamais croire l'etat corrige avant cette confirmation.</summary>
    public static bool RequestApply(IReadOnlyList<string> domains)
    {
        if (_watcherStarted == false) return false;
        try
        {
            WriteDomainsFile(domains);
            // Le surveillant élevé peut déjà tourner (démarré par la tâche de connexion, ou par un lancement
            // précédent de l'app dans CETTE session Windows) alors que _watcherStarted vient d'être réinitialisé
            // par le redémarrage de l'app — sans ce test, chaque redémarrage de nemo-pc redemanderait une
            // élévation UAC pour rien.
            if (_watcherStarted != true) _watcherStarted = IsWatcherAlreadyRunning() || EnsureWatcherRunning();
            return _watcherStarted == true;
        }
        catch (Exception ex)
        {
            Log.Warn("Mode exclusion : blocage des sites impossible : " + ex.Message);
            return false;
        }
    }

    /// <summary>Teste, SANS droits admin, si le surveillant élevé tient déjà son verrou fichier — un verrou de
    /// partage est appliqué par le système de fichiers indépendamment du niveau d'intégrité de l'appelant,
    /// contrairement à un test direct sur le Mutex nommé (qui échouerait ici avec un accès refusé).</summary>
    private static bool IsWatcherAlreadyRunning()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            using var probe = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static void WriteDomainsFile(IReadOnlyList<string> domains)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var temp = AppPaths.HostsDomains + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(domains));
        File.Move(temp, AppPaths.HostsDomains, overwrite: true);
    }

    private static bool EnsureWatcherRunning()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe, "--hosts-setup") { UseShellExecute = true, Verb = "runas" });
            process?.WaitForExit();
            var ok = process?.ExitCode == 0;
            Log.Info(ok ? "Blocage de sites activé." : "Installation du blocage de sites en échec.");
            return ok;
        }
        catch (Win32Exception ex)
        {
            // Elevation UAC refusee/annulee, ou compte non administrateur.
            Log.Warn("Élévation pour le blocage de sites refusée ou impossible : " + ex.Message);
            return false;
        }
    }

    // ---- --hosts-setup (élevé, one-shot, appelé par Program.cs) ----

    /// <summary>Enregistre la tâche « à la connexion » pour les prochaines sessions, puis démarre le surveillant
    /// pour la session en cours (détaché, jamais attendu — --hosts-watch tourne indéfiniment). Rapide : ne fait
    /// QUE la mise en place, jamais l'attente du surveillant lui-même.</summary>
    public static void RunSetupElevated()
    {
        try
        {
            RegisterLogonTask();
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
            Process.Start(new ProcessStartInfo(exe, "--hosts-watch") { UseShellExecute = false, CreateNoWindow = true });
            Log.Info("Surveillant de blocage de sites démarré pour cette session.");
        }
        catch (Exception ex)
        {
            Log.Error("Configuration du blocage de sites impossible", ex);
        }
    }

    /// <summary>Enregistre via un fichier XML (pas une ligne de commande schtasks nue) : SEUL moyen de
    /// desactiver les reglages par defaut de schtasks qui rendaient ce mecanisme inoperant sur un
    /// PORTABLE non branche au demarrage — <c>DisallowStartIfOnBatteries=true</c> par defaut empechait
    /// SILENCIEUSEMENT la tache de se declencher a la connexion (aucune erreur, juste rien), ramenant
    /// le meme prompt UAC "reprenons du debut" a chaque redemarrage sur batterie que ce mecanisme est
    /// justement cense eliminer apres la toute premiere fois (constate en pratique — voir
    /// Autostart.cs, qui evite deja ce piege pour la tache "NemoPc"). Meme raisonnement pour
    /// ExecutionTimeLimit (defaut schtasks : 72 h) — ce surveillant tourne indefiniment tant que la
    /// session Windows est ouverte, jamais un maximum de 3 jours.</summary>
    private static void RegisterLogonTask()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
        var xmlPath = Path.Combine(Path.GetTempPath(), $"nemopc-hosts-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(xmlPath, TaskXml(exe), System.Text.Encoding.Unicode);
        try
        {
            // Deja elevé ici (--hosts-setup lancé via Verb=runas) : ce schtasks n'a pas besoin d'élévation propre.
            var (exitCode, output) = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (exitCode != 0) Log.Warn("Enregistrement de la tâche de connexion (blocage de sites) en échec : " + output);
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (IOException) { /* fichier temporaire, tant pis */ }
        }
    }

    private static string TaskXml(string exePath) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>
            <LogonTrigger>
              <Enabled>true</Enabled>
            </LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
              <Arguments>--hosts-watch</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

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

    // ---- --hosts-watch (élevé, permanent — lancé par RunSetupElevated ou au logon suivant) ----

    /// <summary>Tourne ÉLEVÉ en tâche de fond en continu : applique la liste de domaines actuelle tout de suite,
    /// puis réagit à chaque changement du fichier de demande — jamais besoin de redéclencher quoi que ce soit
    /// depuis le process normal après le premier démarrage. Mutex nommé : évite d'empiler plusieurs surveillants
    /// si --hosts-setup est relancé (redémarrage de l'app) alors qu'un surveillant d'une session précédente
    /// tourne déjà.</summary>
    public static void RunWatchElevated()
    {
        using var mutex = new Mutex(true, "NemoPcHostsWatcher-" + Environment.UserName, out var first);
        if (!first)
        {
            Log.Info("Surveillant de blocage de sites déjà actif, celui-ci se ferme.");
            return;
        }

        Directory.CreateDirectory(AppPaths.DataDir);
        // Tenu ouvert (jamais "using") pour toute la durée de vie du process : c'est ce verrou que le process
        // normal, non élevé, teste dans IsWatcherAlreadyRunning() pour savoir si un surveillant tourne déjà sans
        // avoir besoin d'interroger un Mutex (accès refusé au travers de la frontière d'élévation).
        var lockHandle = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        ApplyFromRequestFile();

        using var watcher = new FileSystemWatcher(AppPaths.DataDir, Path.GetFileName(AppPaths.HostsDomains)) { EnableRaisingEvents = true };
        var gate = new SemaphoreSlim(1);
        void Debounced(object? _, FileSystemEventArgs __)
        {
            if (!gate.Wait(0)) return;
            try
            {
                Thread.Sleep(300); // laisse le temps a l'ecriture (fichier temporaire + move) de se terminer
                ApplyFromRequestFile();
            }
            finally { gate.Release(); }
        }
        watcher.Changed += Debounced;
        watcher.Created += Debounced;
        // WriteDomainsFile ecrit un .tmp puis fait un File.Move (ecriture atomique, pour ne jamais lire un
        // fichier a moitie ecrit) : ca declenche un evenement Renamed, PAS Changed/Created — sans cet
        // abonnement le tout premier chargement (fait directement par ApplyFromRequestFile ci-dessus)
        // fonctionnait mais aucune mise a jour ulterieure n'etait jamais detectee.
        watcher.Renamed += Debounced;

        // Arrêt demandé par scripts\install.ps1 (non élevé) : ce process élevé tourne depuis le dossier d'installation et en
        // verrouillait les fichiers — chaque mise à jour exigeait de le tuer avec une fenêtre UAC. Le script relance la
        // tâche NemoPcHostsHelper juste après. Un fichier resté d'avant est effacé au démarrage (ne tue pas le suivant).
        try { File.Delete(StopPath); } catch (IOException) { }
        using var stopWatcher = new FileSystemWatcher(AppPaths.DataDir, Path.GetFileName(StopPath)) { EnableRaisingEvents = true };
        stopWatcher.Created += (_, _) =>
        {
            Log.Info("Surveillant de blocage de sites : arrêt demandé (mise à jour de l'app).");
            Environment.Exit(0);
        };

        Log.Info("Surveillant de blocage de sites actif.");
        Thread.Sleep(Timeout.Infinite); // tourne jusqu'a la fin de session (Windows termine le process a la deconnexion)
    }

    private static void ApplyFromRequestFile()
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
            SetSecureDnsBlocked(domains.Count > 0);
        }
        catch (Exception ex)
        {
            Log.Error("Mise à jour du fichier hosts impossible", ex);
        }
    }

    // Chrome et Edge activent par défaut le DNS sécurisé (DNS-over-HTTPS), qui court-circuite entièrement
    // le fichier hosts pour la résolution réelle des pages (confirmé : Resolve-DnsName respecte hosts,
    // le navigateur non) — le fichier hosts seul ne bloque donc rien tant que cette stratégie n'est pas
    // désactivée, comme le font les vrais logiciels de contrôle parental. Pas de sauvegarde/restauration
    // d'une éventuelle valeur préexistante : PC personnel mono-utilisateur, confirmé sans stratégie DoH
    // déjà en place avant nemo-pc.
    private static readonly (string Name, string RegistryPath)[] DohPolicyPaths =
    {
        ("Edge", @"SOFTWARE\Policies\Microsoft\Edge"),
        ("Chrome", @"SOFTWARE\Policies\Google\Chrome"),
    };

    private static void SetSecureDnsBlocked(bool blocked)
    {
        foreach (var (name, path) in DohPolicyPaths)
        {
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey(path);
                if (blocked) key.SetValue("DnsOverHttpsMode", "off", RegistryValueKind.String);
                else key.DeleteValue("DnsOverHttpsMode", throwOnMissingValue: false);
            }
            catch (Exception ex)
            {
                Log.Warn($"DNS sécurisé ({name}) non modifié : {ex.Message}");
            }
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
