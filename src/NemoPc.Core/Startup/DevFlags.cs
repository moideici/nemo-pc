namespace NemoPc.Core.Startup;

/// <summary>
/// Options de développement de la ligne de commande (sortie du verrou par Échap ×3, faux verrou, résultat posté tout seul…).
/// Elles n'existent que dans un build Debug : le binaire Release livré par la CI les retire AVANT toute lecture des options
/// (<see cref="Filter"/> avec <c>allowed: false</c>), si bien qu'ajouter <c>--dev</c> à la tâche planifiée ne change rien.
/// </summary>
public static class DevFlags
{
    /// <summary>Options sans valeur.</summary>
    public static readonly IReadOnlySet<string> Switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "--dev", "--test-prewarm",
    };

    /// <summary>Options suivies d'une valeur (la valeur part avec l'option).</summary>
    public static readonly IReadOnlySet<string> WithValue = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "--test-lock", "--test-url", "--test-free", "--self-complete", "--cache-reserve", "--test-limits", "--preview", "--shot", "--theme",
    };

    /// <summary>Variables d'environnement de développement, ignorées en Release : configuration sans fenêtre de réglages (autre
    /// serveur, autre jeton), autre dossier de données (état du verrou, compteurs de sortie d'urgence remis à zéro), captures.</summary>
    public static readonly IReadOnlyList<string> EnvironmentVariables = ["NEMO_PC_URL", "NEMO_PC_TOKEN", "NEMO_PC_DATA", "NEMO_SHOT_HOME", "NEMO_SHOT_SECTION", "NEMO_SHOT_DELAY"];

    /// <summary>Les variables <c>WEBVIEW2_*</c> présentes (arguments du navigateur — dont le débogage distant —, autre exécutable,
    /// autre dossier de profil, canal) : en Release, l'app les retire de son propre environnement AVANT de créer un WebView2,
    /// pour qu'un programme local ne puisse pas piloter la page du verrou.</summary>
    public static IReadOnlyList<string> WebView2Overrides(IEnumerable<string> variableNames) =>
        variableNames.Where(n => n.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Les arguments tels quels si les options de développement sont permises ; sinon sans elles (ni leurs valeurs).
    /// Comparaison insensible à la casse et aussi sous la forme « --option=valeur ».</summary>
    public static string[] Filter(IReadOnlyList<string> args, bool allowed)
    {
        if (allowed) return args.ToArray();
        var kept = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var name = arg.Split('=', 2)[0];
            if (Switches.Contains(name)) continue;
            if (WithValue.Contains(name))
            {
                if (!arg.Contains('=') && i + 1 < args.Count) i++; // la valeur suit
                continue;
            }
            kept.Add(arg);
        }
        return kept.ToArray();
    }

    /// <summary>Une variable de développement : sa valeur si permise, sinon null.</summary>
    public static string? Environment(string name, bool allowed, Func<string, string?> read) =>
        allowed || !EnvironmentVariables.Contains(name) ? read(name) : null;
}
