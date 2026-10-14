namespace NemoPc.Core.Startup;

/// <summary>
/// Que faire quand l'app est lancée alors qu'elle tourne déjà (pure, testable). Avant, la seconde instance se fermait sans un mot :
/// lancer « Nemo » depuis le menu Démarrer ne montrait rien (l'app vit dans la barre des tâches, icône parfois cachée) et on croyait
/// qu'elle ne s'ouvrait pas. Maintenant, un lancement MANUEL réveille l'instance en cours, qui ouvre le planning (comme un
/// double-clic sur l'icône). Un lancement automatique ne réveille rien : le démarrage avec Windows passe <c>--tray</c>, les modes
/// de test et internes ont leurs propres arguments — jamais de fenêtre qui surgit à l'ouverture de session.
/// </summary>
public static class SecondLaunch
{
    /// <summary>Vrai pour un lancement sans argument (menu Démarrer, raccourci, double-clic sur l'exécutable).</summary>
    public static bool WantsToShowRunningInstance(IReadOnlyList<string> args) => args.Count == 0;

    /// <summary>Le nom de l'événement qui réveille l'instance en cours : dérivé du nom de son mutex, donc propre au même dossier de données.</summary>
    public static string WakeEventName(string singleInstanceName) => singleInstanceName + "-wake";
}
