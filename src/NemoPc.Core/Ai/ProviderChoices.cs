namespace NemoPc.Core.Ai;

/// <summary>Ce que l'app sait d'un fournisseur natif au moment d'ouvrir le choix : son modèle, pourquoi il ne peut pas servir (null = prêt), et si un compte a déjà été ajouté.</summary>
public sealed record ProviderState(string Id, string Model, string? NotReadyReason, bool Configured)
{
    public bool Ready => NotReadyReason is null;
}

/// <summary>Une ligne du choix « Changer de fournisseur » (un fournisseur natif ou le site d'un assistant).</summary>
public sealed record ProviderOption(string Id, string Label, string? Model, bool IsSite, bool Ready, string? Reason, bool Current);

/// <summary>
/// QUELS fournisseurs proposer pendant qu'une séance se construit, et dans quel ordre. Pur : testé sans fenêtre.
/// Ordre : les fournisseurs prêts comme la chaîne de construction (celui des réglages d'abord, puis OpenAI, Claude, Gemini, NVIDIA), puis ceux qui ont un compte
/// mais ne servent pas maintenant (grisés, avec la raison), puis les sites. Un fournisseur jamais connecté n'est pas listé : « Connecter un autre compte » ferme le choix.
/// </summary>
public static class ProviderChoices
{
    public static IReadOnlyList<ProviderOption> Build(AiPrefs prefs, IReadOnlyList<ProviderState> natives, string? currentId, bool chatGptSite = true)
    {
        var byId = natives.ToDictionary(n => n.Id);
        bool IsReady(string id) => byId.TryGetValue(id, out var s) && s.Ready;
        var options = new List<ProviderOption>();
        foreach (var id in NativePolicy.Chain(prefs with { SiteOnly = false }, IsReady))
            options.Add(Native(byId[id], currentId));
        foreach (var id in NativePolicy.FallbackOrder.Concat(AiProviders.Natives.Select(p => p.Id)).Distinct())
            if (byId.TryGetValue(id, out var state) && !state.Ready && state.Configured) options.Add(Native(state, currentId));
        options.Add(Site(AiProviders.ClaudeWebInfo, currentId));
        if (chatGptSite) options.Add(Site(AiProviders.ChatGptWebInfo, currentId));
        return options;
    }

    private static ProviderOption Native(ProviderState state, string? currentId)
    {
        var info = AiProviders.FindOrDefault(state.Id);
        var label = NativePolicy.Short(state.Id);
        var model = ModelShort(info, state.Model);
        if (model.StartsWith(label + " ", StringComparison.OrdinalIgnoreCase)) model = model[(label.Length + 1)..]; // « Gemini » + « Gemini 2.5 Flash » → « 2.5 Flash »
        return new ProviderOption(state.Id, label, model, IsSite: false, state.Ready, state.NotReadyReason, state.Id == currentId);
    }

    private static ProviderOption Site(ProviderInfo info, string? currentId) => new(info.Id, info.Label, null, IsSite: true, Ready: true, null, info.Id == currentId);

    /// <summary>Le nom court du modèle : celui de la liste connue, sinon la fin de l'identifiant (« nvidia/nemotron-3.5-super » → « nemotron-3.5-super »).</summary>
    public static string ModelShort(ProviderInfo info, string model)
    {
        if (info.Models.FirstOrDefault(m => m.Id == model) is { } known) return known.Label;
        var slash = model.LastIndexOf('/');
        return slash >= 0 && slash < model.Length - 1 ? model[(slash + 1)..] : model;
    }

    /// <summary>« Toujours celui-ci » : le fournisseur natif devient celui des réglages (« Qui construit mes séances ? »). Un site ne se garde pas ici : prefs inchangées.</summary>
    public static AiPrefs Remember(AiPrefs prefs, string providerId) =>
        AiProviders.Find(providerId) is { IsNative: true } info ? (prefs with { SiteOnly = false, SessionProvider = info.Id }).Normalized() : prefs;
}

/// <summary>Une construction qu'on peut arrêter et dont on peut attendre l'arrêt réel (la construction native de l'app).</summary>
public interface IStoppableBuild
{
    /// <summary>Le résultat final ; annulé si la construction a été arrêtée avant de publier.</summary>
    Task<BuildOutcome> Completed { get; }
    /// <summary>Terminé quand plus rien ne tourne (plus d'appel au modèle ni au serveur).</summary>
    Task Stopped { get; }
    void Cancel();
}

public enum SwitchKind
{
    /// <summary>Tout est arrêté et rien n'est publié : on peut relancer avec l'autre fournisseur.</summary>
    Restart,
    /// <summary>Une séance a été publiée juste avant l'arrêt : on la garde, on ne relance rien (pas de doublon).</summary>
    AlreadyPublished
}

public sealed record SwitchDecision(SwitchKind Kind, string? Url);

/// <summary>Arrêter proprement la construction en cours avant d'en relancer une autre : jamais deux publications.</summary>
public static class ProviderSwitch
{
    public static readonly TimeSpan StopWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Annule, attend l'arrêt réel (au plus <paramref name="wait"/>), puis cherche une séance publiée entre-temps : dans le résultat de la construction, puis par
    /// <paramref name="probe"/> (le serveur : une publication partie juste avant l'annulation, dont la réponse n'est jamais revenue). Publiée = on ne relance pas.
    /// </summary>
    public static async Task<SwitchDecision> StopAsync(IStoppableBuild run, Func<Task<string?>>? probe = null, TimeSpan? wait = null)
    {
        run.Cancel();
        await Task.WhenAny(run.Stopped, Task.Delay(wait ?? StopWait)).ConfigureAwait(false);
        if (run.Completed.IsCompletedSuccessfully && run.Completed.Result is { Published: true } done) return new SwitchDecision(SwitchKind.AlreadyPublished, done.Url);
        if (probe is not null && await probe().ConfigureAwait(false) is { Length: > 0 } url) return new SwitchDecision(SwitchKind.AlreadyPublished, url);
        return new SwitchDecision(SwitchKind.Restart, null);
    }
}
