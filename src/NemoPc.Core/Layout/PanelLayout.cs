using NemoPc.Core.Ai;

namespace NemoPc.Core.Layout;

/// <summary>Les trois dispositions de Jacob (plan « mode Devoirs », §3) : quart de l'écran, moitié de l'écran secondaire, atelier (trois colonnes).</summary>
public enum PanelMode { Quarter, Half, Workshop }

/// <summary>Un écran vu de la logique pure : identifiant (nom Windows), bornes et zone utile en PIXELS PHYSIQUES, échelle d'affichage (1 = 100 %, 1,25 = 125 %).</summary>
public readonly record struct PanelScreen(string Id, PixelRect Bounds, PixelRect Work, bool Primary, double Scale)
{
    /// <summary>La largeur de la zone utile en pixels logiques (ceux de la page : 1 px à 100 %).</summary>
    public double WorkWidthDip => Work.Width / Math.Max(1.0, Scale);
}

/// <summary>Ce que retient Jacob pour UNE configuration d'écrans : la disposition choisie et, si l'élève l'a tirée à la souris, la largeur (pixels logiques).</summary>
public sealed record PanelMemoryEntry(string Mode, int? WidthDip = null);

/// <summary>Où poser Jacob : disposition réellement appliquée, écran, rectangle en pixels physiques, bord à réserver (barre d'application), et une phrase quand la demande a dû être adaptée.</summary>
public sealed record PanelPlan(PanelMode Mode, string ScreenId, PixelRect Rect, bool Reserve, string? Note = null);

public static class PanelModes
{
    public static string Id(PanelMode mode) => mode switch { PanelMode.Half => "moitie", PanelMode.Workshop => "atelier", _ => "quart" };

    /// <summary>« quart », « moitie » (ou « moitié »), « atelier » ; tout autre texte (dont « auto ») = null.</summary>
    public static PanelMode? Parse(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "quart" or "quarter" => PanelMode.Quarter,
        "moitie" or "moitié" or "half" => PanelMode.Half,
        "atelier" or "workshop" => PanelMode.Workshop,
        _ => null
    };
}

/// <summary>
/// L'agencement de Jacob, en calcul pur (aucune fenêtre, aucun appel Windows) : quel écran, quelle disposition, quel rectangle, quel bord réservé.
/// Décidé le 25/11/2026 : un seul écran = quart au bord DROIT (25 % de la zone utile, entre 420 et 620 px logiques) ; plusieurs écrans = moitié droite du
/// plus grand écran non principal (même choix que le double écran de séance, voir <c>DualScreen.Plan</c>) ; atelier = toute la zone utile d'un grand écran.
/// Le choix de l'élève est retenu PAR CONFIGURATION D'ÉCRANS (<see cref="ConfigKey"/>). Tout est en pixels physiques ; les largeurs de référence sont en
/// pixels logiques et multipliées par l'échelle de CET écran (DPI mélangés : 125 % sur l'un, 100 % sur l'autre).
/// </summary>
public static class PanelLayout
{
    public const int MinQuarterDip = 420, MaxQuarterDip = 620;
    /// <summary>Plus étroit qu'ici le contenu de la page ne tient plus : la poignée ne descend pas sous cette largeur.</summary>
    public const int MinResizeDip = 360;
    /// <summary>La poignée ne dépasse ni cette largeur, ni la moitié de la zone utile.</summary>
    public const int MaxResizeDip = 900;
    /// <summary>Un écran plus étroit que ça (pixels logiques) n'a pas la place d'un atelier à trois colonnes.</summary>
    public const int WorkshopMinDip = 1600;

    /// <summary>L'écran principal de Windows (ou, à défaut, le premier). Null sans écran.</summary>
    public static PanelScreen? Main(IReadOnlyList<PanelScreen> screens) =>
        screens.Count == 0 ? null : screens.FirstOrDefault(s => s.Primary) is { Id.Length: > 0 } primary ? primary : screens[0];

    /// <summary>Le plus grand des écrans non principaux (surface la plus grande ; à égalité, l'ordre du système). Null s'il n'y en a pas.</summary>
    public static PanelScreen? Secondary(IReadOnlyList<PanelScreen> screens)
    {
        if (Main(screens) is not { } main) return null;
        var others = screens.Where(s => s.Id != main.Id).ToList();
        return others.Count == 0 ? null : others.OrderByDescending(s => (long)s.Bounds.Width * s.Bounds.Height).First();
    }

    /// <summary>La disposition automatique : plusieurs écrans = moitié du secondaire, un seul = quart.</summary>
    public static PanelMode Automatic(IReadOnlyList<PanelScreen> screens) => Secondary(screens) is null ? PanelMode.Quarter : PanelMode.Half;

    /// <summary>L'atelier a-t-il la place sur cet écran ? (trois colonnes : 1 600 px logiques au moins.)</summary>
    public static bool CanWorkshop(PanelScreen screen) => screen.WorkWidthDip >= WorkshopMinDip;

    /// <summary>
    /// La clé de la configuration d'écrans : identifiants et résolutions (pas la place sur le bureau ni l'échelle), triés, avec l'écran principal marqué.
    /// Un branchement ou un débranchement change la clé, donc retrouve le choix fait la dernière fois dans CETTE configuration.
    /// </summary>
    public static string ConfigKey(IReadOnlyList<PanelScreen> screens) =>
        string.Join('|', screens.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Select(s => $"{s.Id}@{s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? "*" : "")}"));

    /// <summary>Le choix retenu pour cette configuration (null = aucun, ou entrée illisible).</summary>
    public static (PanelMode Mode, int? WidthDip)? Recall(IReadOnlyDictionary<string, PanelMemoryEntry>? memory, string key)
    {
        if (memory is null || !memory.TryGetValue(key, out var entry) || entry is null || PanelModes.Parse(entry.Mode) is not { } mode) return null;
        return (mode, entry.WidthDip is >= MinResizeDip and <= MaxResizeDip ? entry.WidthDip : null);
    }

    /// <summary>Retient le choix pour cette configuration (une copie : le dictionnaire reçu n'est pas modifié). Au plus 24 configurations gardées.</summary>
    public static Dictionary<string, PanelMemoryEntry> Remember(IReadOnlyDictionary<string, PanelMemoryEntry>? memory, string key, PanelMode mode, int? widthDip)
    {
        var copy = new Dictionary<string, PanelMemoryEntry>(memory ?? new Dictionary<string, PanelMemoryEntry>());
        copy.Remove(key); // le dernier choix passe en queue : les plus anciens tombent en premier
        copy[key] = new PanelMemoryEntry(PanelModes.Id(mode), widthDip is >= MinResizeDip and <= MaxResizeDip ? widthDip : null);
        while (copy.Count > 24) copy.Remove(copy.Keys.First());
        return copy;
    }

    /// <summary>La largeur du quart en pixels logiques : 25 % de la zone utile, bornée entre 420 et 620, jamais plus de la moitié de la zone (petit écran).</summary>
    public static int QuarterWidthDip(PanelScreen screen)
    {
        var quarter = (int)Math.Round(screen.WorkWidthDip * 0.25);
        return Math.Min(Math.Clamp(quarter, MinQuarterDip, MaxQuarterDip), (int)(screen.WorkWidthDip / 2));
    }

    /// <summary>
    /// Le plan pour une disposition demandée (null = automatique) sur cette configuration d'écrans. Une demande impossible est ADAPTÉE, jamais refusée :
    /// moitié sans écran secondaire = quart ; atelier sur un écran trop étroit = moitié (ou quart). <paramref name="widthDip"/> : la largeur tirée à la souris.
    /// </summary>
    public static PanelPlan? Plan(IReadOnlyList<PanelScreen> screens, PanelMode? wanted, int? widthDip = null)
    {
        if (Main(screens) is not { } main) return null;
        var secondary = Secondary(screens);
        var mode = wanted ?? Automatic(screens);
        string? note = null;

        if (mode == PanelMode.Workshop && !CanWorkshop(secondary ?? main))
        {
            note = "Cet écran est trop étroit pour l'atelier : Jacob reste en " + (secondary is null ? "quart d'écran." : "moitié d'écran.");
            mode = secondary is null ? PanelMode.Quarter : PanelMode.Half;
        }
        if (mode == PanelMode.Half && secondary is null)
        {
            note ??= "Un seul écran : Jacob prend le quart de l'écran.";
            mode = PanelMode.Quarter;
        }

        switch (mode)
        {
            case PanelMode.Workshop:
            {
                var target = secondary ?? main;
                return new PanelPlan(mode, target.Id, target.Work, Reserve: false, note);
            }
            case PanelMode.Half:
            {
                var target = secondary!.Value;
                var width = WidthPx(target, widthDip, (int)Math.Round(target.WorkWidthDip / 2), (int)Math.Round(target.WorkWidthDip * 0.3), (int)Math.Round(target.WorkWidthDip * 0.7));
                return new PanelPlan(mode, target.Id, RightRect(target.Work, width), Reserve: true, note);
            }
            default:
            {
                var width = WidthPx(main, widthDip, QuarterWidthDip(main), MinResizeDip, Math.Min(MaxResizeDip, (int)(main.WorkWidthDip / 2)));
                return new PanelPlan(PanelMode.Quarter, main.Id, RightRect(main.Work, width), Reserve: true, note);
            }
        }
    }

    /// <summary>La largeur en pixels physiques : celle tirée à la souris (ramenée dans [min, max]) sinon la largeur par défaut, convertie avec l'échelle de l'écran.</summary>
    private static int WidthPx(PanelScreen screen, int? dragged, int defaultDip, int minDip, int maxDip)
    {
        var dip = dragged is { } d ? Math.Clamp(d, Math.Min(minDip, maxDip), Math.Max(minDip, maxDip)) : defaultDip;
        return Math.Clamp((int)Math.Round(dip * screen.Scale), 1, screen.Work.Width);
    }

    /// <summary>Un rectangle collé au bord droit de la zone, sur toute sa hauteur.</summary>
    public static PixelRect RightRect(PixelRect work, int width) => new(work.Right - width, work.Y, width, work.Height);

    /// <summary>
    /// Après <c>ABM_QUERYPOS</c> (Windows rétrécit la zone demandée pour éviter les autres barres d'application, dont la barre des tâches) : on garde le bord que
    /// Windows a laissé et on remet NOTRE largeur, comme dans l'exemple de la documentation. Jamais plus large que la zone rendue.
    /// </summary>
    public static PixelRect SettleAppBar(PixelRect queried, int widthPx)
    {
        var width = Math.Clamp(widthPx, 1, Math.Max(1, queried.Width));
        return new PixelRect(queried.Right - width, queried.Y, width, queried.Height);
    }

    /// <summary>
    /// La zone utile d'un écran SANS la place que Jacob s'est déjà réservée : une fois la barre d'application posée, Windows rend une zone utile plus étroite (elle s'arrête au bord de Jacob) ;
    /// calculer le plan suivant dessus décalerait Jacob de sa propre largeur à chaque événement d'écran. Si la zone utile s'arrête exactement là où commence <paramref name="ours"/>, on la rend.
    /// </summary>
    public static PixelRect WithoutOwnBar(PixelRect work, PixelRect? ours) =>
        ours is { } bar && Math.Abs(work.Right - bar.X) <= 2 && bar.Y >= work.Y - 2 && bar.Bottom <= work.Bottom + 2
            ? new PixelRect(work.X, work.Y, work.Width + bar.Width, work.Height)
            : work;

    /// <summary>Le rectangle a-t-il changé de façon qui compte (plus d'un pixel d'écart sur un côté) ? Évite de replacer la fenêtre à chaque événement Windows.</summary>
    public static bool Differs(PixelRect a, PixelRect b) =>
        Math.Abs(a.X - b.X) > 1 || Math.Abs(a.Y - b.Y) > 1 || Math.Abs(a.Width - b.Width) > 1 || Math.Abs(a.Height - b.Height) > 1;
}
