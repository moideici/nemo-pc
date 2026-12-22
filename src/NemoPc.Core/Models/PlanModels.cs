using System.Text.Json;
using System.Text.Json.Serialization;

namespace NemoPc.Core.Models;

/// <summary>Une session de révision prévue (voir GET /api/plan de nemo-https).</summary>
public sealed record PlanSession
{
    public string Id { get; init; } = "";
    public string Date { get; init; } = "";
    public string Start { get; init; } = "";
    public string End { get; init; } = "";
    public int Minutes { get; init; }
    public DateTimeOffset StartsAt { get; init; }
    public DateTimeOffset EndsAt { get; init; }
    /// <summary>Session des vacances (mode vacances de /planning : la journée est définie à la main, sans lien avec les cours).</summary>
    public bool Holiday { get; init; }
    /// <summary>Placée à la main (ou par une règle récurrente) plutôt que par l'algorithme.</summary>
    public bool Manual { get; init; }
    /// <summary>Nom donné à la session (« Vacances » par défaut pour une session de vacances).</summary>
    public string? Label { get; init; }
    /// <summary>Pourquoi elle est là : "manual", "after-lesson", "window-start", "after-break"… (absent d'un ancien serveur).</summary>
    public string? Reason { get; init; }
}

/// <summary>La fenêtre où des sessions peuvent avoir lieu ce jour-là (après le dernier cours + le trajet), "HH:mm" heure de Paris.</summary>
public sealed record PlanWindow
{
    public string Start { get; init; } = "";
    public string End { get; init; } = "";
}

public sealed record PlanDay
{
    public string Date { get; init; } = "";
    public int Weekday { get; init; }
    public bool SchoolDay { get; init; }
    public PlanWindow? Window { get; init; }
    public List<PlanSession> Sessions { get; init; } = new();
    /// <summary>Jour de vacances : le serveur y met les sessions du mode vacances (<see cref="PlanSession.Holiday"/>). Le jour n'a alors pas de « fenêtre après les cours » qui compte.</summary>
    public bool IsHoliday => Sessions.Any(s => s.Holiday);
}

public sealed record TimetableInfo
{
    public bool Used { get; init; }
    public bool Available { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? FetchedAt { get; init; }
    public string? LastError { get; init; }
    /// <summary>Âge du dernier emploi du temps en heures (absent sur un ancien serveur).</summary>
    public double? AgeHours { get; init; }
    public bool Stale { get; init; }
}

/// <summary>
/// Le planning renvoyé par le serveur. <see cref="Reliable"/> = faux quand on ne sait pas
/// vraiment quels jours ont cours : le client ne doit alors JAMAIS verrouiller le PC.
/// </summary>
public sealed record Plan
{
    public bool Reliable { get; init; }
    /// <summary>Pourquoi le planning n'est pas fiable ("timetable-stale", "timetable-unavailable", "timetable-failed-pause",
    /// "no-timetable") : absent d'un ancien serveur.</summary>
    public string? ReliableReason { get; init; }
    /// <summary>Phrase française à montrer à l'élève quand <see cref="Reliable"/> est faux (absente d'un ancien serveur).</summary>
    public string? ReliableMessage { get; init; }
    public DateTimeOffset GeneratedAt { get; init; }
    public TimetableInfo Timetable { get; init; } = new();
    public List<PlanDay> Days { get; init; } = new();

    public IEnumerable<PlanSession> AllSessions => Days.SelectMany(d => d.Sessions).Select(Scheduling.SessionDuration.Bounded).OrderBy(s => s.StartsAt);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    public static Plan Parse(string json) =>
        JsonSerializer.Deserialize<Plan>(json, Json) ?? throw new JsonException("Planning vide.");
}

/// <summary>Une liste algorithmique qui a des notions à revoir aujourd'hui (GET /api/review/today).</summary>
public sealed record ReviewList
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subject { get; init; } = "";
    public int Due { get; init; }
}

/// <summary>Ce qui est à revoir aujourd'hui (révision espacée, voir algoReview.js côté nemo-https).</summary>
public sealed record ReviewSummary
{
    public string Date { get; init; } = "";
    public int Due { get; init; }
    public List<ReviewList> Lists { get; init; } = new();
}

/// <summary>Résultat de POST /api/review/start : la série de révision prête.</summary>
public sealed record StartedReview
{
    public string ExerciseUrl { get; init; } = "";
    public int Questions { get; init; }
}

/// <summary>Résultat de POST /api/plan/start : de quoi afficher la session.</summary>
public sealed record StartedSession
{
    public string Kind { get; init; } = "";
    public string? Subject { get; init; }
    public string ExerciseId { get; init; } = "";
    public string ExerciseUrl { get; init; } = "";
    public int Minutes { get; init; }
    public int? Cards { get; init; }
}

/// <summary>Un exercice/parcours publié (par Claude, via le MCP nemo), tel que renvoyé par
/// GET /api/exercises/recent — sert à détecter qu'une session construite en conversation est prête.</summary>
public sealed record RecentExercise
{
    public string Id { get; init; } = "";
    public string ExerciseUrl { get; init; } = "";
    public string? Title { get; init; }
    public string? Subject { get; init; }
    public string? Type { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record RecentExercisesResponse
{
    public List<RecentExercise> Exercises { get; init; } = new();
}

/// <summary>Les plafonds internes du client, tels que corrigeables sur /planning (voir studyPlan.js
/// normalizeSettings côté nemo-https) — seuls les champs qui concernent nemo-pc, les autres réglages
/// (durée des sessions, plages libres…) ne servent qu'au planificateur serveur.</summary>
public sealed record PlanClientSettings
{
    public int WarnLeadMinutes { get; init; }
    public int MinRemainingToStartMinutes { get; init; }
    public int LockMaxDurationMinutes { get; init; }
    public int PlanTrustMaxAgeHours { get; init; }
    public int TimetableReliableMaxAgeHours { get; init; }

    /// <summary>L'interrupteur « Bloquer le PC pendant mes séances » (site, Moi et Planning) : LE réglage, le serveur décide. Faux si le
    /// serveur ne le dit pas : le verrou est facultatif et éteint par défaut (contrats §1).</summary>
    public bool LockEnabled { get; init; }

    /// <summary>Verrouillage suspendu jusqu'à cet instant (null = pas de pause). Voir <c>SchedulerOptions.PausedUntil</c>.</summary>
    public DateTimeOffset? PausedUntil { get; init; }
}

/// <summary>Résultat de GET /api/plan/config — seul <see cref="Settings"/> intéresse nemo-pc (les plages
/// indisponibles et sessions placées à la main sont déjà reflétées dans <see cref="Plan"/>).</summary>
public sealed record PlanConfig
{
    public PlanClientSettings Settings { get; init; } = new();
}

/// <summary>Demande « Commencer sur le PC » posée depuis /planning, remise UNE SEULE FOIS par POST /api/pc/sync
/// (le serveur la réclame atomiquement) — voir <c>RemoteStartPolicy</c>.</summary>
public sealed record RemoteStartRequest
{
    public string Id { get; init; } = "";
    /// <summary>Durée demandée (le PC la borne à 5–30 minutes, même si le serveur accepte davantage).</summary>
    public int Minutes { get; init; }
    /// <summary>Matière demandée (null = au choix de Claude).</summary>
    public string? Subject { get; init; }
    /// <summary>Vrai = avec verrou plein écran, faux = session libre (fenêtre ordinaire).</summary>
    public bool Lock { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
}

/// <summary>
/// Verrou PARTAGE entre plusieurs PC pour LA session en cours (planning commun, voir pcLink.js côté nemo-https) :
/// le premier PC à l'annoncer en devient le "leader" (construit l'exercice via Claude normalement, publie
/// <see cref="ExerciseUrl"/> une fois prêt) ; les autres PC pour la MÊME session sont "follower" (attendent cette
/// URL puis verrouillent directement dessus, sans reconstruire). <see cref="CompletedAt"/>, posé par N'IMPORTE
/// LEQUEL des PC dès que la session est terminée, libère tous les autres à leur prochain sync.
/// </summary>
public sealed record ActiveLockInfo
{
    public string SessionId { get; init; } = "";
    public string? ExerciseUrl { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    /// <summary>Vrai si CE PC (celui qui a fait l'appel) est le leader de ce verrou.</summary>
    public bool IsLeader { get; init; }
}

/// <summary>Résultat de POST /api/pc/sync : témoin de présence côté serveur, réglages du verrouillage à jour, et
/// éventuellement une demande de démarrage.</summary>
public sealed record PcSyncResponse
{
    public DateTimeOffset ServerTime { get; init; }
    public bool LockEnabled { get; init; }
    public DateTimeOffset? PausedUntil { get; init; }
    public RemoteStartRequest? Request { get; init; }
    /// <summary>Verrou partagé entre plusieurs PC (voir <see cref="ActiveLockInfo"/>) : null si aucun n'est actif.</summary>
    public ActiveLockInfo? ActiveLock { get; init; }
    /// <summary>Révision du planning du profil (incrémentée à chaque enregistrement) : un changement déclenche une relecture du planning
    /// (voir <see cref="NemoPc.Core.Scheduling.ConfigRevisions"/>). Null : serveur plus ancien.</summary>
    public long? PlanRev { get; init; }
    /// <summary>Dernière modification du mode concentration (horodatage du serveur) : même usage pour GET /api/focus/config.</summary>
    public string? FocusRev { get; init; }
}

/// <summary>Résultat de POST /api/pc/ack.</summary>
public sealed record PcAckResponse
{
    public bool Ok { get; init; }
}

/// <summary>Pourquoi on (re)construit une session avec Claude — détermine le texte du prompt pré-rempli
/// (voir <c>ClaudeBuildPrompt</c>, côté app).</summary>
public enum BuildReason
{
    /// <summary>Créneau programmé (verrou) : session complète en 5 parties.</summary>
    Scheduled,
    /// <summary>« Réviser maintenant » → « Session complète » : même structure que Scheduled, sans verrou.</summary>
    FreeNormal,
    /// <summary>Arrêt anticipé pendant un verrou → « Nouvelle série ».</summary>
    EarlyStopRestart,
    /// <summary>Session finie pendant un verrou → « Réitérer ».</summary>
    CompletionRestart,
    /// <summary>« Réviser maintenant » → « Revoir aujourd'hui ».</summary>
    ReviewToday,
    /// <summary>« Réviser maintenant » → « Approfondir ».</summary>
    DeepDive
}
