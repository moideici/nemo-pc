using System.Globalization;

namespace NemoPc.Core.Locking;

/// <summary>
/// Contrat de verrou du lecteur de séance de nemo-https (README nemo-https, « Contrat de verrou optionnel ») :
/// l'app pose <c>window.NEMO_LOCK = { endsAt: &lt;ms epoch&gt;, release: 2, releaseAt? }</c> avant le chargement de chaque page, et prévient la
/// page déjà ouverte par l'événement document <c>nemo:lock</c>. La page affiche alors le temps restant réel et protège
/// ses sorties ; le verrou de l'appareil reste la responsabilité de l'app.
/// </summary>
public static class PageLockContract
{
    /// <summary>Valeur JS de <c>endsAt</c> : millisecondes epoch, ou <c>null</c> (contrat retiré).</summary>
    public static string EndsAtLiteral(DateTimeOffset? endsAt) =>
        endsAt is { } e && e.ToUnixTimeMilliseconds() > 0
            ? e.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)
            : "null";

    /// <summary>Le contrat posé : <c>release:2</c> = ce PC applique la règle « 5 min après la fin confirmée » (<see cref="ReleaseRule"/>) ;
    /// <c>releaseAt</c> = l'heure de sortie décidée après confirmation du serveur (absente tant qu'il n'a pas confirmé).</summary>
    private static string Contract(DateTimeOffset endsAt, DateTimeOffset? releaseAt) =>
        $"{{endsAt:{EndsAtLiteral(endsAt)},release:2{(releaseAt is { } r ? $",releaseAt:{EndsAtLiteral(r)}" : "")}}}";

    /// <summary>Script exécuté à la création de chaque document (avant les scripts de la page).</summary>
    public static string InitScript(DateTimeOffset? endsAt, DateTimeOffset? releaseAt = null) =>
        endsAt is not { } e ? "try{delete window.NEMO_LOCK;}catch(e){}" : $"window.NEMO_LOCK={Contract(e, releaseAt)};";

    /// <summary>Script exécuté sur la page déjà ouverte : met à jour le contrat et prévient le lecteur.</summary>
    public static string UpdateScript(DateTimeOffset? endsAt, DateTimeOffset? releaseAt = null)
    {
        var v = EndsAtLiteral(endsAt);
        var detail = endsAt is not null && releaseAt is { } r ? $"{{endsAt:{v},releaseAt:{EndsAtLiteral(r)}}}" : $"{{endsAt:{v}}}";
        return "(function(){try{" +
               (endsAt is not { } e ? "delete window.NEMO_LOCK;" : $"window.NEMO_LOCK={Contract(e, releaseAt)};") +
               $"document.dispatchEvent(new CustomEvent('nemo:lock',{{detail:{detail}}}));" +
               "}catch(e){}})();";
    }
}
