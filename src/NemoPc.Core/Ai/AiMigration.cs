using System.Text;

namespace NemoPc.Core.Ai;

/// <summary>Une vérification d'un fournisseur : son nom, si elle a réussi, et ce qu'on peut en dire à l'élève.</summary>
public sealed record HealthStep(string Name, bool Ok, string Detail);

/// <summary>
/// « Est-ce que ça marche VRAIMENT ? » — avant de basculer sur un fournisseur, on lui pose une vraie question et on joint les vrais outils Nemo, au lieu de
/// supposer que la connexion suffit. Sert à la migration depuis l'ancien système et au bouton « Tester » des comptes.
/// </summary>
public static class AiHealthCheck
{
    public const string ModelStep = "Le modèle répond";
    public const string ToolsStep = "Les outils Nemo sont joignables";

    /// <summary>Les outils sans lesquels une session ne peut pas être construite.</summary>
    public static readonly string[] RequiredTools = ["prepare_full_session", "publish_session"];

    /// <summary>Chaque besoin, avec ce que dit l'élève et les noms acceptés (ancien OU nouveau : Nemo a regroupé ses outils, un renommage ne doit plus casser l'app).</summary>
    public static readonly (string Need, string[] Names)[] RequiredNeeds =
    [
        ("préparer une séance", ["prepare_full_session", "prepare"]),
        ("publier une séance", ["publish_session"]),
    ];

    public static async Task<IReadOnlyList<HealthStep>> RunAsync(ILlmClient client, ModelEffort choice, Func<CancellationToken, Task<IReadOnlyList<string>>> listNemoTools,
        Action<HealthStep>? report, CancellationToken ct)
    {
        var steps = new List<HealthStep>();
        void Done(HealthStep step)
        {
            steps.Add(step);
            report?.Invoke(step);
        }

        try
        {
            var answer = new StringBuilder();
            var request = new LlmRequest(choice.Model, choice.Effort, "Tu es un test de connexion.",
                [LlmMessage.User("Réponds uniquement par le mot : ok")], [], MaxTokens: 256);
            await foreach (var evt in client.StreamAsync(request, ct).ConfigureAwait(false))
                if (evt is TextDelta delta) answer.Append(delta.Text);
            Done(answer.Length > 0
                ? new HealthStep(ModelStep, true, $"{choice.Model} a répondu.")
                : new HealthStep(ModelStep, false, $"{choice.Model} n'a rien répondu."));
        }
        catch (LlmException ex)
        {
            Done(new HealthStep(ModelStep, false, ex.Message));
        }

        try
        {
            var tools = await listNemoTools(ct).ConfigureAwait(false);
            var missing = RequiredNeeds.Where(n => !n.Names.Any(tools.Contains)).Select(n => n.Need).ToList();
            Done(missing.Count == 0
                ? new HealthStep(ToolsStep, true, $"{tools.Count} outils disponibles.")
                : new HealthStep(ToolsStep, false, "Nemo ne sait pas encore " + string.Join(" ni ", missing) + " avec ce compte. Réessaie dans un moment ; si ça dure, mets Nemo PC à jour."));
        }
        catch (LlmException ex)
        {
            Done(new HealthStep(ToolsStep, false, ex.Message));
        }
        return steps;
    }

    public static bool AllOk(IEnumerable<HealthStep> steps) => steps.All(s => s.Ok);
}

/// <summary>
/// La migration de l'ancien système (ChatGPT dans son site, piloté par Nemo) vers le nouveau (OpenAI en natif, sans page). Tout est calculé ici, sans fenêtre :
/// le modèle de l'ancien réglage devient son équivalent, et les réglages basculent d'un seul coup — plus de pas à pas manuel où l'on peut se tromper.
/// L'ancien système reste en place comme repli : rien n'est supprimé.
/// </summary>
public static class ChatGptMigration
{
    /// <summary>L'équivalent natif du réglage « modèle ChatGPT » du site (default / smallest / thinking).</summary>
    /// <param name="catalog">Les modèles que l'abonnement propose maintenant (voir <see cref="ModelCatalogParser"/>) : l'équivalent est CHOISI dedans, jamais un nom écrit en dur qui n'existe peut-être plus.</param>
    public static ModelEffort MapModel(string? chatGptModel, IReadOnlyList<CatalogModel>? catalog = null)
    {
        var first = catalog is { Count: > 0 } ? catalog[0].Id : AiProviders.OpenAiInfo.DefaultModel;
        return chatGptModel switch
        {
            "smallest" => new ModelEffort(catalog is { Count: > 0 } ? ModelChoiceResolver.Smallest(catalog)?.Id ?? first : "gpt-5-mini", "low"),
            "thinking" => new ModelEffort(first, "high"),
            _ => new ModelEffort(first, AiProviders.OpenAiInfo.DefaultEffort)
        };
    }

    /// <summary>Bascule les réglages sur OpenAI : sessions construites en natif, modèle équivalent, et Phiby sur le même fournisseur.</summary>
    public static AiPrefs Apply(AiPrefs prefs, string? chatGptModel, AiAccount account, IReadOnlyList<CatalogModel>? catalog = null)
    {
        var choice = MapModel(chatGptModel, catalog);
        return prefs.WithAccount(account)
            .WithChoice(AiProviders.OpenAi, choice) with
        {
            SessionProvider = AiProviders.OpenAi,
            Phiby = prefs.Phiby with { Provider = AiProviders.OpenAi, Model = choice.Model, Effort = choice.Effort }
        };
    }

    /// <summary>Faut-il proposer la migration ? Oui tant que les sessions passent par le site (ChatGPT choisi ou non) et qu'aucun fournisseur natif ne les construit.</summary>
    public static bool ShouldOffer(AiPrefs prefs, string assistantId) =>
        string.IsNullOrEmpty(prefs.SessionProvider) && string.Equals(assistantId, AssistantIdChatGpt, StringComparison.OrdinalIgnoreCase);

    public const string AssistantIdChatGpt = "chatgpt";

    /// <summary>Remet les sessions sur le site de l'assistant (annule la bascule), sans toucher aux comptes.</summary>
    public static AiPrefs Revert(AiPrefs prefs) => prefs with { SessionProvider = "" };
}
