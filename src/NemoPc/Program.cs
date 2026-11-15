namespace NemoPc;

/// <summary>
/// Point d'entrée personnalisé (voir NemoPc.csproj : StartupObject) — remplace le Main auto-généré par
/// WPF pour intercepter les modes internes du blocage de sites (voir <see cref="Focus.HostsBlocker"/>)
/// AVANT toute initialisation WPF (fenêtre, dispatcher, window station) : aucun des deux n'a besoin
/// d'UI, pur I/O fichier / tâche de fond, pas de raison d'y engager WPF.
///   --hosts-setup   élevé, one-shot : enregistre la tâche de connexion + démarre --hosts-watch.
///   --hosts-watch   élevé, permanent : surveille et applique la liste de domaines à bloquer.
/// Jamais lancés directement par l'utilisateur.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Chaque lancement laisse une trace, AVANT tout le reste : une instance démarrée par la tâche de connexion qui
        // mourait sans un mot laissait le PC sans surveillance pendant des jours (constaté du 05/10 au 12/10).
        Log.Info($"Lancement : pid {Environment.ProcessId}, session {System.Diagnostics.Process.GetCurrentProcess().SessionId}, arguments [{string.Join(' ', args)}], dossier {Environment.CurrentDirectory}.");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Plantage (exception non gérée)", e.ExceptionObject as Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Info($"Fin du processus {Environment.ProcessId} (code {Environment.ExitCode}).");
        // Les tâches lancées sans attente (« _ = …Async() ») qui échouent ne laissaient aucune trace : on les journalise quand le ramasse-miettes les trouve.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Tâche en arrière-plan en échec (exception non observée)", e.Exception);
            e.SetObserved();
        };
        if (args.Contains("--hosts-setup"))
        {
            Focus.HostsBlocker.RunSetupElevated();
            return 0;
        }
        if (args.Contains("--hosts-watch"))
        {
            Focus.HostsBlocker.RunWatchElevated();
            return 0;
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
