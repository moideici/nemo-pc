using System.Text;

namespace NemoPc.Core.Ai;

/// <summary>Ce qu'un outil renvoie au modèle : du texte, et éventuellement une image (capture d'écran) jointe au message suivant.</summary>
public sealed record ToolOutcome(string Text, bool IsError = false, ImagePart? Image = null);

/// <summary>Une source d'outils (outils du serveur Nemo par MCP, outils locaux de Phiby…). Les noms doivent être uniques d'une source à l'autre.</summary>
public interface IToolSource
{
    IReadOnlyList<LlmTool> Tools { get; }
    bool Owns(string toolName);
    Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct);
}

/// <summary>Une panne d'outil après laquelle continuer n'a pas de sens (serveur Nemo injoignable deux fois de suite…) : la boucle ne la transforme pas en simple « outil en erreur », elle la laisse remonter.</summary>
public sealed class FatalToolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Ce que l'interface (ou un test) voit passer pendant que l'agent travaille.</summary>
public abstract record AgentEvent;
public sealed record AgentText(string Text) : AgentEvent;
public sealed record AgentToolArgs(string Name, string Delta) : AgentEvent;
public sealed record AgentToolStarted(string Name, string ArgumentsJson) : AgentEvent;
/// <param name="ArgumentsJson">Les arguments de l'appel (pour savoir, par exemple, qu'une publication était un dryRun).</param>
/// <param name="FullText">Le résultat complet de l'outil (<paramref name="Summary"/> n'en garde que le début).</param>
public sealed record AgentToolFinished(string Name, bool Ok, string Summary, string? ArgumentsJson = null, string? FullText = null) : AgentEvent;
/// <summary>Un appel au modèle commence (un aller-retour de la boucle) ; <see cref="AgentModelFinished"/> dit s'il a abouti. Observés, jamais déduits.</summary>
public sealed record AgentModelStarted(string Model) : AgentEvent;
public sealed record AgentModelFinished(string Model, bool Ok) : AgentEvent;
public sealed record AgentFinished(bool Truncated, bool StepLimit) : AgentEvent;

/// <summary>
/// La boucle d'un agent : le modèle répond, demande des outils, on les exécute, on lui rend les résultats, et ainsi de suite jusqu'à une réponse
/// sans appel d'outil. Bornée (<see cref="MaxSteps"/>) : un modèle qui boucle ne doit jamais tourner (ni coûter) sans fin.
/// <paramref name="history"/> est complétée en place (réponses et résultats d'outils), pour continuer la conversation au tour suivant.
/// </summary>
public sealed class AgentLoop
{
    public const int MaxSteps = 10;

    private readonly ILlmClient _client;
    private readonly IReadOnlyList<IToolSource> _sources;

    public AgentLoop(ILlmClient client, IEnumerable<IToolSource> sources)
    {
        _client = client;
        _sources = sources.ToList();
    }

    public IReadOnlyList<LlmTool> AllTools => _sources.SelectMany(s => s.Tools).ToList();

    /// <param name="maxSteps">Borne des allers-retours (défaut <see cref="MaxSteps"/>) : une recherche web (chercher, ouvrir, lire, cliquer…) en demande davantage.</param>
    public async Task RunAsync(string model, string effort, string system, List<LlmMessage> history, Action<AgentEvent> report, CancellationToken ct, int maxTokens = 8192, int maxSteps = MaxSteps, Func<bool>? stop = null)
    {
        for (var step = 0; step < Math.Clamp(maxSteps, 1, 30); step++)
        {
            ct.ThrowIfCancellationRequested();
            // Relus à chaque tour : une case cochée ou décochée en cours de route change tout de suite ce que le modèle peut appeler.
            var request = new LlmRequest(model, effort, system, history.ToList(), AllTools, maxTokens);
            var text = new StringBuilder();
            var parts = new List<LlmPart>();
            var calls = new List<ToolCallPart>();
            var truncated = false;
            report(new AgentModelStarted(model));
            var modelOk = false;
            try
            {
                await foreach (var evt in _client.StreamAsync(request, ct).ConfigureAwait(false))
                {
                    switch (evt)
                    {
                        case TextDelta delta: text.Append(delta.Text); report(new AgentText(delta.Text)); break;
                        case ThinkingEvent thinking: parts.Add(thinking.Thinking); break;
                        case ToolArgsDelta args: report(new AgentToolArgs(args.Name, args.Delta)); break;
                        case ToolCallEvent call: calls.Add(call.Call); break;
                        case DoneEvent done: truncated = done.Truncated; break;
                    }
                }
                modelOk = true;
            }
            finally
            {
                report(new AgentModelFinished(model, modelOk));
            }
            if (text.Length > 0) parts.Add(new TextPart(text.ToString()));
            parts.AddRange(calls);
            if (parts.Count > 0) history.Add(LlmMessage.Assistant(parts));

            if (calls.Count == 0)
            {
                report(new AgentFinished(truncated, StepLimit: false));
                return;
            }

            var results = new List<LlmPart>();
            var images = new List<LlmPart>();
            foreach (var call in calls)
            {
                report(new AgentToolStarted(call.Name, call.ArgumentsJson));
                ToolOutcome outcome;
                try
                {
                    var source = _sources.FirstOrDefault(s => s.Owns(call.Name));
                    outcome = source is null
                        ? new ToolOutcome($"Outil inconnu : {call.Name}.", IsError: true)
                        : await source.CallAsync(call.Name, call.ArgumentsJson, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (FatalToolException)
                {
                    throw; // l'outil dit que continuer est inutile (serveur injoignable…) : l'appelant décide (reprise, abandon)
                }
                catch (Exception ex)
                {
                    // Un outil qui plante ne doit pas tuer la conversation : le modèle reçoit l'erreur et peut s'en expliquer.
                    outcome = new ToolOutcome("L'outil a échoué : " + ex.Message, IsError: true);
                }
                results.Add(new ToolResultPart(call.Id, call.Name, outcome.Text, outcome.IsError));
                if (outcome.Image is not null) images.Add(outcome.Image);
                report(new AgentToolFinished(call.Name, !outcome.IsError, Shorten(outcome.Text), call.ArgumentsJson, outcome.Text));
            }
            results.AddRange(images);
            history.Add(LlmMessage.User(results));
            // Le travail est fait (séance publiée) : pas d'appel de plus au modèle pour l'entendre le dire.
            if (stop?.Invoke() == true)
            {
                report(new AgentFinished(Truncated: false, StepLimit: false));
                return;
            }
        }
        report(new AgentFinished(Truncated: false, StepLimit: true));
    }

    private static string Shorten(string text)
    {
        var one = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return one.Length <= 160 ? one : one[..160] + "…";
    }
}

/// <summary>
/// Une source d'outils qu'on peut éteindre à chaud (la case « Cours Nemo » de Phiby) : éteinte, elle n'expose plus rien au modèle et refuse tout appel
/// qui arriverait quand même. L'état est relu à chaque tour de la boucle, donc un changement en cours de conversation compte tout de suite.
/// </summary>
public sealed class GatedToolSource(IToolSource inner, Func<bool> enabled) : IToolSource
{
    public IReadOnlyList<LlmTool> Tools => enabled() ? inner.Tools : [];
    public bool Owns(string toolName) => inner.Owns(toolName);

    public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) =>
        enabled()
            ? inner.CallAsync(toolName, argumentsJson, ct)
            : Task.FromResult(new ToolOutcome("L'élève n'a pas autorisé l'accès à ses cours Nemo. Dis-lui de cocher « Cours Nemo » en haut du panneau Phiby.", IsError: true));
}

/// <summary>Une source d'outils dont chaque appel réussi est signalé (<paramref name="called"/>) : sert à savoir que la conversation a lu un contenu
/// non fiable (document, écran, presse-papiers, cours) — voir <see cref="PhibyWebTools.NoteUntrustedContent"/>.</summary>
public sealed class ObservedToolSource(IToolSource inner, Action<string> called) : IToolSource
{
    public IReadOnlyList<LlmTool> Tools => inner.Tools;
    public bool Owns(string toolName) => inner.Owns(toolName);

    public async Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        var outcome = await inner.CallAsync(toolName, argumentsJson, ct).ConfigureAwait(false);
        if (!outcome.IsError) called(toolName);
        return outcome;
    }
}
