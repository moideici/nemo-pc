namespace NemoPc.Core.Ai;

public enum GenerationStage { Connecting, Reading, Writing, Checking, Publishing, Ready, Failed }

/// <summary>Où en est la génération, en une phrase pour l'élève (sans ouvrir de fenêtre) : déduit de l'outil que le modèle appelle.</summary>
public static class GenerationStages
{
    public static (GenerationStage Stage, string Text) Connecting => (GenerationStage.Connecting, "connexion à Nemo…");
    public static (GenerationStage Stage, string Text) Writing => (GenerationStage.Writing, "rédaction de ta séance…");
    public static (GenerationStage Stage, string Text) Ready => (GenerationStage.Ready, "prête");

    public static (GenerationStage Stage, string Text) FromTool(string tool, string? argumentsJson)
    {
        if (tool == "edit_session_draft")
            return PublishDetector.IsDryRun(argumentsJson) ? (GenerationStage.Checking, "vérification des corrections…") : (GenerationStage.Publishing, "publication de la séance vérifiée…");
        if (PublishDetector.IsPublishTool(tool))
            return PublishDetector.IsDryRun(argumentsJson) ? (GenerationStage.Checking, "vérification de la séance…") : (GenerationStage.Publishing, "publication…");
        if (tool == "prepare" || tool.StartsWith("prepare_", StringComparison.Ordinal)) return (GenerationStage.Reading, "lecture de tes cours et de tes erreurs…");
        if (tool.StartsWith("read_", StringComparison.Ordinal) || tool.StartsWith("search_", StringComparison.Ordinal) || tool.StartsWith("list_", StringComparison.Ordinal))
            return (GenerationStage.Reading, "lecture de tes cours…");
        if (tool == "get_format_doc") return (GenerationStage.Reading, "lecture des règles des exercices…");
        return (GenerationStage.Reading, "consultation de tes données…");
    }
}

/// <summary>Une génération de séance en cours, terminée ou échouée, telle que l'app la montre (accueil, barre des tâches).</summary>
public sealed record GenerationRun(string Id, string Title, DateTimeOffset StartedAt, GenerationStage Stage, string Text, string? Provider, string? Slot, bool Background,
    string? Url = null, BuildFailure? Failure = null, DateTimeOffset? EndedAt = null)
{
    public bool IsRunning => Stage is not (GenerationStage.Ready or GenerationStage.Failed);
}

/// <summary>
/// L'état visible de la génération : « en cours : lecture de tes cours… », « vérification… », « prête », ou l'échec en français avec ce qu'on peut faire.
/// Une seule source, lue par l'accueil et la barre des tâches (aucune fenêtre d'IA à ouvrir). Sûr entre fils (la génération tourne en arrière-plan).
/// </summary>
public sealed class GenerationStatusHub
{
    /// <summary>Une séance prête reste annoncée ce temps (puis l'accueil l'oublie).</summary>
    public static readonly TimeSpan FinishedVisibleFor = TimeSpan.FromHours(3);
    /// <summary>Un échec reste affiché moins longtemps : passé ce délai, la cause n'a plus d'intérêt (la séance suivante dira ce qu'il faut).</summary>
    public static readonly TimeSpan FailedVisibleFor = TimeSpan.FromMinutes(45);

    public static GenerationStatusHub Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, GenerationRun> _runs = new();
    private readonly Func<DateTimeOffset> _now;
    private int _next;

    public GenerationStatusHub(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.Now);

    public event Action? Changed;

    public string Begin(string title, string? slot, bool background, string? provider = null)
    {
        string id;
        lock (_gate)
        {
            id = $"g{++_next}";
            // Une nouvelle génération pour le même créneau remplace l'ancienne trace (un réessai ne laisse pas deux lignes).
            foreach (var old in _runs.Values.Where(r => !r.IsRunning && slot is not null && r.Slot == slot).Select(r => r.Id).ToList()) _runs.Remove(old);
            _runs[id] = new GenerationRun(id, title, _now(), GenerationStage.Connecting, GenerationStages.Connecting.Text, provider, slot, background);
        }
        Changed?.Invoke();
        return id;
    }

    public void Update(string id, GenerationStage stage, string text, string? provider = null)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(id, out var run) || !run.IsRunning) return;
            _runs[id] = run with { Stage = stage, Text = text, Provider = provider ?? run.Provider };
        }
        Changed?.Invoke();
    }

    public void Complete(string id, string? url)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(id, out var run)) return;
            _runs[id] = run with { Stage = GenerationStage.Ready, Text = GenerationStages.Ready.Text, Url = url, Failure = null, EndedAt = _now() };
        }
        Changed?.Invoke();
    }

    public void Fail(string id, BuildFailure failure)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(id, out var run)) return;
            _runs[id] = run with { Stage = GenerationStage.Failed, Text = failure.UserMessage, Failure = failure, EndedAt = _now() };
        }
        Changed?.Invoke();
    }

    /// <summary>La génération s'arrête sans bruit (annulée volontairement, séance finalement ouverte autrement) : plus rien à montrer.</summary>
    public void Dismiss(string id)
    {
        bool removed;
        lock (_gate) removed = _runs.Remove(id);
        if (removed) Changed?.Invoke();
    }

    /// <summary>Une séance vient de s'ouvrir par un autre chemin (le site de l'assistant, une reprise) : les échecs passés n'ont plus rien à dire.</summary>
    public void ClearFailed()
    {
        bool removed;
        lock (_gate) removed = _runs.Values.Where(r => r.Stage == GenerationStage.Failed).Select(r => r.Id).ToList() is { Count: > 0 } ids && ids.All(_runs.Remove);
        if (removed) Changed?.Invoke();
    }

    public GenerationRun? Get(string id)
    {
        lock (_gate) return _runs.TryGetValue(id, out var run) ? run : null;
    }

    /// <summary>Ce que l'accueil montre : la génération en cours (la plus récente), sinon la dernière terminée encore récente.</summary>
    public GenerationRun? Current
    {
        get
        {
            var now = _now();
            lock (_gate)
            {
                var running = _runs.Values.Where(r => r.IsRunning).OrderByDescending(r => r.StartedAt).FirstOrDefault();
                if (running is not null) return running;
                return _runs.Values.Where(r => r.EndedAt is { } end && now - end < (r.Stage == GenerationStage.Failed ? FailedVisibleFor : FinishedVisibleFor)).OrderByDescending(r => r.EndedAt).FirstOrDefault();
            }
        }
    }

    /// <summary>La ligne d'état : « Séance en préparation : lecture de tes cours… (OpenAI · 1 min 12) », « Ta séance est prête. », ou l'échec.</summary>
    public static string Line(GenerationRun run, DateTimeOffset now)
    {
        if (run.Stage == GenerationStage.Ready) return "Ta séance est prête.";
        if (run.Stage == GenerationStage.Failed) return run.Failure?.UserMessage ?? run.Text;
        var elapsed = now - run.StartedAt;
        var who = run.Provider is { Length: > 0 } p ? p + " · " : "";
        return $"Séance en préparation : {run.Text} ({who}{Elapsed(elapsed)})";
    }

    public static string Elapsed(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalMinutes < 1 ? $"{(int)span.TotalSeconds} s" : $"{(int)span.TotalMinutes} min {span.Seconds:00}";
    }
}
