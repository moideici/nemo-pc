using System.Text.Json;

namespace NemoPc.Core.Startup;

/// <summary>Une nouveauté d'une version : une icône facultative (un emoji), un titre court, une phrase simple.</summary>
public sealed record ReleaseHighlight(string? Icon, string Title, string Text);

/// <summary>Les nouveautés d'une version. <c>Id</c> est stable (« 2026-11-03-phiby-tests ») : c'est lui qui dit « déjà vu ».</summary>
public sealed record ReleaseNote(string Id, string Date, string Title, IReadOnlyList<ReleaseHighlight> Highlights);

/// <summary>Ce que l'app fait des notes au lancement : montrer ces entrées, et/ou retenir cet id comme vu sans rien afficher.</summary>
public sealed record NotesDecision(IReadOnlyList<ReleaseNote> Show, string? MarkSeen)
{
    public static readonly NotesDecision Nothing = new([], null);
}

/// <summary>
/// Les notes de version (fichier <c>ReleaseNotes.json</c> embarqué dans l'app, la plus récente en premier) et la décision « faut-il les montrer ? » — pure, testée.
/// Règles : jamais à la toute première installation (la fenêtre de bienvenue existe déjà : l'id le plus récent est alors retenu sans rien afficher) ;
/// ensuite, dès que l'id le plus récent n'est pas celui déjà vu, on montre les entrées plus récentes que la dernière vue (3 au plus, la plus récente d'abord).
/// </summary>
public static class ReleaseNotes
{
    public const int MaxShown = 3;

    /// <summary>Lit la liste ; une entrée sans id ou sans titre, ou répétée, est ignorée ; illisible = liste vide (jamais d'exception).</summary>
    public static IReadOnlyList<ReleaseNote> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            var seen = new HashSet<string>();
            var list = new List<ReleaseNote>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var id = Str(e, "id").Trim();
                var title = Str(e, "title").Trim();
                if (id.Length == 0 || title.Length == 0 || !seen.Add(id)) continue;
                var highlights = new List<ReleaseHighlight>();
                if (e.TryGetProperty("highlights", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var h in items.EnumerateArray())
                    {
                        if (h.ValueKind != JsonValueKind.Object) continue;
                        var ht = Str(h, "title").Trim();
                        var text = Str(h, "text").Trim();
                        if (ht.Length == 0 && text.Length == 0) continue;
                        highlights.Add(new ReleaseHighlight(Str(h, "icon") is { Length: > 0 } icon ? icon : null, ht, text));
                    }
                list.Add(new ReleaseNote(id, Str(e, "date"), title, highlights));
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <param name="notes">la liste, la plus récente en premier</param>
    /// <param name="lastSeenId">le dernier id vu (null = jamais)</param>
    /// <param name="firstInstall">l'app vient d'être installée (pas de configuration avant ce lancement)</param>
    public static NotesDecision Decide(IReadOnlyList<ReleaseNote> notes, string? lastSeenId, bool firstInstall)
    {
        if (notes.Count == 0) return NotesDecision.Nothing;
        var latest = notes[0];
        if (latest.Id == lastSeenId) return NotesDecision.Nothing;
        if (string.IsNullOrEmpty(lastSeenId) && firstInstall) return new NotesDecision([], latest.Id);
        var seenAt = lastSeenId is null ? -1 : notes.ToList().FindIndex(n => n.Id == lastSeenId);
        var unseen = seenAt > 0 ? notes.Take(seenAt) : [latest]; // dernière vue inconnue ou pas encore de dernière vue : seulement la plus récente
        return new NotesDecision(unseen.Take(MaxShown).ToList(), null);
    }
}

/// <summary>Petites préférences locales à cet ordinateur (non partagées avec le serveur) : la dernière note de version vue, « réduire les animations ».</summary>
public sealed record LocalPrefsData
{
    public string? LastSeenNotesId { get; init; }
    public bool ReduceMotion { get; init; }
    /// <summary>Le thème d'écran choisi : « auto » (le dernier débloqué), ou l'id d'un thème (voir <see cref="NativeThemes"/>).</summary>
    public string ThemeChoice { get; init; } = "sobre";
    /// <summary>Police du thème Sobre : default, serif, system ou mono.</summary>
    public string FontFamily { get; init; } = "default";
    /// <summary>Niveau d'animation du thème Sobre : none, sobre ou marked.</summary>
    public string AnimLevel { get; init; } = "sobre";
    /// <summary>« Thèmes de fête automatiques » : pendant une fête (Noël, Halloween…), son thème passe au-dessus des autres (voir <see cref="NativeThemeEvents"/>). Activé par défaut.</summary>
    public bool FestiveThemes { get; init; } = true;
    /// <summary>Couleur d'accent de l'interface unique (voir <see cref="NativeAppearance"/>).</summary>
    public string Accent { get; init; } = NativeAppearance.DefaultAccent;
    /// <summary>La dernière série de jours connue (/api/me/overview) : le thème s'applique dès le lancement, avant que les chiffres arrivent.</summary>
    public int StreakDays { get; init; }
    /// <summary>La progression des décors de fête (clé « decor:fête:année »), copie locale de celle du serveur : le décor s'affiche même hors ligne (voir <see cref="DecorProgress"/>).</summary>
    public Dictionary<string, DecorProgress> Decor { get; init; } = [];

    public string Serialize() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    public static LocalPrefsData Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new LocalPrefsData();
        try
        {
            return JsonSerializer.Deserialize<LocalPrefsData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new LocalPrefsData();
        }
        catch (JsonException)
        {
            return new LocalPrefsData();
        }
    }
}
