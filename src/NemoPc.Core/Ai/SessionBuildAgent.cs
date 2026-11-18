namespace NemoPc.Core.Ai;

/// <summary>
/// La construction d'une session de révision par un fournisseur NATIF (sans le site de l'assistant) : le modèle reçoit la même demande que sur le site
/// (la commande <c>/nemo-prompt-…</c> adaptée en consigne écrite, voir <c>AssistantSite.Adapt</c>) et les mêmes outils du serveur Nemo par MCP ; il
/// appelle <c>prepare_…</c>, rédige les parties, puis publie. L'app détecte la publication comme avant (GET /api/exercises/recent).
/// </summary>
public static class SessionBuildAgent
{
    public const string SystemPrompt =
        "Tu es l'assistant de révision de Nemo, l'application d'un élève. Tu disposes des outils du serveur Nemo (cours, agenda, devoirs, notes, publication de séances). " +
        "Suis à la lettre la demande de l'élève et les consignes que renvoient les outils : elles décident du contenu, de la forme et de la durée de la séance. " +
        "Nemo ne voit que le TOUT PREMIER contenu publié : prépare tout, puis fais UN SEUL appel de publication à la fin. " +
        "N'écris pas la séance dans ta réponse : publie-la. Réponds en français, en une ou deux phrases quand tu as fini.";

    /// <summary>La tâche courte « repère mes contrôles » : rien à publier, elle se termine par <c>finish_exam_scan</c>.</summary>
    public const string ScanSystemPrompt =
        "Tu es l'assistant de révision de Nemo. Tu disposes des outils du serveur Nemo. Exécute exactement la tâche demandée avec ces outils, " +
        "sans rien publier, puis termine en une phrase en français.";

    public static bool IsScanDoneTool(string name) => name == "finish_exam_scan";

    /// <summary>Les outils de publication : si aucun n'a réussi quand le modèle s'arrête, rien n'a été construit.</summary>
    public static bool IsPublishTool(string name) => name.StartsWith("publish_", StringComparison.Ordinal);

    public sealed record Result(bool Published, string? Error);

    /// <summary>Le modèle s'arrête parfois en « attendant une confirmation » sans avoir publié (constaté : « s'est arrêté sans terminer sa tâche ») : on le relance.</summary>
    public const string PublishNudge = "Tu n'as rien publié. Ne pose pas de question : termine maintenant. Si besoin, appelle publish_session avec dryRun:true pour vérifier, puis fais UN SEUL appel de publication avec la séance complète. N'écris pas la séance dans ta réponse.";
    public const string ScanNudge = "Tu n'as pas terminé la tâche. Termine maintenant en appelant finish_exam_scan avec ce que tu as trouvé.";

    /// <summary>Combien de relances au plus quand le modèle s'arrête sans avoir fini.</summary>
    public const int MaxNudges = 2;

    /// <summary>Lance la construction. Ne lève jamais (sauf annulation) : l'échec est dans le résultat, pour que l'appelant retombe sur le site de l'assistant.</summary>
    public static async Task<Result> RunAsync(ILlmClient client, IToolSource nemoTools, ModelEffort choice, string prompt, Action<AgentEvent>? report, CancellationToken ct,
        string? system = null, Func<string, bool>? isDoneTool = null, string? nudge = null)
    {
        var published = false;
        isDoneTool ??= IsPublishTool;
        var history = new List<LlmMessage> { LlmMessage.User(prompt) };
        try
        {
            var loop = new AgentLoop(client, [nemoTools]);
            for (var round = 0; round <= MaxNudges && !published; round++)
            {
                if (round > 0) history.Add(LlmMessage.User(nudge ?? PublishNudge));
                await loop.RunAsync(choice.Model, choice.Effort, system ?? SystemPrompt, history, e =>
                {
                    if (e is AgentToolFinished { Ok: true } finished && isDoneTool(finished.Name)) published = true;
                    report?.Invoke(e);
                }, ct, maxTokens: 32000).ConfigureAwait(false);
            }
        }
        catch (LlmException ex)
        {
            return new Result(published, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Result(published, ex.Message);
        }
        return published ? new Result(true, null) : new Result(false, "Le modèle s'est arrêté sans terminer sa tâche.");
    }
}
