namespace NemoPc;

/// <summary>
/// Point d'entrée personnalisé (voir NemoPc.csproj : StartupObject) — remplace le Main auto-généré par
/// WPF pour intercepter --apply-hosts AVANT toute initialisation WPF (fenêtre, dispatcher, window
/// station). Constaté en pratique : lancer <see cref="App"/> normalement sous le contexte d'élévation
/// de la tâche planifiée (voir HostsBlocker) ne fonctionne pas de manière fiable — le process se
/// termine sans jamais atteindre le code managé (aucun log, aucun fichier écrit, code de sortie 0 quand
/// même). --apply-hosts n'a de toute façon besoin d'aucune UI : pur I/O fichier, pas de raison d'y
/// engager WPF.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--apply-hosts"))
        {
            Focus.HostsBlocker.ApplyElevated();
            return 0;
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
