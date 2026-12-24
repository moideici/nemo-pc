namespace NemoPc.Core.Ai;

/// <summary>De quoi une génération de séance a échoué, au sens de « que faire ensuite » (réessayer le même fournisseur, passer au suivant, s'arrêter).</summary>
public enum BuildFailureKind
{
    Unknown,
    /// <summary>Aucun fournisseur natif connecté (rien à essayer).</summary>
    NoProvider,
    /// <summary>Clé refusée ou connexion expirée chez le fournisseur : il faut se reconnecter, réessayer ne sert à rien.</summary>
    Auth,
    /// <summary>Limite d'usage / quota épuisé pour longtemps : un autre compte ou fournisseur, ou plus tard.</summary>
    Quota,
    /// <summary>Trop de requêtes (429) : attendre un peu puis réessayer chez le même fournisseur.</summary>
    RateLimit,
    /// <summary>Panne passagère du fournisseur (forte demande, 503, réseau coupé).</summary>
    Transient,
    /// <summary>Le brief ou l'historique dépasse ce que le modèle accepte : on recommence en version réduite.</summary>
    ContextTooLarge,
    /// <summary>Le serveur Nemo ne répond pas (réseau coupé, 5xx, délai) : changer de modèle n'y change rien.</summary>
    NemoUnreachable,
    /// <summary>Le serveur Nemo refuse la connexion de l'app (jeton expiré ou révoqué).</summary>
    NemoAuth,
    /// <summary>Le modèle s'est arrêté sans publier, malgré les relances.</summary>
    ModelStopped,
    /// <summary>Le modèle a tourné en rond (limite d'allers-retours atteinte) sans publier.</summary>
    StepLimit,
    /// <summary>La publication a été refusée par la vérification du serveur et jamais corrigée.</summary>
    Refused,
    /// <summary>Aucune séance au bout du délai maximal de la génération (un fournisseur qui ne répond plus).</summary>
    TimedOut,
    /// <summary>Le budget d'appels à l'IA de cette séance est dépensé (<see cref="CallBudget"/>).</summary>
    Budget,
    /// <summary>Aucun fournisseur n'a pu terminer (dernier échec en détail).</summary>
    AllFailed
}

/// <summary>
/// Un échec de génération, classé : la décision de réessai (<see cref="BuildRetryPolicy"/>) et le message lisible pour l'élève en dépendent.
/// <see cref="Detail"/> = le texte technique (journal) ; <see cref="UserMessage"/> = la phrase française, avec l'action possible.
/// </summary>
public sealed record BuildFailure(BuildFailureKind Kind, string Detail, TimeSpan? RetryAfter = null)
{
    private static readonly string[] ContextMarkers =
    [
        "context length", "context_length", "context window", "maximum context", "prompt is too long", "too many tokens", "token limit",
        "request too large", "input is too long", "exceeds the maximum number of tokens", "input token count", "payload too large", "request entity too large",
        "trop volumineux"
    ];

    /// <summary>Message commençant par « Serveur Nemo » : l'erreur vient du serveur Nemo (MCP), pas du fournisseur d'IA.</summary>
    public static bool IsNemoMessage(string? message) => message is not null && message.StartsWith("Serveur Nemo", StringComparison.OrdinalIgnoreCase);

    public static BuildFailure From(Exception ex) => ex switch
    {
        LlmException llm => FromLlm(llm),
        CallBudgetExhaustedException => new BuildFailure(BuildFailureKind.Budget, ex.Message),
        _ => new BuildFailure(BuildFailureKind.Unknown, ex.Message)
    };

    public static BuildFailure FromLlm(LlmException ex)
    {
        var message = ex.Message;
        if (IsNemoMessage(message))
        {
            if (ex.AuthProblem || ex.Status is 401 or 403) return new BuildFailure(BuildFailureKind.NemoAuth, message);
            return new BuildFailure(BuildFailureKind.NemoUnreachable, message);
        }
        if (ex.Status == 413 || ContextMarkers.Any(m => message.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return new BuildFailure(BuildFailureKind.ContextTooLarge, message);
        if (ex.AuthProblem) return new BuildFailure(BuildFailureKind.Auth, message);
        if (message.Contains("usage limit", StringComparison.OrdinalIgnoreCase) || message.Contains("limite d'usage", StringComparison.OrdinalIgnoreCase))
            return new BuildFailure(BuildFailureKind.Quota, message, ex.RetryAfter);
        if (ex.Status == 429 || message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) || message.Contains("too many requests", StringComparison.OrdinalIgnoreCase)
            || message.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) || message.Contains("quota", StringComparison.OrdinalIgnoreCase))
            return ex.RetryAfter is { } wait && wait > TimeSpan.FromMinutes(5)
                ? new BuildFailure(BuildFailureKind.Quota, message, wait)
                : new BuildFailure(BuildFailureKind.RateLimit, message, ex.RetryAfter);
        if (ex.Status >= 500 || UsageLimit.IsTransient(message)) return new BuildFailure(BuildFailureKind.Transient, message);
        return new BuildFailure(BuildFailureKind.Unknown, message);
    }

    /// <summary>Classe un message d'erreur seul (sans exception), ex. celui d'un ancien résultat.</summary>
    public static BuildFailure FromError(string? error) =>
        string.IsNullOrWhiteSpace(error) ? new BuildFailure(BuildFailureKind.ModelStopped, "Le modèle n'a rien publié.") : FromLlm(new LlmException(error));

    /// <summary>La cause en quelques mots (« limite d'usage atteinte », « connexion refusée »…), pour une ligne de journal ou une bannière.</summary>
    public string Brief => Kind switch
    {
        BuildFailureKind.NoProvider => "aucune IA connectée",
        BuildFailureKind.Auth => "connexion refusée",
        BuildFailureKind.Quota => "limite d'usage atteinte",
        BuildFailureKind.RateLimit => "trop de demandes",
        BuildFailureKind.Transient => "indisponible",
        BuildFailureKind.ContextTooLarge => "brief trop volumineux",
        BuildFailureKind.NemoUnreachable => "serveur Nemo injoignable",
        BuildFailureKind.NemoAuth => "connexion à Nemo refusée",
        BuildFailureKind.ModelStopped => "s'est arrêté sans publier",
        BuildFailureKind.StepLimit => "a tourné en rond",
        BuildFailureKind.Refused => "séance refusée par la vérification",
        BuildFailureKind.TimedOut => "délai dépassé",
        BuildFailureKind.Budget => "trop d'essais",
        _ => Detail.Length > 140 ? Detail[..140] + "…" : Detail
    };

    /// <summary>L'échec est-il côté serveur Nemo (inutile de changer de fournisseur) ?</summary>
    public bool IsNemoSide => Kind is BuildFailureKind.NemoUnreachable or BuildFailureKind.NemoAuth;

    /// <summary>Passer à un autre fournisseur peut-il aider ?</summary>
    public bool OtherProviderMayHelp => !IsNemoSide && Kind != BuildFailureKind.NoProvider;

    /// <summary>La phrase pour l'élève : la cause en français, puis ce qu'il peut faire.</summary>
    public string UserMessage => Kind switch
    {
        BuildFailureKind.NoProvider => "Aucune IA n'est connectée à Nemo : connecte OpenAI, Claude (clé d'API) ou Gemini dans Réglages → IA et comptes pour que ta séance se prépare toute seule.",
        BuildFailureKind.Auth => "La connexion à ton IA est refusée (clé invalide ou compte à reconnecter) : reconnecte-la dans Réglages → IA et comptes.",
        BuildFailureKind.Quota => "La limite d'usage de ton IA est atteinte" + (RetryAfter is { } wait ? $" (elle revient dans {UsageLimit.Duration(wait)})" : "") + " : ajoute un autre compte dans Réglages → IA et comptes, ou réessaie plus tard.",
        BuildFailureKind.RateLimit => "Ton IA reçoit trop de demandes en ce moment : réessaie dans quelques minutes.",
        BuildFailureKind.Transient => "Ton IA est momentanément indisponible (forte demande ou réseau) : réessaie dans quelques minutes.",
        BuildFailureKind.ContextTooLarge => "Tes cours et ton historique sont trop volumineux pour ce modèle, même résumés : choisis un modèle à plus grande fenêtre dans Réglages → IA et comptes.",
        BuildFailureKind.NemoUnreachable => "Le serveur Nemo ne répond pas (réseau coupé ou serveur en panne) : la séance reprendra dès que la connexion revient.",
        BuildFailureKind.NemoAuth => "Nemo a refusé la connexion de l'app (jeton expiré) : reconnecte-toi dans « Profil et connexion ».",
        BuildFailureKind.ModelStopped => "L'IA s'est arrêtée sans publier ta séance, malgré plusieurs relances : réessaie, ou choisis un modèle plus puissant dans Réglages → IA et comptes.",
        BuildFailureKind.StepLimit => "L'IA a tourné en rond sans publier ta séance : réessaie, ou choisis un modèle plus puissant dans Réglages → IA et comptes.",
        BuildFailureKind.Refused => "Le serveur Nemo a refusé la séance écrite par l'IA (elle ne respectait pas les règles) : réessaie, ou choisis un modèle plus puissant dans Réglages → IA et comptes.",
        BuildFailureKind.TimedOut => "La préparation a pris trop de temps (plus de 30 minutes) sans aboutir : réessaie, ou choisis un modèle plus rapide dans Réglages → IA et comptes.",
        BuildFailureKind.Budget => "Trop d'essais pour cette séance : Nemo arrête de solliciter ton IA.",
        BuildFailureKind.AllFailed => "Aucune de tes IA n'a pu préparer la séance" + (string.IsNullOrWhiteSpace(Detail) ? "." : " : " + Detail),
        _ => "La préparation de ta séance a échoué" + (string.IsNullOrWhiteSpace(Detail) ? "." : " : " + Detail)
    };

    /// <summary>Où l'élève doit aller pour y remédier : « ia » (Réglages → IA et comptes), « profil » (Profil et connexion), « reessayer », ou null.</summary>
    public string? Remedy => Kind switch
    {
        BuildFailureKind.NoProvider or BuildFailureKind.Auth or BuildFailureKind.Quota or BuildFailureKind.ContextTooLarge or BuildFailureKind.ModelStopped
            or BuildFailureKind.StepLimit or BuildFailureKind.Refused => "ia",
        BuildFailureKind.NemoAuth => "profil",
        BuildFailureKind.RateLimit or BuildFailureKind.Transient or BuildFailureKind.NemoUnreachable or BuildFailureKind.TimedOut or BuildFailureKind.Budget or BuildFailureKind.AllFailed or BuildFailureKind.Unknown => "reessayer",
        _ => null
    };
}

/// <summary>Que faire après un échec : réessayer chez le même fournisseur (après <see cref="Delay"/>, éventuellement en version réduite), passer au suivant, ou tout arrêter.</summary>
public enum RetryAction { RetrySame, NextProvider, Abort }

public sealed record RetryDecision(RetryAction Action, TimeSpan Delay = default, bool Compact = false, string? Why = null);

/// <summary>
/// La règle des reprises, écrite une fois et testée : pannes passagères (3 essais, 6 s puis 15 s), limite de débit (on attend le délai annoncé,
/// 2 minutes au plus), brief trop gros (UN essai en version réduite), modèle arrêté sans publier (UN nouvel essai à neuf), serveur Nemo injoignable
/// (DNS invalide : arrêt immédiat ; autre panne réseau : 3 reprises espacées), connexion refusée (on passe au fournisseur suivant, ou on s'arrête si c'est Nemo qui refuse).
/// </summary>
public static class BuildRetryPolicy
{
    public static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromMinutes(2);

    /// <param name="triesAtProvider">Nombre d'essais déjà faits chez ce fournisseur (1 après le premier).</param>
    /// <param name="compactUsed">Un essai en version réduite a déjà eu lieu chez ce fournisseur.</param>
    public static RetryDecision Decide(BuildFailure failure, int triesAtProvider, bool compactUsed)
    {
        switch (failure.Kind)
        {
            case BuildFailureKind.ContextTooLarge:
                return compactUsed ? new RetryDecision(RetryAction.NextProvider, Why: "brief trop gros même réduit")
                    : new RetryDecision(RetryAction.RetrySame, TimeSpan.FromSeconds(2), Compact: true, Why: "brief trop gros : nouvel essai en version réduite");
            case BuildFailureKind.Transient:
                return triesAtProvider < 3
                    ? new RetryDecision(RetryAction.RetrySame, TimeSpan.FromSeconds(triesAtProvider == 1 ? 6 : 15), Why: "panne passagère")
                    : new RetryDecision(RetryAction.NextProvider, Why: "panne qui dure");
            case BuildFailureKind.RateLimit:
                if (triesAtProvider >= 3) return new RetryDecision(RetryAction.NextProvider, Why: "limite de débit qui dure");
                if (failure.RetryAfter is { } wait)
                    return wait <= MaxRateLimitWait
                        ? new RetryDecision(RetryAction.RetrySame, wait + TimeSpan.FromSeconds(1), Why: "limite de débit : attente annoncée par le fournisseur")
                        : new RetryDecision(RetryAction.NextProvider, Why: "limite de débit trop longue");
                return triesAtProvider < 2
                    ? new RetryDecision(RetryAction.RetrySame, TimeSpan.FromSeconds(20), Why: "limite de débit : attente de 20 s")
                    : new RetryDecision(RetryAction.NextProvider, Why: "limite de débit qui dure");
            case BuildFailureKind.ModelStopped:
            case BuildFailureKind.StepLimit:
                return triesAtProvider < 2
                    ? new RetryDecision(RetryAction.RetrySame, TimeSpan.FromSeconds(2), Why: "le modèle n'a pas publié : nouvel essai à neuf")
                    : new RetryDecision(RetryAction.NextProvider, Why: "le modèle n'a pas publié");
            case BuildFailureKind.Refused:
                return new RetryDecision(RetryAction.NextProvider, Why: "séance refusée après correction");
            case BuildFailureKind.NemoUnreachable:
                if (IsDnsFailure(failure.Detail)) return new RetryDecision(RetryAction.Abort, Why: "adresse du serveur Nemo introuvable");
                return triesAtProvider < 4
                    ? new RetryDecision(RetryAction.RetrySame, TimeSpan.FromSeconds(triesAtProvider switch { 1 => 5, 2 => 15, _ => 30 }), Why: "serveur Nemo injoignable")
                    : new RetryDecision(RetryAction.Abort, Why: "serveur Nemo toujours injoignable");
            case BuildFailureKind.Budget:
                return new RetryDecision(RetryAction.Abort, Why: "budget d'appels dépensé");
            case BuildFailureKind.NemoAuth:
                return new RetryDecision(RetryAction.Abort, Why: "connexion à Nemo refusée");
            default: // Auth, Quota, Unknown : un autre fournisseur peut réussir, pas celui-ci
                return new RetryDecision(RetryAction.NextProvider, Why: failure.Kind.ToString());
        }
    }

    private static bool IsDnsFailure(string detail) =>
        detail.Contains("Hôte inconnu", StringComparison.OrdinalIgnoreCase) ||
        detail.Contains("No such host is known", StringComparison.OrdinalIgnoreCase) ||
        detail.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase) ||
        detail.Contains("NameResolutionFailure", StringComparison.OrdinalIgnoreCase) ||
        detail.Contains("getaddrinfo failed", StringComparison.OrdinalIgnoreCase);
}
