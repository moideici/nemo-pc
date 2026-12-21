using System.Text.Json;
using System.Text.Json.Serialization;
using NemoPc.Core.Ai;
using NemoPc.Core.Layout;

namespace NemoPc.Core.Homework;

/// <summary>
/// Ce que Jacob a le droit d'utiliser : TOUT est décoché par défaut sauf la lecture des cours et devoirs Nemo (comme Phiby) : l'élève coche,
/// dans l'en-tête de Jacob, ce dont il a besoin. Les modifications de fichiers texte restent soumises à une confirmation séparée pour chaque action.
/// <see cref="WordComments"/> (commentaires dans la marge d'un document Word) est un droit à part, décoché : la couture existe, l'écriture n'est pas implémentée dans cette version.
/// </summary>
public sealed record JacobRights(bool Screen = false, bool Clipboard = false, bool Folder = false, bool OpenFile = false, bool Courses = true, bool WordComments = false, bool Edit = false)
{
    public static JacobRights None { get; } = new(false, false, false, false, false, false, false);

    /// <summary>Les noms des droits tels que la page les envoie et les lit.</summary>
    public static readonly string[] Keys = ["screen", "clipboard", "folder", "openFile", "courses", "wordComments", "edit"];

    public bool Get(string key) => key switch
    {
        "screen" => Screen, "clipboard" => Clipboard, "folder" => Folder, "openFile" => OpenFile, "courses" => Courses, "wordComments" => WordComments, "edit" => Edit, _ => false
    };

    /// <summary>Un droit changé (clé inconnue = aucun changement).</summary>
    public JacobRights With(string key, bool value) => key switch
    {
        "screen" => this with { Screen = value }, "clipboard" => this with { Clipboard = value }, "folder" => this with { Folder = value },
        "openFile" => this with { OpenFile = value }, "courses" => this with { Courses = value },
        "wordComments" => this with { WordComments = value }, "edit" => this with { Edit = value }, _ => this
    };

    /// <summary>Les droits au sens des outils locaux de Phiby (réutilisés tels quels) : jamais Control, Edit ni Web (la visionneuse web de Phiby n'est pas reprise dans Jacob).</summary>
    public PhibyPermissions ToPhiby() => new(Screen, Folder, Clipboard, Courses, OpenFile, Control: false, Edit: Edit, Web: false, WebControl: false);
}

/// <summary>Réglages de Jacob, le mode Devoirs : fichier à part (<c>jacob.json</c>), toujours ramenés dans des valeurs sûres par <see cref="Normalized"/>.</summary>
public sealed record JacobPrefs
{
    public const string DefaultShortcut = "Ctrl+Alt+J";

    public bool Enabled { get; init; } = true;
    /// <summary>Raccourci global (comme celui de Phiby) ; vide = aucun.</summary>
    public string Shortcut { get; init; } = DefaultShortcut;
    /// <summary>« auto » (la chaîne de fournisseurs comme pour les séances), l'identifiant d'un fournisseur natif (« openai », « claude-api », « gemini »), ou un site (<see cref="JacobSites"/> : le pont MCP vers le PC s'ouvre alors).</summary>
    public string Assistant { get; init; } = "auto";
    public JacobRights Rights { get; init; } = new();
    /// <summary>Faire relire le devoir par l'IA quand l'élève coche « J'ai fini » (activé par défaut, décision du 25/11/2026).</summary>
    public bool AutoReview { get; init; } = true;
    /// <summary>« auto », « quart », « moitie » ou « atelier » : la disposition quand aucun choix n'est retenu pour cette configuration d'écrans.</summary>
    public string DefaultLayout { get; init; } = "auto";
    public Dictionary<string, PanelMemoryEntry> Memory { get; init; } = new();
    /// <summary>Minutes du minuteur de concentration (facultatif, jamais imposé).</summary>
    public int FocusMinutes { get; init; } = 25;

    public static JacobPrefs Default { get; } = new();

    /// <summary>Les fournisseurs qu'on peut choisir pour Jacob (en plus de « auto »).</summary>
    public static bool IsKnownAssistant(string? id) => id == "auto" || JacobSites.IsSite(id) || AiProviders.Find(id) is { IsNative: true };

    public JacobPrefs Normalized() => this with
    {
        Shortcut = string.IsNullOrWhiteSpace(Shortcut) ? "" : Hotkey.TryParse(Shortcut, out _) ? Shortcut.Trim() : DefaultShortcut,
        Assistant = IsKnownAssistant(Assistant) ? Assistant : "auto",
        Rights = Rights ?? new JacobRights(),
        DefaultLayout = PanelModes.Parse(DefaultLayout) is { } mode ? PanelModes.Id(mode) : "auto",
        Memory = (Memory ?? new()).Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null && PanelModes.Parse(kv.Value.Mode) is not null)
            .ToDictionary(kv => kv.Key, kv => new PanelMemoryEntry(PanelModes.Id(PanelModes.Parse(kv.Value.Mode)!.Value), kv.Value.WidthDip is >= PanelLayout.MinResizeDip and <= PanelLayout.MaxResizeDip ? kv.Value.WidthDip : null)),
        FocusMinutes = Scheduling.SessionDuration.Clamp(FocusMinutes)
    };

    /// <summary>La disposition demandée par les réglages quand rien n'est retenu (null = automatique).</summary>
    public PanelMode? DefaultMode => PanelModes.Parse(DefaultLayout);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Lit le fichier ; vide, illisible ou d'une autre forme = réglages par défaut (jamais d'exception).</summary>
    public static JacobPrefs Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try { return (JsonSerializer.Deserialize<JacobPrefs>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? Default).Normalized(); }
        catch (JsonException) { return Default; }
    }
}
