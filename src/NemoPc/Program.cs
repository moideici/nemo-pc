namespace NemoPc;

/// <summary>
/// Point d'entrée personnalisé (voir NemoPc.csproj : StartupObject) — remplace le Main auto-généré par WPF.
///
/// Anciennes options <c>--hosts-setup</c> / <c>--hosts-watch</c> : jusqu'au 15/11/2026, CE programme (installé dans un
/// dossier de l'élève) tournait en administrateur pour écrire le fichier hosts. Ce rôle est passé à
/// <c>NemoPcHostsHelper.exe</c>, copié dans <c>%ProgramFiles%\NemoPc</c> (voir Focus/HostsBlocker et
/// src/NemoPc.HostsHelper). Une ancienne tâche planifiée peut encore lancer NemoPc.exe avec ces options, avec élévation,
/// tant que la migration n'a pas eu lieu : il quitte alors AUSSITÔT, sans rien lire ni écrire (pas même le journal, qui est
/// dans un dossier de l'élève).
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--hosts-setup") || args.Contains("--hosts-watch")) return 0;

        // Build livré : aucune variable WEBVIEW2_* (débogage distant, autre navigateur, autre profil) ne doit atteindre les WebView2.
        var clearedWebView2 = BuildFlags.DevToolsAllowed ? [] : Core.Startup.DevFlags.WebView2Overrides(Environment.GetEnvironmentVariables().Keys.Cast<string>());
        foreach (var name in clearedWebView2) Environment.SetEnvironmentVariable(name, null);

        // Chaque lancement laisse une trace, AVANT tout le reste : une instance démarrée par la tâche de connexion qui
        // mourait sans un mot laissait le PC sans surveillance pendant des jours (constaté du 05/10 au 12/10).
        // La garde (--watchdog, toutes les 2 min) ne journalise son lancement que si elle relance vraiment l'app (voir App.OnStartup).
        if (!args.Contains(Core.Startup.Watchdog.Argument))
            Log.Info($"Lancement : pid {Environment.ProcessId}, session {System.Diagnostics.Process.GetCurrentProcess().SessionId}, arguments [{string.Join(' ', args)}], dossier {Environment.CurrentDirectory}.");
        if (clearedWebView2.Count > 0) Log.Warn("Variables WebView2 ignorées (build livré) : " + string.Join(", ", clearedWebView2));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Plantage (exception non gérée)", e.ExceptionObject as Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Info($"Fin du processus {Environment.ProcessId} (code {Environment.ExitCode}).");
        // Les tâches lancées sans attente (« _ = …Async() ») qui échouent ne laissaient aucune trace : on les journalise quand le ramasse-miettes les trouve.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Tâche en arrière-plan en échec (exception non observée)", e.Exception);
            e.SetObserved();
        };

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
