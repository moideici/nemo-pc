using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using NemoPc.Core.Security;

namespace NemoPc.HostsHelper;

/// <summary>
/// <c>--install</c> : la SEULE étape élevée lancée avec une fenêtre UAC (par scripts\install.ps1, ou par l'app au premier
/// besoin de blocage). Elle :
/// 1. lit le manifeste de l'artefact CI et chaque fichier du surveillant EN MÉMOIRE, vérifie les empreintes SHA-256, puis
///    écrit ces mêmes octets (pas de relecture : rien ne peut être échangé entre le contrôle et la copie) ;
/// 2. les place dans <c>%ProgramFiles%\NemoPc\HostsHelper</c>, dossier aux droits verrouillés (SYSTEM et Administrateurs en
///    écriture, Utilisateurs en lecture seule) ;
/// 3. arrête l'ancien surveillant (tâche, processus élevé NemoPc.exe des versions d'avant le 15/11/2026) ;
/// 4. remplace la tâche <c>NemoPcHostsHelper</c> par une tâche SYSTEM qui lance l'exécutable protégé (démarrage + connexion,
///    relance en cas d'échec) ; le fichier XML de la tâche est écrit dans le dossier protégé, jamais dans %TEMP% ;
/// 5. démarre la tâche et attend que le tube réponde.
/// </summary>
internal static class Installer
{
    /// <param name="expectedDigest">Empreinte de l'ensemble des fichiers du surveillant que l'app (ou install.ps1) a contrôlée avant l'invite UAC
    /// (revue sécurité tour 3, M4, voir <see cref="HelperDigest"/>) : les octets lus ici doivent la redonner, sinon rien n'est copié.</param>
    public static int Run(string source, string uiExe, string userSid, string? expectedDigest = null)
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Console.Error.WriteLine("--install doit être lancé en administrateur.");
            return 10;
        }
        if (!HelperLocation.IsUserSid(userSid)) return Fail(11, "SID de l'élève invalide : " + HostsDomains.ForLog(userSid));
        if (!Path.IsPathFullyQualified(uiExe) || !string.Equals(Path.GetFileName(uiExe), "NemoPc.exe", StringComparison.OrdinalIgnoreCase))
            return Fail(12, "Chemin de l'app invalide : " + HostsDomains.ForLog(uiExe));

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var root = HelperLocation.Root(programFiles);
        var helperDir = HelperLocation.HelperDir(programFiles);

        // 1. Contrôle d'intégrité, en mémoire.
        Dictionary<string, byte[]> files;
        try
        {
            var manifest = HelperManifest.Parse(File.ReadAllText(Path.Combine(source, HelperLocation.ManifestName)));
            if (manifest is null) return Fail(13, "Manifeste illisible ou invalide.");
            var expected = manifest.HelperFiles();
            files = ReadTree(Path.Combine(source, HelperLocation.ArtifactFolder));
            var problems = HelperManifest.Verify(expected, files);
            if (problems.Count > 0) return Fail(14, "Contrôle d'intégrité en échec : " + string.Join(" ; ", problems.Take(5)));
            if (expectedDigest is not null && !string.Equals(HelperDigest.Compute(files), expectedDigest.Trim(), StringComparison.OrdinalIgnoreCase))
                return Fail(20, "Fichiers du surveillant différents de ceux contrôlés avant l'invite UAC : rien n'est installé.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(15, "Lecture du surveillant à installer impossible : " + ex.Message);
        }

        try
        {
            // 2. Dossier protégé.
            EnsureProtectedRoot(root);
            var staging = helperDir + ".new";
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            foreach (var (relative, content) in files)
            {
                var target = Path.GetFullPath(Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!HelperLocation.IsUnder(target, staging)) return Fail(16, "Chemin hors du dossier : " + relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, content);
            }

            // 3. Arrêt de l'ancien surveillant (nouveau format ou ancien NemoPc.exe élevé).
            RunSchtasks($"/End /TN \"{HelperLocation.TaskName}\"");
            StopOldWatchers(helperDir);

            // Remplacement du dossier.
            var old = helperDir + ".old";
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
            if (Directory.Exists(helperDir)) Directory.Move(helperDir, old);
            Directory.Move(staging, helperDir);
            try { Directory.Delete(old, recursive: true); } catch (IOException) { /* encore ouvert : supprimé à la prochaine installation */ }

            new HelperConfig(userSid, Path.GetFullPath(uiExe)).Save(HelperLocation.ConfigFile(programFiles));

            // 4. Tâche SYSTEM (remplace aussi l'ancienne tâche du même nom qui lançait NemoPc.exe depuis le dossier de l'élève).
            var xmlPath = Path.Combine(root, "task.xml");
            File.WriteAllText(xmlPath, HelperTask.Xml(HelperLocation.HelperExe(programFiles)), System.Text.Encoding.Unicode);
            try
            {
                var (code, output) = RunSchtasks($"/Create /TN \"{HelperLocation.TaskName}\" /XML \"{xmlPath}\" /F");
                if (code != 0) return Fail(17, "Enregistrement de la tâche impossible : " + output.Trim());
            }
            finally
            {
                try { File.Delete(xmlPath); } catch (IOException) { }
            }

            // 5. Démarrage et contrôle.
            RunSchtasks($"/Run /TN \"{HelperLocation.TaskName}\"");
            var ok = WaitForPipe(TimeSpan.FromSeconds(15));
            HelperLog.Info(ok ? $"Surveillant installé et actif ({helperDir})." : "Surveillant installé, mais le tube ne répond pas encore.");
            return ok ? 0 : 18;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Fail(19, "Installation du surveillant impossible : " + ex.Message);
        }
    }

    private static int Fail(int code, string message)
    {
        Console.Error.WriteLine(message);
        HelperLog.Error(message);
        return code;
    }

    /// <summary>Tous les fichiers d'un dossier, en mémoire (chemin relatif avec « / »). Refuse liens et jonctions.</summary>
    private static Dictionary<string, byte[]> ReadTree(string dir)
    {
        if (HelperLog.IsReparsePoint(dir)) throw new IOException("le dossier source est un lien");
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("lien refusé : " + path);
            if ((attributes & FileAttributes.Directory) != 0) continue;
            var relative = Path.GetRelativePath(dir, path).Replace('\\', '/');
            if (!HelperLocation.IsSafeRelativePath(relative)) throw new IOException("nom de fichier refusé : " + relative);
            result[relative] = File.ReadAllBytes(path);
        }
        return result;
    }

    /// <summary>%ProgramFiles%\NemoPc : propriétaire Administrateurs, héritage coupé, SYSTEM et Administrateurs en contrôle total,
    /// Utilisateurs en lecture et exécution. Un lien posé à cet endroit (impossible sans droits admin, vérifié quand même) est retiré.</summary>
    private static void EnsureProtectedRoot(string root)
    {
        if (Directory.Exists(root) && HelperLog.IsReparsePoint(root)) Directory.Delete(root);
        var info = Directory.CreateDirectory(root);
        var security = new DirectorySecurity();
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.SetOwner(admins);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    /// <summary>Arrête le surveillant en place : NemoPcHostsHelper.exe du dossier protégé, et tout NemoPc.exe qui tourne en
    /// administrateur (c'était l'ancien surveillant ; l'app elle-même ne tourne jamais élevée).</summary>
    private static void StopOldWatchers(string helperDir)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var name = process.ProcessName;
                    var isHelper = name.Equals("NemoPcHostsHelper", StringComparison.OrdinalIgnoreCase) && process.Id != Environment.ProcessId
                        && HelperLocation.IsUnder(Native.ImagePath((uint)process.Id) ?? "", helperDir);
                    var isOldWatcher = name.Equals("NemoPc", StringComparison.OrdinalIgnoreCase) && Native.IsElevated((uint)process.Id);
                    if (!isHelper && !isOldWatcher) continue;
                    process.Kill();
                    process.WaitForExit(5000);
                    HelperLog.Info($"Ancien surveillant arrêté (pid {process.Id}, {name}).");
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // déjà terminé
                }
            }
        }
    }

    private static bool WaitForPipe(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", HostsHelperProtocol.PipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
                client.Connect(1000);
                var request = System.Text.Encoding.UTF8.GetBytes(HostsHelperProtocol.PingRequest() + "\n");
                client.Write(request);
                client.Flush();
                using var reader = new StreamReader(client);
                if (HostsHelperProtocol.ParseResponse(reader.ReadLine())?.Ok == true) return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }
        return false;
    }

    internal static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        var schtasks = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
        using var process = Process.Start(new ProcessStartInfo(schtasks, arguments)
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
}
