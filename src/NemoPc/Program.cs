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
