using System.Security.Principal;
using NemoPc.Core.Security;

namespace NemoPc.HostsHelper;

/// <summary>
/// NemoPcHostsHelper.exe — deux modes, rien d'autre :
///   --serve                                              tâche planifiée SYSTEM : écoute le tube et écrit le fichier hosts.
///                                                        Refuse de tourner ailleurs que dans %ProgramFiles%\NemoPc\HostsHelper.
///   --install --source DIR --ui-exe EXE --user-sid SID [--expect-digest SHA256]
///                                                        étape élevée (fenêtre UAC) : vérifie, copie, enregistre la tâche.
///                                                        --expect-digest : empreinte de l'ensemble des fichiers du surveillant
///                                                        contrôlée par l'app AVANT l'invite (voir HelperDigest) ; recalculée ici
///                                                        sur les octets copiés.
/// Aucune variable d'environnement (NEMO_PC_DATA…) ni aucun fichier d'un dossier de l'élève n'est lu en mode service.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        if (args.Contains("--install"))
        {
            var source = Value("--source");
            var uiExe = Value("--ui-exe");
            var sid = Value("--user-sid");
            if (source is null || uiExe is null || sid is null)
            {
                Console.Error.WriteLine("Usage : --install --source DIR --ui-exe EXE --user-sid SID");
                return 2;
            }
            return Installer.Run(source, uiExe, sid, Value("--expect-digest"));
        }

        if (args.Contains("--serve")) return Serve();

        Console.Error.WriteLine("NemoPcHostsHelper : programme interne de Nemo PC (blocage de sites). Voir README.");
        return 2;
    }

    private static int Serve()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!HelperLocation.IsProtectedHelperExe(Environment.ProcessPath, programFiles))
        {
            Console.Error.WriteLine("Le surveillant ne tourne que depuis " + HelperLocation.HelperDir(programFiles));
            return 3;
        }
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem)
        {
            HelperLog.Warn("Mode service refusé : il doit tourner sous le compte SYSTEM (tâche NemoPcHostsHelper).");
            return 4;
        }
        var config = HelperConfig.Load(HelperLocation.ConfigFile(programFiles));
        if (config is null)
        {
            HelperLog.Error("helper.json absent ou invalide : relancer l'installation du surveillant.");
            return 5;
        }
        using var mutex = new Mutex(true, @"Global\NemoPcHostsHelper", out var first);
        if (!first)
        {
            HelperLog.Info("Surveillant déjà actif, celui-ci se ferme.");
            return 0;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => HelperLog.Error("Plantage", e.ExceptionObject as Exception);
        new PipeServer(config).Run();
        return 0;
    }
}
