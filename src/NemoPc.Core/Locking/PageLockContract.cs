using System.Globalization;

namespace NemoPc.Core.Locking;

/// <summary>
/// Contrat de verrou du lecteur de séance de nemo-https (README nemo-https, « Contrat de verrou optionnel ») :
/// l'app pose <c>window.NEMO_LOCK = { endsAt: &lt;ms epoch&gt;, release: 2, releaseAt?, refused?: { reason } }</c> avant le chargement de chaque page, et prévient la
/// page déjà ouverte par l'événement document <c>nemo:lock</c>. La page affiche alors le temps restant réel et protège
/// ses sorties ; le verrou de l'appareil reste la responsabilité de l'app.
/// </summary>
public static class PageLockContract
{
    /// <summary>Le serveur a refusé la fin annoncée (<see cref="LockSession.Refused"/>) : la page dit « Séance non validée : sortie à HH:MM »
    /// au lieu de « confirmation du serveur en attente… ». <paramref name="Reason"/> : la raison du statut (arretee, trop-rapide…), ou null.</summary>
    public sealed record Refusal(string? Reason);

    /// <summary>Littéral JS de <c>refused</c> : <c>{reason:"trop-rapide"}</c> ou <c>{reason:null}</c> ; la raison n'est gardée que si c'est un identifiant sûr.</summary>
    public static string RefusedLiteral(Refusal refused) =>
        refused.Reason is { Length: > 0 and <= 40 } r && r.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
            ? $"{{reason:\"{r}\"}}"
            : "{reason:null}";

    /// <summary>Valeur JS de <c>endsAt</c> : millisecondes epoch, ou <c>null</c> (contrat retiré).</summary>
    public static string EndsAtLiteral(DateTimeOffset? endsAt) =>
        endsAt is { } e && e.ToUnixTimeMilliseconds() > 0
            ? e.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)
            : "null";

    /// <summary>Le contrat posé : <c>release:2</c> = ce PC applique la règle « 5 min après la fin confirmée » (<see cref="ReleaseRule"/>) ;
    /// <c>releaseAt</c> = l'heure de sortie décidée après confirmation du serveur (absente tant qu'il n'a pas confirmé).</summary>
    private static string Contract(DateTimeOffset endsAt, DateTimeOffset? releaseAt, Refusal? refused = null) =>
        $"{{endsAt:{EndsAtLiteral(endsAt)},release:2{(releaseAt is { } r ? $",releaseAt:{EndsAtLiteral(r)}" : "")}{(refused is not null ? $",refused:{RefusedLiteral(refused)}" : "")}}}";

    /// <summary>Script exécuté à la création de chaque document (avant les scripts de la page).</summary>
    public static string InitScript(DateTimeOffset? endsAt, DateTimeOffset? releaseAt = null, Refusal? refused = null) =>
        endsAt is not { } e ? "try{delete window.NEMO_LOCK;}catch(e){}" : $"window.NEMO_LOCK={Contract(e, releaseAt, releaseAt is null ? refused : null)};";

    /// <summary>Script exécuté sur la page déjà ouverte : met à jour le contrat et prévient le lecteur.</summary>
    public static string UpdateScript(DateTimeOffset? endsAt, DateTimeOffset? releaseAt = null, Refusal? refused = null)
    {
        var v = EndsAtLiteral(endsAt);
        // Fin confirmée : la sortie l'emporte ; sinon un refus ajoute `refused`. Sans refus, la clé est absente : la page reprend NEMO_LOCK (réécrit
        // sans `refused` ci-dessous), donc une nouvelle série finie efface l'ancien refus.
        var extra = endsAt is not null ? (releaseAt is { } r ? $",releaseAt:{EndsAtLiteral(r)}" : refused is not null ? $",refused:{RefusedLiteral(refused)}" : "") : "";
        var detail = $"{{endsAt:{v}{extra}}}";
        return "(function(){try{" +
               (endsAt is not { } e ? "delete window.NEMO_LOCK;" : $"window.NEMO_LOCK={Contract(e, releaseAt, releaseAt is null ? refused : null)};") +
               $"document.dispatchEvent(new CustomEvent('nemo:lock',{{detail:{detail}}}));" +
               "}catch(e){}})();";
    }
}
