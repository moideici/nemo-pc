namespace NemoPc.Core.Ai;

/// <summary>
/// Les fournisseurs d'IA que Nemo sait utiliser. Deux familles :
///  - <see cref="ProviderKind.Web"/> : le site de l'assistant piloté dans WebView2 (mode historique, abonnement Claude / ChatGPT) ;
///  - <see cref="ProviderKind.Native"/> : l'app appelle elle-même le modèle (aucune interface visible), avec une connexion à elle.
/// Le compagnon Phiby ne fonctionne qu'avec la seconde famille : une page web ne peut ni lire un dossier ni capturer l'écran.
/// </summary>
public enum ProviderKind { Web, Native }

/// <summary>Comment l'élève se connecte à un fournisseur natif.</summary>
public enum AuthKind
{
    /// <summary>Rien à saisir : la connexion est celle du site (profil WebView2).</summary>
    WebSession,
    /// <summary>Code à saisir sur une page du fournisseur (abonnement ChatGPT, voir <see cref="OpenAiDeviceAuth"/>).</summary>
    DeviceCode,
    /// <summary>Clé d'API collée une fois, chiffrée sur le disque.</summary>
    ApiKey
}

public sealed record ModelOption(string Id, string Label);

public sealed record ProviderInfo(
    string Id,
    string Label,
    ProviderKind Kind,
    AuthKind Auth,
    IReadOnlyList<ModelOption> Models,
    IReadOnlyList<string> Efforts,
    string DefaultModel,
    string DefaultEffort)
{
    public bool IsNative => Kind == ProviderKind.Native;

    public bool HasModel(string? id) => id is not null && Models.Any(m => m.Id == id);
    public bool HasEffort(string? effort) => effort is not null && Efforts.Contains(effort);
}

public static class AiProviders
{
    public const string ClaudeWeb = "claude-web";
    public const string ChatGptWeb = "chatgpt-web";
    public const string OpenAi = "openai";
    public const string Gemini = "gemini";
    public const string ClaudeApi = "claude-api";
    public const string Nvidia = "nvidia";

    /// <summary>Niveaux d'effort communs : « auto » laisse le fournisseur décider.</summary>
    private static readonly string[] Levels = ["auto", "low", "medium", "high"];

    public static readonly ProviderInfo ClaudeWebInfo = new(
        ClaudeWeb, "Claude (site)", ProviderKind.Web, AuthKind.WebSession,
        [new("default", "Habituel"), new("haiku", "Haiku"), new("sonnet", "Sonnet"), new("opus", "Opus")],
        ["default", "low", "medium", "high"], "default", "default");

    public static readonly ProviderInfo ChatGptWebInfo = new(
        ChatGptWeb, "ChatGPT (site)", ProviderKind.Web, AuthKind.WebSession,
        [new("default", "Habituel"), new("smallest", "Le plus petit"), new("thinking", "Réflexion")],
        ["default"], "default", "default");

    // Ces listes ne sont qu'une LISTE DE SECOURS (hors ligne, ou avant la première connexion) : dès qu'un compte est connecté, Nemo demande au fournisseur
    // les modèles qu'il propose VRAIMENT (voir ModelCatalog) ; l'identifiant reste modifiable à la main dans les réglages.
    public static readonly ProviderInfo OpenAiInfo = new(
        OpenAi, "OpenAI (abonnement ChatGPT)", ProviderKind.Native, AuthKind.DeviceCode,
        [new("gpt-5.1-codex", "GPT-5.1 Codex"), new("gpt-5.1", "GPT-5.1"), new("gpt-5-mini", "GPT-5 mini")],
        Levels, "gpt-5.1", "medium");

    public static readonly ProviderInfo GeminiInfo = new(
        Gemini, "Gemini (clé d'API)", ProviderKind.Native, AuthKind.ApiKey,
        [new("gemini-2.5-flash", "Gemini 2.5 Flash"), new("gemini-2.5-pro", "Gemini 2.5 Pro"), new("gemini-2.5-flash-lite", "Gemini 2.5 Flash-Lite")],
        Levels, "gemini-2.5-flash", "auto");

    public static readonly ProviderInfo ClaudeApiInfo = new(
        ClaudeApi, "Claude (clé d'API)", ProviderKind.Native, AuthKind.ApiKey,
        [new("claude-fable-5-1", "Fable 5.1"), new("claude-opus-5-5", "Opus 5.5"), new("claude-sonnet-5-5", "Sonnet 5.5"), new("claude-haiku-5-5", "Haiku 5.5")],
        Levels, "claude-sonnet-5-5", "auto");

    /// <summary>NVIDIA (API compatible OpenAI) : éteint tant qu'aucune clé n'est donnée, donc absent de l'ordre automatique. Le modèle se règle à la main ; pas d'effort.</summary>
    public static readonly ProviderInfo NvidiaInfo = new(
        Nvidia, "NVIDIA (clé d'API)", ProviderKind.Native, AuthKind.ApiKey,
        [new("nvidia/nemotron-3.5-super-vl-120b-a12b", "Nemotron 3.5 Super"), new("nvidia/nemotron-3-ultra-550b-a55b", "Nemotron 3 Ultra"), new("nvidia/nemotron-3.5-lightning-30b-a3b", "Nemotron 3.5 Lightning")],
        ["auto"], "nvidia/nemotron-3.5-super-vl-120b-a12b", "auto");

    public static IReadOnlyList<ProviderInfo> All { get; } = [ClaudeWebInfo, ChatGptWebInfo, OpenAiInfo, GeminiInfo, ClaudeApiInfo, NvidiaInfo];
    public static IReadOnlyList<ProviderInfo> Natives { get; } = All.Where(p => p.IsNative).ToList();

    public static ProviderInfo? Find(string? id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>Un identifiant inconnu (fichier ancien ou modifié à la main) retombe sur Claude (site) : le comportement d'avant.</summary>
    public static ProviderInfo FindOrDefault(string? id) => Find(id) ?? ClaudeWebInfo;
}
