namespace NemoPc.Core.Ai;

/// <summary>
/// La construction d'une session de révision par un fournisseur NATIF (sans le site de l'assistant) : le modèle reçoit la même demande que sur le site
/// (la commande <c>/nemo-prompt-…</c> adaptée en consigne écrite, voir <c>AssistantSite.Adapt</c>) et les mêmes outils du serveur Nemo par MCP ; il
/// appelle <c>prepare_…</c>, rédige les parties, vérifie par <c>publish_session</c> avec <c>dryRun:true</c> (qui liste TOUS les problèmes), corrige, puis
/// publie UNE fois. L'app détecte la publication comme avant (GET /api/exercises/recent) et, mieux, lit le lien dans la réponse de l'outil.
/// </summary>
public static class SessionBuildAgent
{
    public const string SystemPrompt =
        "Tu es l'assistant de révision de Nemo, l'application d'un élève. Tu disposes des outils du serveur Nemo (cours, agenda, devoirs, notes, publication de séances). " +
        "Suis à la lettre la demande de l'élève et les consignes que renvoient les outils : elles décident du contenu, de la forme et de la durée de la séance. " +
        "Personne ne répond à tes questions : travaille seul jusqu'au bout, sans demander de confirmation. " +
        "Méthode : 1) le brief prepare_… est joint à la demande : ne le rappelle pas (s'il n'est pas joint, appelle-le une fois) ; 2) rédige toute la séance ; 3) appelle publish_session directement, sans dryRun : " +
        "en cas de refus, rien n'est publié. Une consigne du brief ou d'un outil qui demande une vérification dryRun préalable ne s'applique pas ici. " +
        "Après un refus, UNE seule correction : appelle edit_session_draft avec toutes les corrections d'un coup (JSON Pointer vers les champs concernés, étape 1 = /items/0), ce qui republie le brouillon corrigé ; ne renvoie pas toute la séance. " +
        "Si aucun brouillon n'est disponible (publish_exercise, fiche), rappelle le même outil de publication corrigé. " +
        "Nemo ne voit que le TOUT PREMIER contenu publié : ne publie jamais deux fois. " + RedactionPolicy.Directive + " " +
        "N'écris pas la séance dans ta réponse : publie-la. Réponds en français, en une ou deux phrases quand tu as fini. " + LanguagePolicy.Directive;

    /// <summary>La tâche courte « repère mes contrôles » : rien à publier, elle se termine par <c>finish_exam_scan</c>.</summary>
    public const string ScanSystemPrompt =
        "Tu es l'assistant de révision de Nemo. Tu disposes des outils du serveur Nemo. Exécute exactement la tâche demandée avec ces outils, " +
        "sans rien publier, puis termine en une phrase en français. " + LanguagePolicy.Directive;

    /// <summary>Les outils Nemo gardés pour construire : attendre l'élève n'a pas de sens ici, et <c>generate</c> ferait écrire la séance une seconde fois par l'IA du serveur.</summary>
    public static bool AllowsTool(string name) => name is not ("wait_for_result" or "generate");

    public static bool IsScanDoneTool(string name) => name == "finish_exam_scan";

    /// <summary>Les outils de publication : si aucun n'a réussi quand le modèle s'arrête, rien n'a été construit. (Un dryRun réussi ne publie RIEN : voir <see cref="PublishDetector"/>.)</summary>
    public static bool IsPublishTool(string name) => PublishDetector.IsPublishTool(name);

    /// <param name="Published">La séance (ou la tâche de scan) est bien publiée.</param>
    /// <param name="Url">Le lien de la séance publiée, lu dans la réponse du serveur (null si la réponse n'en donnait pas, ou pour une tâche de scan).</param>
    /// <param name="Failure">L'échec classé (null si publié).</param>
    /// <param name="Nudges">Combien de relances le modèle a demandées.</param>
    public sealed record Result(bool Published, string? Error, string? Url = null, BuildFailure? Failure = null, int Nudges = 0, int Found = 0);

    /// <summary>Le modèle s'arrête parfois en « attendant une confirmation » sans avoir publié (constaté : « s'est arrêté sans terminer sa tâche ») : on le relance.</summary>
    public const string PublishNudge = "Tu n'as rien publié. Ne pose pas de question : termine maintenant avec UN SEUL appel publish_session et la séance complète. N'écris pas la séance dans ta réponse.";
    /// <summary>La vérification (dryRun) a PASSÉ mais rien n'est publié : il ne reste qu'à publier.</summary>
    public const string PublishAfterDryRunNudge = "La vérification (dryRun) est passée mais rien n'est publié : appelle edit_session_draft avec changes:[] et dryRun:false pour publier le brouillon déjà vérifié. Ne renvoie pas la séance entière.";
    /// <summary>La vérification a REFUSÉ la séance : corriger tout, puis publier.</summary>
    public const string FixRefusalNudge = "Ta séance a été refusée et rien n'est publié. Corrige TOUS les problèmes listés d'un coup avec edit_session_draft et des JSON Pointers ciblés, ce qui la publie (un publish_exercise refusé : rappelle publish_exercise corrigé). Ne pose pas de question.";
    /// <summary>La réponse du modèle a été coupée (trop longue) : une séance plus courte.</summary>
    public const string TruncatedNudge = "Ta dernière réponse a été coupée parce qu'elle était trop longue et rien n'est publié. Écris une séance plus compacte (moins d'étapes, énoncés plus courts) et publie-la maintenant avec UN SEUL appel publish_session.";
    public const string ScanNudge = "Tu n'as pas terminé la tâche. Termine maintenant en appelant finish_exam_scan avec ce que tu as trouvé.";

    /// <summary>Combien de relances au plus quand le modèle s'arrête sans avoir fini.</summary>
    public const int MaxNudges = 1;

    /// <summary>Allers-retours au plus par tour (brief, lectures de cours, vérification, corrections, publication) : large, mais borné — un modèle qui boucle ne tourne pas sans fin.</summary>
    public const int StepsPerRound = 30;

    /// <summary>Brief joint par l'app : appels au modèle au plus (publication, correction, une lecture et une relance).</summary>
    public const int MaxPreparedCalls = 4;

    /// <summary>Publications refusées au plus : le premier envoi et UNE correction.</summary>
    public const int MaxRefusals = 2;

    /// <summary>Lance la construction. Ne lève jamais (sauf annulation) : l'échec est dans le résultat, classé, pour que l'appelant décide (réessai, fournisseur suivant, site).</summary>
    public static async Task<Result> RunAsync(ILlmClient client, IToolSource nemoTools, ModelEffort choice, string prompt, Action<AgentEvent>? report, CancellationToken ct,
        string? system = null, Func<string, bool>? isDoneTool = null, string? nudge = null, BuildGuardOptions? guard = null, bool briefAttached = false)
    {
        var scan = isDoneTool is not null;
        isDoneTool ??= IsPublishTool;
        var guarded = new BuildToolGuard(briefAttached ? new WithoutBriefTools(nemoTools) : nemoTools, guard ?? new BuildGuardOptions(), note => report?.Invoke(new AgentNote(note)));
        var calls = 0;
        var maxCalls = briefAttached ? MaxPreparedCalls : int.MaxValue;
        var found = 0;
        var doneByTool = false;
        var truncated = false;
        var history = new List<LlmMessage> { LlmMessage.User(prompt) };
        var nudges = 0;
        try
        {
            var loop = new AgentLoop(client, [guarded]);
            for (var round = 0; round <= MaxNudges; round++)
            {
                if (calls >= maxCalls || guarded.Refusals >= MaxRefusals) break;
                if (round > 0)
                {
                    nudges++;
                    history.Add(LlmMessage.User(nudge ?? NudgeFor(scan, guarded, truncated)));
                    truncated = false;
                }
                await loop.RunAsync(choice.Model, choice.Effort, system ?? SystemPrompt, history, e =>
                {
                    if (e is AgentModelStarted) calls++;
                    if (e is AgentToolFinished { Ok: true } finished && scan && isDoneTool(finished.Name))
                    {
                        doneByTool = true;
                        found = FoundIn(finished.ArgumentsJson);
                    }
                    if (e is AgentFinished { Truncated: true }) truncated = true;
                    report?.Invoke(e);
                }, ct, maxTokens: 32000, maxSteps: StepsPerRound,
                    stop: () => scan ? doneByTool : guarded.Published || guarded.Refusals >= MaxRefusals || calls >= maxCalls).ConfigureAwait(false);
                if (scan ? doneByTool : guarded.Published) break;
            }
        }
        catch (OperationCanceledException) when (!scan && guarded.Published)
        {
            // Annulée juste après la publication (changement de fournisseur) : la séance existe, on la rend au lieu de la perdre.
            return new Result(true, null, guarded.PublishedUrl, null, nudges);
        }
        catch (LlmException ex)
        {
            return Finish(scan ? doneByTool : guarded.Published, guarded, BuildFailure.FromLlm(ex), ex.Message, nudges);
        }
        catch (FatalToolException ex)
        {
            return Finish(scan ? doneByTool : guarded.Published, guarded, guarded.FatalFailure ?? BuildFailure.FromLlm(new LlmException(ex.Message)), ex.Message, nudges);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Finish(scan ? doneByTool : guarded.Published, guarded, BuildFailure.From(ex), ex.Message, nudges);
        }
        var done = scan ? doneByTool : guarded.Published;
        if (done) return new Result(true, null, guarded.PublishedUrl, null, nudges, found);
        var kind = guarded.Refusals > 0 && !guarded.LastDryRunOk ? BuildFailureKind.Refused : BuildFailureKind.ModelStopped;
        return new Result(false, "Le modèle s'est arrêté sans terminer sa tâche.", null, new BuildFailure(kind, "Le modèle s'est arrêté sans terminer sa tâche."), nudges);
    }

    private static Result Finish(bool done, BuildToolGuard guard, BuildFailure failure, string message, int nudges) =>
        done ? new Result(true, null, guard.PublishedUrl, null, nudges) : new Result(false, message, null, failure, nudges);

    private static int FoundIn(string? argumentsJson)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(argumentsJson ?? "{}");
            return doc.RootElement.TryGetProperty("found", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.Number && f.TryGetInt32(out var n) ? Math.Max(0, n) : 0;
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
    }

    /// <summary>Le brief est déjà joint : les outils prepare_* ne sont plus proposés.</summary>
    private sealed class WithoutBriefTools(IToolSource inner) : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools => inner.Tools.Where(t => !t.Name.StartsWith("prepare", StringComparison.Ordinal)).ToList();
        public bool Owns(string toolName) => !toolName.StartsWith("prepare", StringComparison.Ordinal) && inner.Owns(toolName);
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) => inner.CallAsync(toolName, argumentsJson, ct);
    }

    /// <summary>La relance qui correspond à l'état : vérification passée, vérification refusée, réponse coupée, ou rien d'essayé.</summary>
    internal static string NudgeFor(bool scan, BuildToolGuard guard, bool truncated)
    {
        if (scan) return ScanNudge;
        if (truncated) return TruncatedNudge;
        if (guard.LastDryRunOk) return PublishAfterDryRunNudge;
        if (guard.Refusals > 0) return FixRefusalNudge;
        return PublishNudge;
    }
}

/// <summary>Une information de l'app (pas du modèle) à montrer dans le journal : un résultat réduit, une reprise…</summary>
public sealed record AgentNote(string Text) : AgentEvent;
