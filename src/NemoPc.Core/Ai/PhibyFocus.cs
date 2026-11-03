using System.Text.Json;
using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>L'aspect du voile de focus : opacité du fond WPF, teinte envoyée à Windows pour le flou, et si le flou est demandé.</summary>
public readonly record struct VeilLook(byte WpfAlpha, byte BlurTintAlpha, bool Blur);

/// <summary>
/// Le mode focus de Phiby : un voile sur le reste de l'écran. Ici, les décisions pures (testées sans écran) : aspect selon l'intensité, écrans à voiler,
/// déclenchement automatique. La mécanique des fenêtres (plein écran, flou Windows, ordre d'empilement) est dans <c>FocusVeil.cs</c> côté application.
/// </summary>
public static class PhibyFocus
{
    /// <summary>Le voile n'est jamais tout à fait noir : même à 100 %, le bureau reste deviné (et on voit qu'il est toujours là).</summary>
    public const double MaxDim = 0.85;

    /// <summary>
    /// L'aspect pour l'intensité choisie. Assombri : fond noir translucide. Flou : si Windows sait flouter (<paramref name="blurWorks"/>), un flou plus une légère teinte
    /// (le fond WPF n'ajoute qu'un peu d'ombre, au cas où le flou ne se verrait pas) ; sinon repli sur le simple voile sombre.
    /// </summary>
    public static VeilLook Look(PhibyWindowPrefs prefs, bool blurWorks)
    {
        var level = Math.Clamp(prefs.FocusIntensity, 0, 100) / 100.0;
        var dim = (byte)Math.Round(255 * level * MaxDim);
        if (prefs.FocusStyle == "blur" && blurWorks && level > 0)
            return new VeilLook((byte)Math.Round(dim * 0.3), (byte)Math.Round(255 * (0.1 + level * 0.5)), true);
        return new VeilLook(dim, 0, false);
    }

    /// <summary>Les écrans à voiler (indices dans la liste des écrans), selon le réglage ; si rien ne resterait (un seul écran en mode « autres »), tous.</summary>
    public static IReadOnlyList<int> MonitorsToCover(string mode, int screenCount, int phibyScreen)
    {
        var all = Enumerable.Range(0, Math.Max(0, screenCount)).ToList();
        var chosen = mode switch
        {
            "phiby" => all.Where(i => i == phibyScreen).ToList(),
            "others" => all.Where(i => i != phibyScreen).ToList(),
            _ => all
        };
        return chosen.Count > 0 ? chosen : all;
    }

    /// <summary>La condition de déclenchement automatique est-elle remplie (séance ouverte, test en cours) ?</summary>
    public static bool AutoWanted(PhibyWindowPrefs prefs, bool sessionOpen, bool testRunning) =>
        prefs.FocusEnabled && ((prefs.FocusAuto is "session" or "both" && sessionOpen) || (prefs.FocusAuto is "test" or "both" && testRunning));

    public enum AutoAction { None, Start, Stop }

    /// <summary>
    /// Que faire du focus à ce tour ? Jamais pendant un verrou (et il s'arrête). Départ automatique quand la condition arrive, arrêt quand elle disparaît (si c'est le
    /// départ automatique qui l'avait lancé) ; si l'élève l'a quitté à la main, il n'est pas relancé tant que la condition n'a pas disparu (<paramref name="dismissed"/>).
    /// </summary>
    public static AutoAction Decide(PhibyWindowPrefs prefs, bool wanted, bool active, bool startedAuto, bool dismissed, bool locked)
    {
        if (locked || !prefs.FocusEnabled) return active ? AutoAction.Stop : AutoAction.None;
        if (wanted && !active && !dismissed) return AutoAction.Start;
        if (!wanted && active && startedAuto) return AutoAction.Stop;
        return AutoAction.None;
    }
}

/// <summary>
/// Export / import de la disposition de la fenêtre de Phiby (fichier JSON à garder ou à copier sur un autre PC). Ne contient que la disposition (place, taille, mémoire,
/// aimantation, loupe, effacement) : jamais le raccourci, les comptes ni rien de secret. Les noms d'écran ne sont valables que sur le PC d'origine ; le reste s'applique partout.
/// </summary>
public static class PhibyLayoutShare
{
    public const string Marker = "nemo-phiby-disposition";
    public const int Version = 1;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string Export(PhibyWindowPrefs prefs)
    {
        var p = prefs.Normalized();
        var root = new JsonObject
        {
            [Marker] = Version,
            ["side"] = p.Side, ["marginX"] = p.MarginX, ["marginY"] = p.MarginY, ["width"] = p.Width, ["heightMode"] = p.HeightMode, ["heightPercent"] = p.HeightPercent,
            ["floating"] = p.Floating, ["alwaysOnTop"] = p.AlwaysOnTop, ["snap"] = p.Snap, ["snapDistance"] = p.SnapDistance, ["locked"] = p.Locked, ["memoryByContext"] = p.MemoryByContext,
            ["loupe"] = p.Loupe, ["zoom"] = p.Zoom, ["ghost"] = p.Ghost, ["ghostOpacity"] = p.GhostOpacity, ["ghostDelaySeconds"] = p.GhostDelaySeconds,
            ["memory"] = JsonSerializer.SerializeToNode(p.Memory, Options)
        };
        return root.ToJsonString(Options);
    }

    /// <summary>Lit un fichier de disposition et l'applique par-dessus <paramref name="current"/> ; en cas d'échec, <paramref name="error"/> dit pourquoi (en français) et <c>null</c> est rendu.</summary>
    public static PhibyWindowPrefs? Import(string? json, PhibyWindowPrefs current, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json)) { error = "Le fichier est vide."; return null; }
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root[Marker] is null) { error = "Ce fichier n'est pas une disposition de Phiby."; return null; }
            if (root[Marker]!.GetValue<int>() > Version) { error = "Cette disposition vient d'une version plus récente de Nemo."; return null; }
            string Str(string name, string fallback) => root[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;
            int Int(string name, int fallback) => root[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : fallback;
            bool Bool(string name, bool fallback) => root[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
            var memory = root["memory"] is JsonObject m ? m.Deserialize<Dictionary<string, MonitorMemory>>(Options) ?? new() : current.Memory;
            return (current with
            {
                Side = Str("side", current.Side), MarginX = Int("marginX", current.MarginX), MarginY = Int("marginY", current.MarginY), Width = Str("width", current.Width),
                HeightMode = Str("heightMode", current.HeightMode), HeightPercent = Int("heightPercent", current.HeightPercent), Floating = Bool("floating", current.Floating),
                AlwaysOnTop = Bool("alwaysOnTop", current.AlwaysOnTop), Snap = Bool("snap", current.Snap), SnapDistance = Int("snapDistance", current.SnapDistance),
                Locked = Bool("locked", current.Locked), MemoryByContext = Bool("memoryByContext", current.MemoryByContext), Loupe = Bool("loupe", current.Loupe),
                Zoom = Int("zoom", current.Zoom), Ghost = Bool("ghost", current.Ghost), GhostOpacity = Int("ghostOpacity", current.GhostOpacity),
                GhostDelaySeconds = Int("ghostDelaySeconds", current.GhostDelaySeconds), Memory = memory
            }).Normalized();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            error = "Le fichier est illisible.";
            return null;
        }
    }
}
