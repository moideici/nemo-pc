namespace NemoPc.Core.Ai;

/// <summary>Le modèle et l'effort voulus pour un fournisseur. <c>Model</c> peut être n'importe quel identifiant (champ libre des réglages).</summary>
public sealed record ModelEffort(string Model, string Effort);

/// <summary>Ce que Phiby a le droit de faire. Chaque case a une valeur par défaut dans les réglages ; l'élève peut la changer à chaque ouverture.</summary>
/// <remarks>« Internet » (<c>Web</c>) : chercher, ouvrir et lire des pages dans la visionneuse ; « Piloter des pages » (<c>WebControl</c>) : y cliquer, écrire, faire défiler.
/// Les deux sont décochés par défaut, et piloter suppose de voir (comme <c>Control</c> suppose <c>Screen</c>).</remarks>
public sealed record PhibyPermissions(bool Screen = false, bool Folder = false, bool Clipboard = false, bool Courses = true, bool OpenFile = false, bool Control = false, bool Edit = false,
    bool Web = false, bool WebControl = false)
{
    public static PhibyPermissions None { get; } = new(false, false, false, false, false, false, false, false, false);
    public bool Any => Screen || Folder || Clipboard || Courses || OpenFile || Control || Edit || Web || WebControl;
}

/// <summary>Le ton du prof : <c>Direct</c> donne la réponse, <c>Guide</c> n'aide qu'étape par étape, <c>Balanced</c> (défaut) guide mais cède si l'élève insiste.</summary>
public enum TeachingStyle { Balanced, Guide, Direct }

/// <summary>Réglages de Phiby, le compagnon de révision (raccourci global + panneau latéral).</summary>
public sealed record PhibyPrefs
{
    public bool Enabled { get; init; } = true;
    /// <summary>Raccourci global, au format « Ctrl+Alt+Space » (voir <see cref="Hotkey"/>).</summary>
    public string Shortcut { get; init; } = "Ctrl+Alt+P";
    public string Provider { get; init; } = AiProviders.OpenAi;
    public string Model { get; init; } = "";
    public string Effort { get; init; } = "";
    /// <summary>Le dossier de cours que Phiby peut lire (jamais plus que lui, ni ses parents). Vide = aucun.</summary>
    public string CoursesFolder { get; init; } = "";
    public PhibyPermissions Permissions { get; init; } = new();
    public TeachingStyle Style { get; init; } = TeachingStyle.Balanced;
    /// <summary>Le moteur de la recherche web : un modèle d'adresse https avec « {q} » (vide ou invalide = DuckDuckGo, filtre strict ; voir <see cref="WebSearch"/>).</summary>
    public string SearchUrl { get; init; } = "";

    /// <summary>Remet une valeur inconnue ou vide sur une valeur utilisable : jamais d'exception pour un fichier ancien.</summary>
    public PhibyPrefs Normalized()
    {
        var info = AiProviders.Find(Provider) is { IsNative: true } native ? native : AiProviders.OpenAiInfo;
        return this with
        {
            Provider = info.Id,
            Model = string.IsNullOrWhiteSpace(Model) ? info.DefaultModel : Model.Trim(),
            Effort = info.HasEffort(Effort) ? Effort : info.DefaultEffort,
            Shortcut = Hotkey.TryParse(Shortcut, out _) ? Shortcut : "Ctrl+Alt+P",
            Permissions = Permissions ?? new PhibyPermissions(),
            CoursesFolder = (CoursesFolder ?? "").Trim(),
            SearchUrl = WebSearch.Template(SearchUrl) == WebSearch.DefaultTemplate ? "" : SearchUrl.Trim()
        };
    }
}

/// <summary>
/// Tous les réglages « IA » de l'app. Les anciens <c>ModelPrefs</c> (modèle choisi dans le site de Claude / ChatGPT) restent séparés et inchangés :
/// ce record ne porte que ce qui est NOUVEAU — le fournisseur utilisé pour construire les sessions, et Phiby.
/// </summary>
public sealed record AiPrefs
{
    /// <summary>Fournisseur qui construit les sessions de révision. Défaut = le site de l'assistant choisi (comportement d'avant).</summary>
    public string SessionProvider { get; init; } = "";
    /// <summary>
    /// Vrai = l'élève veut TOUJOURS passer par le site de l'assistant, même avec un compte d'IA connecté. Faux (défaut, depuis le 24/11/2026) : dès qu'un fournisseur
    /// natif est connecté, il construit TOUTES les séances (programmée, pré-construction, revoir aujourd'hui…) sans page à l'écran, et le site ne sert que de dernier repli.
    /// </summary>
    public bool SiteOnly { get; init; }
    /// <summary>Un petit son quand la séance est prête (coupé en mode Concentration et pendant les heures calmes, voir <see cref="ReadySoundPolicy"/>).</summary>
    public bool ReadySound { get; init; } = true;
    public Dictionary<string, ModelEffort> Choices { get; init; } = new();
    public PhibyPrefs Phiby { get; init; } = new();
    /// <summary>Les comptes connectés (plusieurs par fournisseur possible, voir <see cref="AiAccount"/>). Jamais de secret ici : il est dans le coffre.</summary>
    public List<AiAccount> Accounts { get; init; } = [];
    /// <summary>Le compte qui répond en premier, par fournisseur (les autres prennent le relais quand il est épuisé).</summary>
    public Dictionary<string, string> DefaultAccount { get; init; } = new();

    public static AiPrefs Default { get; } = new();

    public AiPrefs Normalized() => this with
    {
        Choices = (Choices ?? new()).Where(kv => AiProviders.Find(kv.Key) is { IsNative: true }).ToDictionary(kv => kv.Key, kv => kv.Value),
        SessionProvider = AiProviders.Find(SessionProvider)?.Id ?? "",
        Phiby = (Phiby ?? new PhibyPrefs()).Normalized(),
        Accounts = (Accounts ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Id) && AiProviders.Find(a.Provider) is { IsNative: true }).DistinctBy(a => a.Id).ToList(),
        DefaultAccount = (DefaultAccount ?? new()).Where(kv => (Accounts ?? []).Any(a => a is not null && a.Id == kv.Value && a.Provider == kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)
    };

    /// <summary>Le modèle et l'effort pour ce fournisseur natif : le choix enregistré s'il est complet, sinon les valeurs par défaut du fournisseur.</summary>
    public ModelEffort ChoiceFor(string providerId)
    {
        var info = AiProviders.FindOrDefault(providerId);
        if (Choices.TryGetValue(providerId, out var saved) && !string.IsNullOrWhiteSpace(saved.Model))
            return new ModelEffort(saved.Model.Trim(), info.HasEffort(saved.Effort) ? saved.Effort : info.DefaultEffort);
        return new ModelEffort(info.DefaultModel, info.DefaultEffort);
    }

    public AiPrefs WithChoice(string providerId, ModelEffort choice)
    {
        var copy = new Dictionary<string, ModelEffort>(Choices) { [providerId] = choice };
        return (this with { Choices = copy }).Normalized();
    }
}
