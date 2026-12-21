namespace NemoPc.Core.Ai;

public enum AdviceKind
{
    /// <summary>Rien à dire : un fournisseur natif est prêt (ou l'élève a choisi le site en connaissance de cause).</summary>
    None,
    /// <summary>Aucun fournisseur natif connecté : les séances passent par le site de l'assistant, qui peut échouer sans bruit.</summary>
    NoProvider,
    /// <summary>Le fournisseur choisi n'est plus connecté : un autre le remplace.</summary>
    ChosenNotReady
}

public sealed record NativeAdvice(AdviceKind Kind, string Title, string Text);

/// <summary>
/// QUI construit les séances. Depuis le 24/11/2026 le fournisseur natif est le chemin PAR DÉFAUT pour tout (séance programmée, pré-construction,
/// verrou, « revoir aujourd'hui », contrôles) : le site de l'assistant, piloté dans une page, n'est que le dernier repli (« commande absente »,
/// outils refusés par les réglages de permissions de Claude, séance écrite mais jamais publiée…). Pur : testé sans réseau ni fenêtre.
/// </summary>
public static class NativePolicy
{
    /// <summary>L'ordre de repli entre fournisseurs : OpenAI, puis Claude (clé), puis Gemini, puis NVIDIA en tout dernier recours. Un fournisseur sans clé n'est jamais « prêt » : NVIDIA reste absent tant qu'on ne lui en donne pas.</summary>
    public static readonly string[] FallbackOrder = [AiProviders.OpenAi, AiProviders.ClaudeApi, AiProviders.Gemini, AiProviders.Nvidia];

    /// <summary>Les fournisseurs à essayer, dans l'ordre : celui que l'élève a choisi (s'il est natif et prêt), puis les autres déjà connectés. Vide = site seulement.</summary>
    public static IReadOnlyList<string> Chain(AiPrefs prefs, Func<string, bool> isReady)
    {
        if (prefs.SiteOnly) return [];
        var chain = new List<string>();
        if (AiProviders.Find(prefs.SessionProvider) is { IsNative: true } chosen && isReady(chosen.Id)) chain.Add(chosen.Id);
        foreach (var id in FallbackOrder)
            if (!chain.Contains(id) && AiProviders.Find(id) is { IsNative: true } && isReady(id)) chain.Add(id);
        return chain;
    }

    /// <summary>Le fournisseur qui répond en premier, ou null (= le site).</summary>
    public static string? Primary(AiPrefs prefs, Func<string, bool> isReady) => Chain(prefs, isReady).FirstOrDefault();

    /// <summary>Ce qu'il faut dire à l'élève sur sa configuration (null = rien).</summary>
    public static NativeAdvice? Advise(AiPrefs prefs, Func<string, bool> isReady)
    {
        if (prefs.SiteOnly) return null;
        var chain = Chain(prefs, isReady);
        if (chain.Count == 0)
            return new NativeAdvice(AdviceKind.NoProvider, "Nemo n'a pas d'IA connectée",
                "Tes séances passent par le site de ton assistant : ça peut échouer sans prévenir (commande absente, outils refusés, séance jamais publiée). Connecte OpenAI, Claude (clé d'API) ou Gemini dans Réglages → IA et comptes : la séance se prépare alors toute seule, en arrière-plan.");
        if (AiProviders.Find(prefs.SessionProvider) is { IsNative: true } chosen && chain[0] != chosen.Id)
            return new NativeAdvice(AdviceKind.ChosenNotReady, $"{Short(chosen.Id)} n'est plus connecté",
                $"Ta séance est préparée par {Short(chain[0])} à la place. Reconnecte {Short(chosen.Id)} dans Réglages → IA et comptes pour le retrouver.");
        return null;
    }

    public static string Short(string providerId) => providerId switch { AiProviders.OpenAi => "OpenAI", AiProviders.Gemini => "Gemini", AiProviders.ClaudeApi => "Claude (clé d'API)", AiProviders.Nvidia => "NVIDIA", _ => providerId };

    /// <summary>Une seule notification d'avertissement par jour (et jamais en boucle) : vrai si <paramref name="lastAdvice"/> n'est pas aujourd'hui.</summary>
    public static bool ShouldAdviseToday(string? lastAdvice, DateTimeOffset now) => !string.Equals(lastAdvice, now.ToLocalTime().ToString("yyyy-MM-dd"), StringComparison.Ordinal);
}
