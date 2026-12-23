namespace NemoPc.Core.Ai;

/// <summary>
/// Un fournisseur (et son modèle) prêt à construire une séance. <paramref name="Stronger"/> : le modèle habituel de l'élève quand <paramref name="Choice"/> est le plus petit
/// (tâche de fond) — il prend la main si le petit modèle s'arrête sans publier ou voit sa séance refusée, au lieu de réessayer le même.
/// </summary>
public sealed record BuildAttempt(string ProviderId, string Label, ILlmClient Client, ModelEffort Choice, ModelEffort? Stronger = null);

/// <summary>Le résultat d'une construction native : séance publiée (avec son lien si la réponse du serveur en donnait un) ou échec classé.</summary>
public sealed record BuildOutcome(bool Published, string? Url, BuildFailure? Failure, string ProviderLabel, int Found = 0);

/// <summary>
/// La boucle de génération native, sans fenêtre : connexion au serveur Nemo (reprise si le réseau est coupé), puis chaque fournisseur à tour de rôle —
/// <c>prepare_*</c> par l'app → rédaction → <c>publish_session</c> → une correction au plus (voir <see cref="SessionBuildAgent"/>) — avec la règle de
/// reprise de <see cref="BuildRetryPolicy"/> (panne passagère, limite de débit, brief trop gros, modèle arrêté) et le changement de fournisseur seulement
/// quand il peut aider. Toute l'activité va dans <see cref="GenerationFeed"/> : jamais d'arrêt silencieux. Pur (le réseau et l'horloge sont injectés) : testé avec de faux modèles.
/// </summary>
public sealed class BuildOrchestrator
{
    private readonly IReadOnlyList<BuildAttempt> _attempts;
    private readonly Func<CancellationToken, Task<IToolSource>> _connect;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action? _changed;

    /// <summary>Un outil de publication refusé, avec le motif du serveur (raccourci) : pour le journal de l'app, sinon on ne sait jamais pourquoi.</summary>
    public event Action<string>? PublishRefused;
    private readonly Action<GenerationStage, string, string>? _progress;

    private readonly CallBudget _budget;

    public GenerationFeed Feed { get; }

    /// <param name="connect">Ouvre la session MCP du serveur Nemo (relancée après une panne du serveur).</param>
    /// <param name="progress">(étape, phrase, fournisseur) à chaque changement d'étape : de quoi montrer « lecture de tes cours… » sans fenêtre.</param>
    public BuildOrchestrator(IReadOnlyList<BuildAttempt> attempts, Func<CancellationToken, Task<IToolSource>> connect, GenerationFeed? feed = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Action? changed = null, Action<GenerationStage, string, string>? progress = null,
        CallBudget? budget = null)
    {
        _budget = budget ?? new CallBudget();
        _attempts = attempts;
        _connect = connect;
        Feed = feed ?? new GenerationFeed();
        _delay = delay ?? ((span, ct) => Task.Delay(span, ct));
        _changed = changed;
        _progress = progress;
    }

    /// <summary>Le fournisseur qui travaille en ce moment (pour l'affichage).</summary>
    public string ProviderLabel { get; private set; } = "";

    public async Task<BuildOutcome> RunAsync(string prompt, string? slot, bool scan, CancellationToken ct)
    {
        if (_attempts.Count == 0) return new BuildOutcome(false, null, new BuildFailure(BuildFailureKind.NoProvider, "Aucun fournisseur d'IA connecté."), "");
        ProviderLabel = _attempts[0].Label;
        var stage = GenerationStages.Connecting;
        void Report((GenerationStage Stage, string Text) next, string provider)
        {
            if (stage == next && ProviderLabel == provider) return;
            stage = next;
            _progress?.Invoke(next.Stage, next.Text, provider);
        }

        Report(GenerationStages.Connecting, ProviderLabel);
        _changed?.Invoke();
        IToolSource tools;
        try
        {
            tools = await ConnectWithRetryAsync(ct).ConfigureAwait(false);
        }
        catch (BuildAbortedException ex)
        {
            return new BuildOutcome(false, null, ex.Failure, ProviderLabel);
        }
        Feed.Note(FeedKind.Ok, "Serveur Nemo connecté");

        // Le brief est lu par l'app, une fois pour tous les essais : aucun appel au modèle.
        PreparedBrief? brief = null;
        if (!scan)
        {
            Report(GenerationStages.FromTool("prepare_", null), ProviderLabel);
            brief = await PreparedBrief.LoadAsync(tools, prompt, ct).ConfigureAwait(false);
            Feed.Note(brief is null ? FeedKind.Info : FeedKind.Ok, brief is null ? "Brief non joint : le modèle le demandera" : "Brief préparé par l'app");
        }

        var failures = new List<(string Label, BuildFailure Failure)>();
        for (var i = 0; i < _attempts.Count; i++)
        {
            var attempt = _attempts[i];
            ProviderLabel = attempt.Label;
            var tries = 0;
            var compact = false;
            var compactUsed = false;
            var choice = attempt.Choice;
            while (true)
            {
                tries++;
                Feed.Note(FeedKind.Info, $"{attempt.Label} · {choice.Model} · effort {choice.Effort}{(tries > 1 ? $" · essai {tries}" : "")}{(compact ? " · version réduite" : "")}");
                Report(GenerationStages.FromTool("prepare_", null), attempt.Label);
                _changed?.Invoke();
                var result = await SessionBuildAgent.RunAsync(_budget.Limit(attempt.Client), tools, choice, brief?.AttachTo(prompt, compact) ?? prompt,
                    e =>
                    {
                        var changed = Feed.Add(e);
                        if (e is AgentToolFinished { Ok: false } r && (PublishDetector.IsPublishTool(r.Name) || r.Name.StartsWith("edit_session", StringComparison.Ordinal)))
                        {
                            var why = (r.FullText ?? r.Summary).ReplaceLineEndings(" ");
                            PublishRefused?.Invoke($"{r.Name} : {(why.Length > 600 ? why[..600] : why)}");
                        }
                        switch (e)
                        {
                            case AgentToolStarted s: Report(GenerationStages.FromTool(s.Name, s.ArgumentsJson), attempt.Label); break;
                            case AgentText when stage.Stage is not (GenerationStage.Publishing or GenerationStage.Checking): Report(GenerationStages.Writing, attempt.Label); break;
                            case AgentToolFinished { Ok: false } f when PublishDetector.IsPublishTool(f.Name) && PublishDetector.IsDryRun(f.ArgumentsJson): Report((GenerationStage.Writing, "correction de la séance…"), attempt.Label); break;
                        }
                        if (changed) _changed?.Invoke(); // pas un rendu par fragment de texte : seulement quand une action commence ou finit
                    }, ct,
                    scan ? SessionBuildAgent.ScanSystemPrompt : null, scan ? SessionBuildAgent.IsScanDoneTool : null,
                    scan ? SessionBuildAgent.ScanNudge : null, new BuildGuardOptions(scan ? null : slot, Compact: compact, EnableDraftEdits: !scan, RedactionAsked: RedactionPolicy.AskedExplicitly(prompt)), briefAttached: brief is not null).ConfigureAwait(false);

                if (result.Published)
                {
                    Feed.Note(FeedKind.Ok, scan ? "Tâche terminée" : "Séance publiée");
                    _changed?.Invoke();
                    return new BuildOutcome(true, result.Url, null, attempt.Label, result.Found);
                }

                var failure = result.Failure ?? BuildFailure.FromError(result.Error);
                Feed.Note(FeedKind.Fail, $"{attempt.Label} : {Short(failure)}");
                var decision = BuildRetryPolicy.Decide(failure, tries, compactUsed);
                if (decision.Action == RetryAction.Abort)
                {
                    Feed.Note(FeedKind.Fail, failure.UserMessage);
                    _changed?.Invoke();
                    return new BuildOutcome(false, null, failure, attempt.Label);
                }
                if (decision.Action == RetryAction.NextProvider)
                {
                    failures.Add((attempt.Label, failure));
                    if (i + 1 < _attempts.Count) Feed.Note(FeedKind.Switch, $"Bascule sur {_attempts[i + 1].Label} ({decision.Why})");
                    _changed?.Invoke();
                    break;
                }
                compact |= decision.Compact;
                compactUsed |= decision.Compact;
                if (attempt.Stronger is { } stronger && stronger != choice && failure.Kind is BuildFailureKind.ModelStopped or BuildFailureKind.StepLimit)
                {
                    choice = stronger;
                    Feed.Note(FeedKind.Switch, $"{attempt.Label} : le petit modèle n'a pas publié, passage au modèle habituel ({stronger.Model})");
                }
                Feed.Note(FeedKind.Switch, $"{attempt.Label} : {decision.Why} — nouvel essai dans {(int)Math.Ceiling(decision.Delay.TotalSeconds)} s");
                _changed?.Invoke();
                await _delay(decision.Delay, ct).ConfigureAwait(false);
                if (failure.IsNemoSide)
                {
                    try { tools = await ConnectWithRetryAsync(ct).ConfigureAwait(false); }
                    catch (BuildAbortedException ex) { return new BuildOutcome(false, null, ex.Failure, attempt.Label); }
                }
            }
        }

        var summary = failures.Count == 1 ? failures[0].Failure : new BuildFailure(BuildFailureKind.AllFailed, string.Join(" ; ", failures.Select(f => $"{f.Label} : {Short(f.Failure)}")));
        Feed.Note(FeedKind.Fail, "Tous les fournisseurs ont échoué : " + string.Join(" ; ", failures.Select(f => $"{f.Label} ({Short(f.Failure)})")));
        _changed?.Invoke();
        return new BuildOutcome(false, null, summary, ProviderLabel);
    }

    /// <summary>Connexion au serveur Nemo, reprise quand il est injoignable (réseau coupé, 5xx) ; un refus d'authentification arrête tout (aucun modèle n'y changera rien).</summary>
    private async Task<IToolSource> ConnectWithRetryAsync(CancellationToken ct)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await _connect(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = ex is LlmException llm && BuildFailure.IsNemoMessage(llm.Message) ? BuildFailure.FromLlm(llm) : new BuildFailure(BuildFailureKind.NemoUnreachable, ex.Message);
                Feed.Note(FeedKind.Fail, failure.Brief);
                var decision = BuildRetryPolicy.Decide(failure, tries, compactUsed: false);
                if (decision.Action != RetryAction.RetrySame)
                {
                    Feed.Note(FeedKind.Fail, failure.UserMessage);
                    _changed?.Invoke();
                    throw new BuildAbortedException(failure);
                }
                Feed.Note(FeedKind.Switch, $"Serveur Nemo injoignable — nouvel essai dans {(int)Math.Ceiling(decision.Delay.TotalSeconds)} s");
                _changed?.Invoke();
                await _delay(decision.Delay, ct).ConfigureAwait(false);
            }
        }
    }

    private static string Short(BuildFailure failure) => failure.Brief;

    private sealed class BuildAbortedException(BuildFailure failure) : Exception(failure.Detail)
    {
        public BuildFailure Failure { get; } = failure;
    }
}
