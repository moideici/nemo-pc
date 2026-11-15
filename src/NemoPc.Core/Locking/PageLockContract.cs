using System.Globalization;

namespace NemoPc.Core.Locking;

/// <summary>
/// Contrat de verrou du lecteur de séance de nemo-https (README nemo-https, « Contrat de verrou optionnel ») :
/// l'app pose <c>window.NEMO_LOCK = { endsAt: &lt;ms epoch&gt; }</c> avant le chargement de chaque page, et prévient la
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

    /// <summary>Script exécuté à la création de chaque document (avant les scripts de la page).</summary>
    public static string InitScript(DateTimeOffset? endsAt) =>
        endsAt is null ? "try{delete window.NEMO_LOCK;}catch(e){}" : $"window.NEMO_LOCK={{endsAt:{EndsAtLiteral(endsAt)}}};";

    /// <summary>Script exécuté sur la page déjà ouverte : met à jour le contrat et prévient le lecteur.</summary>
    public static string UpdateScript(DateTimeOffset? endsAt)
    {
        var v = EndsAtLiteral(endsAt);
        return "(function(){try{" +
               (endsAt is null ? "delete window.NEMO_LOCK;" : $"window.NEMO_LOCK={{endsAt:{v}}};") +
               $"document.dispatchEvent(new CustomEvent('nemo:lock',{{detail:{{endsAt:{v}}}}}));" +
               "}catch(e){}})();";
    }
}
