namespace NemoPc.Core.Scheduling;

/// <summary>
/// Quand relire le planning (GET /api/plan, /api/plan/config…) et le mode concentration (GET /api/focus/config). Avant, toutes les 5 min,
/// changé ou non : chaque passage réveillait la Durable Object du serveur 5 à 8 fois (revue perf du 15/11/2026). Désormais :
/// <list type="bullet">
/// <item>le sync de présence (POST /api/pc/sync, 30 s ou 10 s) rapporte le numéro de révision du planning (<c>planRev</c>) et la date de la
/// dernière modification du mode concentration (<c>focusRev</c>) : un changement fait sur le site est relu au sync suivant ;</item>
/// <item>sans changement, relecture de sécurité toutes les <see cref="PlanRefresh"/> (le planning dépend aussi de l'emploi du temps et de
/// la date, que la révision ne voit pas).</item>
/// </list>
/// Un serveur qui ne renvoie pas ces champs (ancienne version) : seule la relecture périodique joue. Pure : aucune I/O.
/// </summary>
public sealed class ConfigRevisions
{
    /// <summary>Relecture de sécurité du planning, même sans changement de révision.</summary>
    public static readonly TimeSpan PlanRefresh = TimeSpan.FromMinutes(15);
    /// <summary>Relecture de sécurité du mode concentration.</summary>
    public static readonly TimeSpan FocusRefresh = TimeSpan.FromMinutes(15);

    private long? _planRev;
    private string? _focusRev;

    /// <summary>
    /// Note les révisions d'un sync. <c>PlanChanged</c> / <c>FocusChanged</c> : vrai seulement si une révision DÉJÀ CONNUE a changé — la
    /// première vue ne déclenche rien (le planning et la concentration sont lus au démarrage de toute façon). Une révision absente (null)
    /// ne change rien à ce qui est connu.
    /// </summary>
    public (bool PlanChanged, bool FocusChanged) Observe(long? planRev, string? focusRev)
    {
        var planChanged = planRev is { } p && _planRev is { } knownPlan && p != knownPlan;
        var focusChanged = !string.IsNullOrEmpty(focusRev) && _focusRev is { } knownFocus && focusRev != knownFocus;
        if (planRev is not null) _planRev = planRev;
        if (!string.IsNullOrEmpty(focusRev)) _focusRev = focusRev;
        return (planChanged, focusChanged);
    }
}
