namespace NemoPc.Core.Ai;

/// <summary>
/// Une conversation avec Phiby : l'historique, les outils, et la boucle de l'agent. Un échec en cours de route (réseau, clé refusée…) ne laisse jamais
/// l'historique à moitié écrit : on revient à l'état d'avant la question, pour pouvoir la reposer. L'historique est élagué pour ne pas grossir sans fin :
/// seules les deux dernières images (captures) sont gardées, et les plus vieux échanges tombent quand il devient trop long.
/// </summary>
public sealed class PhibyChat
{
    public const int KeptImages = 2;
    public const int MaxHistoryChars = 160_000;

    private readonly IReadOnlyList<IToolSource> _sources;
    private readonly List<LlmMessage> _history = [];

    public PhibyChat(IEnumerable<IToolSource> sources) => _sources = sources.ToList();

    public IReadOnlyList<LlmMessage> History => _history;

    public void Reset() => _history.Clear();

    /// <param name="subject">La matière de l'échange, si on la connaît : en cours de langue vivante la réponse n'est pas forcée en français.</param>
    public async Task AskAsync(ILlmClient client, ModelEffort choice, string system, string question, Action<AgentEvent> report, CancellationToken ct, int maxSteps = AgentLoop.MaxSteps, string? subject = null)
    {
        var before = _history.Count;
        _history.Add(LlmMessage.User(question));
        try
        {
            var loop = new AgentLoop(client, _sources);
            await loop.RunAsync(choice.Model, choice.Effort, system, _history, report, ct, maxTokens: 8192, maxSteps: maxSteps).ConfigureAwait(false);
            // Réponse détectée comme non française : redemandée UNE fois (jamais en cours de langue vivante, ni pour une réponse sans texte).
            if (LanguagePolicy.Problem(LastReplyText(_history), subject) is not null)
            {
                _history.Add(LlmMessage.User(LanguagePolicy.RedoInFrench));
                await loop.RunAsync(choice.Model, choice.Effort, system, _history, report, ct, maxTokens: 8192, maxSteps: 3).ConfigureAwait(false);
            }
        }
        catch
        {
            _history.RemoveRange(before, _history.Count - before);
            throw;
        }
        Prune(_history);
    }

    private static string LastReplyText(List<LlmMessage> history) =>
        history.Count > 0 && history[^1].Role == LlmRole.Assistant ? string.Concat(history[^1].Parts.OfType<TextPart>().Select(p => p.Text)) : "";

    /// <summary>Garde les deux dernières images, puis retire les plus anciens échanges tant que l'historique dépasse la limite.</summary>
    internal static void Prune(List<LlmMessage> history)
    {
        var seen = 0;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var message = history[i];
            if (!message.Parts.Any(p => p is ImagePart)) continue;
            var parts = new List<LlmPart>();
            foreach (var part in message.Parts)
            {
                if (part is ImagePart && ++seen > KeptImages) parts.Add(new TextPart("[ancienne capture retirée]"));
                else parts.Add(part);
            }
            history[i] = message with { Parts = parts };
        }

        while (history.Count > 2 && Size(history) > MaxHistoryChars)
        {
            // On repart d'une vraie question de l'élève (texte seul) pour ne jamais séparer un appel d'outil de son résultat.
            var next = history.FindIndex(1, m => m.Role == LlmRole.User && m.Parts.All(p => p is TextPart));
            if (next < 0) break;
            history.RemoveRange(0, next);
        }
    }

    private static int Size(List<LlmMessage> history) => history.Sum(m => m.Parts.Sum(p => p switch
    {
        TextPart t => t.Text.Length,
        ToolResultPart r => r.Text.Length,
        ToolCallPart c => c.ArgumentsJson.Length,
        _ => 0
    }));
}
