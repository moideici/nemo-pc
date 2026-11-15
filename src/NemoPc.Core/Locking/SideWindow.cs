namespace NemoPc.Core.Locking;

/// <summary>Ce qu'il advient d'une annonce « workspace » de la page (pour le journal et les tests).</summary>
public enum WorkspaceVerdict
{
    /// <summary>Prise en compte : la page courante change de nature.</summary>
    Accepted,
    /// <summary>Rien ne change (même nature qu'avant).</summary>
    Unchanged,
    /// <summary>Ignorée : elle vient d'un AUTRE document que celui affiché (ancienne page qui se ferme, « pagehide »).</summary>
    OtherDocument,
    /// <summary>Ignorée : « single » après « problem » dans le MÊME document (le gabarit commun de la page dit « single » après le lecteur de problèmes).</summary>
    ProblemSticks
}

/// <summary>
/// Ce que la page affichée dans la fenêtre principale a annoncé d'elle-même (tâche complexe ou non), RATTACHÉ AU DOCUMENT qui l'a dit.
/// Bug du 15/11/2026 (0.1.109) : une étape « tâche complexe » ouvrait la 2e fenêtre en rôle « outils » (copie complète du problème).
/// Deux causes, toutes deux réglées ici :
/// - sur une page de problème, le lecteur (problem.js) annonce « problem », puis le script commun de toutes les pages (main.js),
///   exécuté APRÈS lui, annonce « single » : la dernière annonce gagnait. Désormais « problem » tient pour tout le document ;
/// - la remise à « page ordinaire » au début d'une navigation partait en différé (Dispatcher.BeginInvoke) et pouvait passer APRÈS
///   l'annonce de la nouvelle page ; et l'ancienne page dit « single » en se fermant (pagehide). Désormais l'état est remis à zéro
///   quand le nouveau document naît (ContentLoading, synchrone) et une annonce d'un autre document (adresse différente) est ignorée.
/// Logique pure : la fenêtre (LockWindow) n'y fait que relayer les événements WebView2, dans l'ordre où ils arrivent.
/// </summary>
public sealed class WorkspaceTracker
{
    private string? _document;
    private WorkspaceKind _kind = WorkspaceKind.Single;

    /// <summary>Adresse (sans ancre) du document dont l'annonce est retenue ; null avant la première page.</summary>
    public string? Document => _document;
    public WorkspaceKind Kind => _kind;

    /// <summary>Un nouveau document naît dans la fenêtre principale (ContentLoading : navigation, rechargement, étape suivante).</summary>
    public void NewDocument(string? url)
    {
        _document = Key(url);
        _kind = WorkspaceKind.Single;
    }

    /// <summary>Même document, autre adresse (ancre, history.pushState) : l'annonce du document tient toujours.</summary>
    public void SameDocument(string? url)
    {
        if (Key(url) is { } k) _document = k;
    }

    /// <summary>Fin de l'exercice annoncée par la page : plus de tâche complexe.</summary>
    public void Reset() => _kind = WorkspaceKind.Single;

    /// <summary>La page <paramref name="sourceUrl"/> annonce ce qu'elle est.</summary>
    public WorkspaceVerdict Announce(string? sourceUrl, WorkspaceKind kind)
    {
        var source = Key(sourceUrl);
        if (_document is null) _document = source; // première page vue sans naissance signalée : on l'adopte
        else if (source is null || !string.Equals(source, _document, StringComparison.Ordinal)) return WorkspaceVerdict.OtherDocument;
        if (kind == _kind) return WorkspaceVerdict.Unchanged;
        if (kind == WorkspaceKind.Single) return WorkspaceVerdict.ProblemSticks;
        _kind = kind;
        return WorkspaceVerdict.Accepted;
    }

    /// <summary>
    /// Nature de la page affichée à <paramref name="currentUrl"/> : « problème » seulement si c'est bien CE document qui l'a annoncé.
    /// Pendant une navigation (adresse pas encore à jour), ou pour toute autre adresse : page ordinaire.
    /// </summary>
    public WorkspaceKind KindFor(string? currentUrl) =>
        _kind == WorkspaceKind.Problem && Key(currentUrl) is { } k && string.Equals(k, _document, StringComparison.Ordinal) ? WorkspaceKind.Problem : WorkspaceKind.Single;

    /// <summary>Adresse sans l'ancre (#pane=…) : c'est elle qui identifie le document.</summary>
    public static string? Key(string? url) =>
        !string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Query) : null;
}

/// <summary>Où en est la 2e fenêtre (celle du 2e écran).</summary>
public enum SidePhase
{
    /// <summary>Pas de 2e fenêtre.</summary>
    None,
    /// <summary>Ouverture en cours (WebView2 qui démarre, 1er chargement) : la couverture reste devant.</summary>
    Opening,
    /// <summary>Chargement en cours après un changement de rôle ou d'exercice.</summary>
    Loading,
    /// <summary>Page chargée et affichée.</summary>
    Ready
}

/// <summary>État de la 2e fenêtre vu par la logique pure.</summary>
/// <param name="Loaded">Le dernier chargement a réussi (une page est bien là).</param>
public readonly record struct SideState(SidePhase Phase, string? Screen = null, SideRole Role = SideRole.None, string? ShownUrl = null, bool Loaded = false)
{
    public static SideState Closed => new(SidePhase.None);
}

public enum SideActionKind
{
    /// <summary>Rien à faire.</summary>
    Keep,
    /// <summary>Un chargement est en cours : sa fin refera le plan (jamais deux chargements à la fois).</summary>
    Wait,
    /// <summary>Fermer la 2e fenêtre (son écran redevient une couverture).</summary>
    Close,
    /// <summary>Ouvrir la 2e fenêtre (en fermant d'abord celle d'un autre écran s'il y en a une).</summary>
    Open,
    /// <summary>Même fenêtre : changer de rôle et/ou recharger la page.</summary>
    Switch
}

/// <summary>Décision pour la 2e fenêtre, avec sa raison (journal).</summary>
public sealed record SideDecision(SideActionKind Action, SideRole Role, string? Screen, string? Url, string Reason)
{
    /// <summary>Rôle à donner à la page principale : « work » seulement quand la 2e fenêtre montre déjà ce qu'il faut ; sinon tout dans la page.</summary>
    public string MainRole { get; init; } = "all";
}

/// <summary>
/// Machine à états de la 2e fenêtre : à partir du plan (<see cref="DualScreen.Plan"/>), de l'adresse voulue et de l'état de la fenêtre,
/// dit quoi faire. Invariants :
/// - au plus UNE 2e fenêtre, sur l'écran du plan, au rôle du plan ;
/// - jamais deux chargements à la fois (pendant un chargement : attendre, la fin du chargement refait le plan) ;
/// - la page principale ne range l'énoncé ou les outils « sur l'autre écran » (rôle « work ») que si l'autre écran les montre DÉJÀ
///   (fenêtre prête, au bon rôle, sur la bonne page) : sinon tout reste dans la page — l'élève n'est jamais sans documents ni outils.
/// </summary>
public static class SideWindowPlanner
{
    public static SideDecision Decide(DualPlan plan, string? wantedUrl, SideState side)
    {
        if (!plan.Split || plan.DocsScreen is null || wantedUrl is null || plan.Side == SideRole.None)
        {
            var why = !plan.Split ? "pas de 2e fenêtre (un seul écran ou regroupé)" : "pas d'exercice affiché";
            return new SideDecision(side.Phase == SidePhase.None ? SideActionKind.Keep : SideActionKind.Close, SideRole.None, null, null, why);
        }
        if (side.Phase == SidePhase.None)
            return new SideDecision(SideActionKind.Open, plan.Side, plan.DocsScreen, wantedUrl, "ouverture");
        if (!string.Equals(side.Screen, plan.DocsScreen, StringComparison.Ordinal))
            return new SideDecision(SideActionKind.Open, plan.Side, plan.DocsScreen, wantedUrl, $"changement d'écran ({side.Screen} -> {plan.DocsScreen})");
        if (side.Phase is SidePhase.Opening or SidePhase.Loading)
            return new SideDecision(SideActionKind.Wait, plan.Side, plan.DocsScreen, wantedUrl, "chargement en cours");
        if (!side.Loaded)
            return new SideDecision(SideActionKind.Switch, plan.Side, plan.DocsScreen, wantedUrl, "nouvel essai (dernier chargement échoué)");
        if (side.Role != plan.Side)
            return new SideDecision(SideActionKind.Switch, plan.Side, plan.DocsScreen, wantedUrl, $"rôle {DualScreen.RoleName(side.Role)} -> {DualScreen.RoleName(plan.Side)}");
        if (DualScreen.NeedsReload(side.ShownUrl, wantedUrl, plan.Side))
            return new SideDecision(SideActionKind.Switch, plan.Side, plan.DocsScreen, wantedUrl, "autre page");
        return new SideDecision(SideActionKind.Keep, plan.Side, plan.DocsScreen, wantedUrl, "à jour") { MainRole = "work" };
    }

    /// <summary>
    /// « Tout regrouper » / « Séparer » cliqué dans la page principale (même message « dualMerge » pour les deux boutons) : l'intention se
    /// lit dans ce que la page montre. Rangée en « work » (l'autre écran sert) : l'élève regroupe ; sinon il sépare. Avant, un simple
    /// basculement pouvait inverser l'intention quand l'état de la page et celui de l'app n'étaient plus d'accord (ouverture ratée,
    /// chargement en cours) : « Séparer » ne faisait rien, ou regroupait.
    /// </summary>
    public static bool MergedAfterClick(string mainRoleShown) => mainRoleShown == "work";
}

/// <summary>
/// Clavier de la 2e fenêtre (essai réel du 15/11/2026, 0.1.142) : en se chargeant, sa page (calculatrice ouverte d'office, onglet de
/// document) donne le focus à un champ, et WebView2 fait alors passer TOUTE la fenêtre au premier plan ; le verrou le tolère (on peut
/// cliquer dans l'énoncé) et les touches de l'élève partaient dans la copie au lieu de la question. Règle : une activation de la 2e
/// fenêtre peu après un chargement, sans clic ni demande (Alt+K → FocusPage), rend le clavier à la question.
/// </summary>
public static class SideFocusGuard
{
    /// <summary>Après l'ouverture ou un chargement de la 2e fenêtre, durée pendant laquelle une activation non demandée est annulée.</summary>
    public static readonly TimeSpan AfterLoad = TimeSpan.FromSeconds(5);
    /// <summary>Après une demande (Alt+K, « Brouillon »), durée pendant laquelle l'activation est voulue.</summary>
    public static readonly TimeSpan AfterRequest = TimeSpan.FromSeconds(2);

    /// <param name="now">Instant de l'activation.</param>
    /// <param name="loadedAt">Dernière ouverture ou fin de chargement de la 2e fenêtre (null : jamais).</param>
    /// <param name="requestedAt">Dernière demande de focus par l'app (null : jamais).</param>
    /// <param name="mouseDown">Un bouton de la souris est enfoncé : l'élève a cliqué dans la fenêtre.</param>
    public static bool ShouldReturnFocus(DateTime now, DateTime? loadedAt, DateTime? requestedAt, bool mouseDown)
    {
        if (mouseDown) return false;
        if (requestedAt is { } r && now - r >= TimeSpan.Zero && now - r < AfterRequest) return false;
        return loadedAt is { } l && now - l >= TimeSpan.Zero && now - l < AfterLoad;
    }
}
