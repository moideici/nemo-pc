namespace NemoPc;

/// <summary>Où l'app range ses fichiers. NEMO_PC_DATA redirige tout (tests, essais) sans toucher à la vraie configuration —
/// build Debug seulement (BuildFlags) : en Release, un autre dossier remettrait à zéro l'état du verrou et les compteurs locaux.</summary>
internal static class AppPaths
{
    // L'état (sessions traitées, réglages du verrou…) est chiffré avec DPAPI dès que l'app touche à ses chemins (voir StateStore).
    static AppPaths() => NemoPc.Core.Storage.StateStore.DefaultProtector = new DpapiProtector();

    public static string DataDir { get; } = BuildFlags.DevEnvironment("NEMO_PC_DATA") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NemoPc");

    public static string Config => Path.Combine(DataDir, "config.json");
    public static string State => Path.Combine(DataDir, "state.json");
    /// <summary>Fichier séparé de <see cref="State"/> (pas partagé avec SessionRunner) : deux StateStore sur le
    /// même fichier écraseraient silencieusement les changements l'un de l'autre (chacun garde sa propre copie
    /// en mémoire) — voir FocusRunner.</summary>
    /// <summary>Noms de processus (un par ligne) que la surveillance des programmes lourds ne ferme jamais pendant un verrou.</summary>
    public static string HogExceptions => Path.Combine(DataDir, "hog-exceptions.txt");
    public static string FocusState => Path.Combine(DataDir, "focus-state.json");
    public static string PlanCache => Path.Combine(DataDir, "plan-cache.json");
    /// <summary>Les générations de séances lancées par l'app (en cours, publiées, échouées) : de quoi reprendre après une fermeture, et ne dire qu'une fois par jour « aucune IA connectée ».</summary>
    public static string GenerationLedger => Path.Combine(DataDir, "generations.json");
    /// <summary>Clés d'API et jetons de connexion de l'IA, chaque valeur chiffrée avec DPAPI (voir SecretVault).</summary>
    /// <summary>Les modèles que chaque fournisseur propose, gardés d'un lancement à l'autre (voir ModelCatalogStore).</summary>
    /// <summary>Les anciennes versions des fichiers que Phiby a modifiés (avec l'accord de l'élève).</summary>
    public static string PhibyBackups => Path.Combine(DataDir, "phiby-sauvegardes");

    /// <summary>L'historique des tests de Phiby (« /teste-moi » : date, matière, score, durée, erreurs).</summary>
    public static string TestHistory => Path.Combine(DataDir, "tests.json");
    /// <summary>Le test en cours mis de côté (pause, ou sauvegarde automatique à chaque réponse) pour être repris à la réouverture.</summary>
    public static string PhibyPausedTest => Path.Combine(DataDir, "phiby-test-en-cours.json");

    /// <summary>Les réglages de la fenêtre de Phiby (côté, taille, écran, opacité…), voir PhibyWindowSettings.</summary>
    public static string PhibyWindowPrefs => Path.Combine(DataDir, "phiby-fenetre.json");

    /// <summary>Les réglages de Jacob, le mode Devoirs (raccourci, assistant, droits, disposition retenue par configuration d'écrans) : voir JacobSettings.</summary>
    public static string JacobPrefs => Path.Combine(DataDir, "jacob.json");
    /// <summary>L'état local des devoirs (statuts, étapes, paliers, journal, dernière relecture) et la dernière liste lue : voir HomeworkStore.</summary>
    public static string JacobHomework => Path.Combine(DataDir, "jacob-devoirs.json");
    /// <summary>Profil WebView2 de la page de Jacob, à part de tous les autres (sa page locale n'a aucune raison de partager des cookies).</summary>
    public static string JacobWebViewData => Path.Combine(DataDir, "webview-jacob");

    /// <summary>EcoleDirecte lu par ce PC : le compte (chiffré avec DPAPI) et l'état des lectures, voir EdAccountStore.</summary>
    public static string EcoleDirecte => Path.Combine(DataDir, "ecoledirecte.json");

    public static string ModelCatalog => Path.Combine(DataDir, "models-catalog.json");
    public static string Secrets => Path.Combine(DataDir, "secrets.json");
    public static string LogFile => Path.Combine(DataDir, "nemo-pc.log");
    public static string WebViewData => Path.Combine(DataDir, "webview");
    /// <summary>Profil WebView2 de Phiby, à part de celui des assistants : sa page locale n'a aucune raison de partager des cookies avec claude.ai ou chatgpt.com.</summary>
    public static string PhibyWebViewData => Path.Combine(DataDir, "webview-phiby");

    /// <summary>Profil WebView2 de la visionneuse web de Phiby, à part de tous les autres (et ouvert en navigation privée : rien n'y est gardé).</summary>
    public static string PhibyBrowserData => Path.Combine(DataDir, "webview-phiby-web");
}
