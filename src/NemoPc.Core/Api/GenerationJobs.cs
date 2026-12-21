using System.Text.Json;
using NemoPc.Core.Ai;

namespace NemoPc.Core.Api;

/// <summary>Un travail de génération en arrière-plan du serveur (contrat §3 de docs/contrats-2026-12.md).</summary>
public sealed record GenerationJob(string Id, string Status, string Stage, int Done, int Total, string? ExerciseUrl, string? ErrorCode, string? ErrorMessage, int RetryAfterMs)
{
    public bool IsActive => Status is "queued" or "running" or "cancel_requested";

    /// <summary>Lit <c>{ job }</c> (ou le travail seul). Illisible ou sans identifiant : null, jamais une exception.</summary>
    public static GenerationJob? Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (element.TryGetProperty("job", out var inner)) return inner.ValueKind == JsonValueKind.Object ? Parse(inner) : null;
        if (Str(element, "id") is not { Length: > 0 } id || Str(element, "status") is not { Length: > 0 } status) return null;
        string? code = null, message = null;
        if (element.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object) { code = Str(error, "code"); message = Str(error, "message"); }
        return new GenerationJob(id, status, Str(element, "stage") ?? "", Int(element, "done"), Int(element, "total"), Str(element, "exerciseUrl"), code, message, Int(element, "retryAfterMs"));
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Max(n, 0) : 0;
}

/// <summary>Le serveur sait-il suivre les générations en arrière-plan ? Une route absente (404, 405, 501) ou une page qui n'est pas du JSON : non, l'app garde l'ancien chemin.</summary>
public enum JobsSupport { Unknown, Available, Unavailable }

public sealed record JobsProbe(JobsSupport Support, GenerationJob? Job);

public interface IGenerationJobsApi
{
    /// <summary><c>GET /api/generation/jobs?active=1</c>.</summary>
    Task<JobsProbe> GetActiveGenerationJobAsync(CancellationToken ct = default);
    /// <summary><c>GET /api/generation/jobs/:id</c> ; null si le travail est inconnu (404).</summary>
    Task<GenerationJob?> GetGenerationJobAsync(string id, CancellationToken ct = default);
}

/// <summary>
/// Le suivi du travail de génération du serveur, derrière une DÉTECTION : tant que le serveur répond 404 sur <c>/api/generation/jobs</c> (ou autre chose que du JSON),
/// <see cref="UseLegacyPath"/> est vrai et rien d'autre ne change. Sinon l'avancement du travail actif (étape, « 2/5 », séance prête ou échec) rejoint la ligne d'état de l'accueil
/// (<see cref="GenerationStatusHub"/>). Jamais d'exception : un réseau en panne laisse l'état tel quel.
/// </summary>
public sealed class GenerationJobTracker
{
    public static readonly TimeSpan MinPoll = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxPoll = TimeSpan.FromSeconds(30);
    /// <summary>Un serveur sans la route est revérifié rarement (il se met à jour de temps en temps).</summary>
    public static readonly TimeSpan RecheckUnavailable = TimeSpan.FromHours(6);

    private readonly IGenerationJobsApi _api;
    private readonly GenerationStatusHub _hub;
    private readonly Func<DateTimeOffset> _now;
    private string? _jobId;
    private string? _runId;
    private DateTimeOffset _unavailableSince;

    public GenerationJobTracker(IGenerationJobsApi api, GenerationStatusHub hub, Func<DateTimeOffset>? now = null)
    {
        _api = api;
        _hub = hub;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    public JobsSupport Support { get; private set; }
    public bool UseLegacyPath => Support == JobsSupport.Unavailable;

    /// <summary>Une vérification maintenant ? Pas tant que le serveur a dit « route absente » depuis moins de <see cref="RecheckUnavailable"/>.</summary>
    public bool ShouldPoll => Support != JobsSupport.Unavailable || _now() - _unavailableSince >= RecheckUnavailable;

    /// <summary>Un tour de suivi. Rend le délai avant le prochain tour tant qu'un travail est actif, sinon null (rien à suivre de près).</summary>
    public async Task<TimeSpan?> PollAsync(CancellationToken ct = default)
    {
        if (!ShouldPoll) return null;
        try
        {
            var probe = await _api.GetActiveGenerationJobAsync(ct).ConfigureAwait(false);
            if (probe.Support == JobsSupport.Unavailable) { MarkUnavailable(); return null; }
            Support = JobsSupport.Available;
            var job = probe.Job;
            // Plus de travail actif mais un suivi en cours : on lit son état final (prête, échec, annulée).
            if (job is null && _jobId is not null) job = await _api.GetGenerationJobAsync(_jobId, ct).ConfigureAwait(false);
            if (job is null) { Forget(); return null; }
            Apply(job);
            return job.IsActive ? TimeSpan.FromMilliseconds(Math.Clamp(job.RetryAfterMs, (int)MinPoll.TotalMilliseconds, (int)MaxPoll.TotalMilliseconds)) : null;
        }
        catch (Exception ex) when (ex is NemoApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return null; // serveur injoignable : l'état affiché reste tel quel
        }
    }

    private void MarkUnavailable()
    {
        Support = JobsSupport.Unavailable;
        _unavailableSince = _now();
        Forget();
    }

    private void Forget()
    {
        if (_runId is not null) _hub.Dismiss(_runId);
        _runId = null;
        _jobId = null;
    }

    private void Apply(GenerationJob job)
    {
        if (_jobId != job.Id)
        {
            if (_runId is not null) _hub.Dismiss(_runId);
            _jobId = job.Id;
            _runId = _hub.Begin("Séance en arrière-plan", null, background: true, provider: null);
        }
        switch (job.Status)
        {
            case "succeeded":
                _hub.Complete(_runId!, job.ExerciseUrl);
                _jobId = null; // terminé : la ligne reste affichée, plus rien à suivre
                _runId = null;
                break;
            case "failed":
                _hub.Fail(_runId!, FailureOf(job));
                _jobId = null;
                _runId = null;
                break;
            case "cancelled":
                Forget();
                break;
            default:
                var (stage, text) = StageText(job);
                _hub.Update(_runId!, stage, text);
                break;
        }
    }

    public static (GenerationStage Stage, string Text) StageText(GenerationJob job)
    {
        var progress = job.Total > 0 ? $" ({Math.Min(job.Done, job.Total)}/{job.Total})" : "";
        if (job.Status == "cancel_requested") return (GenerationStage.Connecting, "arrêt en cours…");
        return job.Stage switch
        {
            "cours" => (GenerationStage.Reading, "lecture de tes cours…"),
            "redaction" => (GenerationStage.Writing, "rédaction de ta séance…" + progress),
            "verification" => (GenerationStage.Checking, "vérification…" + progress),
            "complement" => (GenerationStage.Writing, "ajout de ce qui manque…" + progress),
            "publication" => (GenerationStage.Publishing, "publication…"),
            _ => (GenerationStage.Connecting, "en attente…")
        };
    }

    /// <summary>Les codes d'erreur du contrat §3 ; tout autre code devient « internal ».</summary>
    public static readonly IReadOnlyList<string> ErrorCodes = ["quota", "busy", "quality", "provider", "timeout", "cancelled", "internal"];

    public static string NormalizeCode(string? code) => ErrorCodes.FirstOrDefault(c => string.Equals(c, code?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "internal";

    /// <summary>Une phrase courte par code, en français.</summary>
    public static string ShortSentence(string? code) => NormalizeCode(code) switch
    {
        "quota" => "Tu as atteint ta limite de séances pour le moment.",
        "busy" => "Une séance est déjà en préparation.",
        "quality" => "La séance n'a pas passé la vérification.",
        "provider" => "L'IA du serveur ne répond pas.",
        "timeout" => "La préparation a pris trop de temps.",
        "cancelled" => "La préparation a été arrêtée.",
        _ => "Le serveur a rencontré un problème."
    };

    public static BuildFailure FailureOf(GenerationJob job) => new(BuildFailureKind.Unknown, ShortSentence(job.ErrorCode));
}
