using System.Text.Json;
using System.Text.Json.Serialization;

namespace NemoPc.Core.Ai;

/// <summary>Ce qui est retenu pour UN écran : la largeur tirée à la souris, et la position du panneau quand il est libre (pixels d'écran).</summary>
public sealed record MonitorMemory(int? Width = null, int? X = null, int? Y = null);

/// <summary>
/// Les réglages de la FENÊTRE de Phiby (côté, marges, taille, écran, opacité, comportements…), à part des réglages de l'IA : fichier propre
/// (<c>phiby-fenetre.json</c>), valeurs toujours ramenées dans des bornes sûres par <see cref="Normalized"/> (un fichier modifié à la main ou
/// d'une autre version ne peut pas rendre le panneau invisible ou hors écran). Pure, testable ; l'application les relit à chaud.
/// </summary>
public sealed record PhibyWindowPrefs
{
    public const int MinOpacity = 40, MinFont = 80, MaxFont = 140, MinHeightPercent = 30, MaxMargin = 200;
    public const int MinWidth = 320, MaxWidthPercent = 70;

    /// <summary>« right » (défaut) ou « left » : le bord de l'écran où le panneau est collé.</summary>
    public string Side { get; init; } = "right";
    /// <summary>Marge horizontale (par rapport au bord) et verticale (haut et bas), en pixels logiques.</summary>
    public int MarginX { get; init; }
    public int MarginY { get; init; }
    /// <summary>« normal » (1/6 de l'écran) ou « large » (1/4).</summary>
    public string Width { get; init; } = "normal";
    /// <summary>« full » (toute la hauteur utile), « percent » (<see cref="HeightPercent"/> % de la hauteur, centré) .</summary>
    public string HeightMode { get; init; } = "full";
    public int HeightPercent { get; init; } = 80;
    /// <summary>« active » (l'écran de la fenêtre utilisée), « cursor » (celui de la souris), « primary », ou le nom d'un écran précis (DeviceName).</summary>
    public string Monitor { get; init; } = "active";
    /// <summary>Vrai : le panneau se déplace librement (poignée du haut) et sa position est retenue ; faux : collé au bord.</summary>
    public bool Floating { get; init; }
    public int Opacity { get; init; } = 100;
    public int FontScale { get; init; } = 100;
    public bool AlwaysOnTop { get; init; } = true;
    public bool AutoHide { get; init; }
    public int AutoHideSeconds { get; init; } = 8;
    public bool EdgeHover { get; init; }
    /// <summary>Quand une séance / un exercice est ouvert : « nothing », « shrink » (étroit), « hide » (ne s'ouvre pas) ou « focus » (compact, discret).</summary>
    public string WhenBusy { get; init; } = "nothing";
    /// <summary>« none », « soft » ou « vivid » : l'arrivée et le départ du panneau.</summary>
    public string Animation { get; init; } = "soft";
    public bool Compact { get; init; }
    /// <summary>De quel côté s'ouvre la calculatrice : « auto » (à l'opposé du bord du panneau), « left » ou « right » du panneau.</summary>
    public string CalcSide { get; init; } = "auto";
    /// <summary>Mémoire par écran (clé = nom de l'écran).</summary>
    public Dictionary<string, MonitorMemory> Memory { get; init; } = new();

    public static readonly PhibyWindowPrefs Default = new();

    private static readonly string[] Sides = ["right", "left"], Widths = ["normal", "large"], Heights = ["full", "percent"],
        Busy = ["nothing", "shrink", "hide", "focus"], Animations = ["none", "soft", "vivid"], CalcSides = ["auto", "left", "right"];

    private static string Pick(string? value, string[] allowed, string fallback) => allowed.Contains(value) ? value! : fallback;

    /// <summary>Les mêmes réglages ramenés dans des bornes sûres (valeurs inconnues = défaut).</summary>
    public PhibyWindowPrefs Normalized() => this with
    {
        Side = Pick(Side, Sides, "right"),
        MarginX = Math.Clamp(MarginX, 0, MaxMargin),
        MarginY = Math.Clamp(MarginY, 0, MaxMargin),
        Width = Pick(Width, Widths, "normal"),
        HeightMode = Pick(HeightMode, Heights, "full"),
        HeightPercent = Math.Clamp(HeightPercent, MinHeightPercent, 100),
        Monitor = string.IsNullOrWhiteSpace(Monitor) ? "active" : Monitor,
        Opacity = Math.Clamp(Opacity, MinOpacity, 100),
        FontScale = Math.Clamp(FontScale, MinFont, MaxFont),
        AutoHideSeconds = Math.Clamp(AutoHideSeconds, 1, 120),
        WhenBusy = Pick(WhenBusy, Busy, "nothing"),
        Animation = Pick(Animation, Animations, "soft"),
        CalcSide = Pick(CalcSide, CalcSides, "auto"),
        Memory = Memory ?? new()
    };

    public MonitorMemory MemoryFor(string monitorName) => Memory.TryGetValue(monitorName, out var m) ? m : new MonitorMemory();

    /// <summary>Retient la largeur et/ou la position pour cet écran (les valeurs absentes gardent l'ancienne).</summary>
    public PhibyWindowPrefs Remember(string monitorName, int? width = null, int? x = null, int? y = null)
    {
        var old = MemoryFor(monitorName);
        var copy = new Dictionary<string, MonitorMemory>(Memory)
        {
            [monitorName] = new MonitorMemory(width ?? old.Width, x ?? old.X, y ?? old.Y)
        };
        return this with { Memory = copy };
    }

    /// <summary>Oublie la largeur retenue (retour à la largeur choisie dans les réglages) et la position libre, pour tous les écrans.</summary>
    public PhibyWindowPrefs ForgetMemory() => this with { Memory = new() };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Lit le fichier ; vide, illisible ou d'une autre forme = réglages par défaut (jamais d'exception).</summary>
    public static PhibyWindowPrefs Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try
        {
            return (JsonSerializer.Deserialize<PhibyWindowPrefs>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? Default).Normalized();
        }
        catch (JsonException)
        {
            return Default;
        }
    }
}

/// <summary>Un rectangle en pixels d'écran.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>Où poser le panneau : calcul pur (zone utile de l'écran en pixels, échelle d'affichage, réglages, mémoire de l'écran), testable sans écran.</summary>
public static class PhibyLayout
{
    /// <summary>
    /// La largeur : celle tirée à la souris si l'écran en a une (ramenée dans les bornes), sinon 1/6 (« normal ») ou 1/4 (« large ») de l'écran, jamais sous
    /// 400 pixels logiques. <paramref name="wide"/> = un test est en cours (énoncé et réponse côte à côte). <paramref name="shrink"/> = séance ouverte et réglage « se réduire ».
    /// </summary>
    public static int Width(PhibyWindowPrefs prefs, PixelRect work, double scale, MonitorMemory memory, bool wide = false, bool shrink = false)
    {
        var min = (int)(PhibyWindowPrefs.MinWidth * scale);
        var max = (int)(work.Width * PhibyWindowPrefs.MaxWidthPercent / 100.0);
        int width;
        if (wide)
            width = (int)Math.Min(work.Width * 0.6, Math.Max(work.Width * 0.34, 720 * scale));
        else if (memory.Width is { } dragged)
            width = dragged;
        else
        {
            var share = prefs.Width == "large" ? 4.0 : 6.0;
            width = (int)Math.Max(work.Width / share, 400 * scale);
        }
        if (shrink && !wide) width = (int)(width * 0.7);
        return Math.Clamp(width, Math.Min(min, max), Math.Max(min, max));
    }

    public static PixelRect Compute(PhibyWindowPrefs prefs, PixelRect work, double scale, MonitorMemory memory, bool wide = false, bool shrink = false)
    {
        var width = Width(prefs, work, scale, memory, wide, shrink);
        var marginX = (int)(prefs.MarginX * scale);
        var marginY = (int)(prefs.MarginY * scale);
        var availableHeight = Math.Max(200, work.Height - 2 * marginY);
        var height = prefs.HeightMode == "percent" ? Math.Max(200, availableHeight * prefs.HeightPercent / 100) : availableHeight;
        height = Math.Min(height, work.Height);
        var y = work.Y + (prefs.HeightMode == "percent" ? (work.Height - height) / 2 : marginY);
        int x;
        if (prefs.Floating && memory.X is { } fx && memory.Y is { } fy)
        {
            x = Math.Clamp(fx, work.X, Math.Max(work.X, work.Right - width));
            y = Math.Clamp(fy, work.Y, Math.Max(work.Y, work.Bottom - height));
        }
        else
            x = prefs.Side == "left" ? work.X + marginX : work.Right - marginX - width;
        return new PixelRect(x, y, width, height);
    }

    /// <summary>Largeur voulue quand la poignée est tirée jusqu'au curseur (x en pixels d'écran) : le panneau reste collé à son bord, la largeur suit la souris, dans les bornes.</summary>
    public static int WidthForDrag(PhibyWindowPrefs prefs, PixelRect work, double scale, PixelRect current, int cursorX, bool anchoredLeft)
    {
        var raw = anchoredLeft ? cursorX - current.X : current.Right - cursorX;
        var min = (int)(PhibyWindowPrefs.MinWidth * scale);
        var max = (int)(work.Width * PhibyWindowPrefs.MaxWidthPercent / 100.0);
        return Math.Clamp(raw, Math.Min(min, max), Math.Max(min, max));
    }

    /// <summary>Le rectangle du panneau en fraction de l'écran (0..1), pour l'aperçu des réglages.</summary>
    public static (double X, double Y, double W, double H) Preview(PhibyWindowPrefs prefs, double screenW = 1920, double screenH = 1040, bool wide = false)
    {
        var work = new PixelRect(0, 0, (int)screenW, (int)screenH);
        var r = Compute(prefs with { Floating = false }, work, 1.0, new MonitorMemory(), wide);
        return (r.X / screenW, r.Y / screenH, r.Width / screenW, r.Height / screenH);
    }

    /// <summary>Le bord (côté « right » ou « left ») d'où le panneau glisse : le côté choisi, ou le plus proche en mode libre.</summary>
    public static string SlideSide(PhibyWindowPrefs prefs, PixelRect work, PixelRect target) =>
        prefs.Floating ? (target.X + target.Width / 2 < work.X + work.Width / 2 ? "left" : "right") : prefs.Side;

    /// <summary>Durée (ms) de l'arrivée selon l'animation choisie ; 0 = aucune. « Réduire les mouvements » du système l'emporte toujours (<paramref name="motion"/> faux).</summary>
    public static int SlideMilliseconds(PhibyWindowPrefs prefs, bool motion, bool leaving = false)
    {
        if (!motion || prefs.Animation == "none") return 0;
        var soft = leaving ? 220 : 300;
        return prefs.Animation == "vivid" ? soft / 2 : soft;
    }

    /// <summary>
    /// Que faire du panneau quand une séance est ouverte : « allow » (rien de particulier), « shrink », « hide » (ne pas ouvrir / se cacher) ou « focus » (compact + discret).
    /// </summary>
    public static string WhenBusy(PhibyWindowPrefs prefs, bool sessionOpen) => sessionOpen ? prefs.WhenBusy switch { "shrink" => "shrink", "hide" => "hide", "focus" => "focus", _ => "allow" } : "allow";

    /// <summary>Faut-il se cacher maintenant (perte de focus) ? Pure : l'application lui passe le temps écoulé depuis la perte de focus.</summary>
    public static bool ShouldAutoHide(PhibyWindowPrefs prefs, bool focused, bool busyWithAction, TimeSpan unfocusedFor) =>
        prefs.AutoHide && !focused && !busyWithAction && unfocusedFor >= TimeSpan.FromSeconds(prefs.AutoHideSeconds);

    /// <summary>Le curseur est-il collé au bord de l'écran où le panneau se cache (ouverture au survol) ? Marge de 2 pixels ; le coin haut ou bas est exclu (les coins ont leurs propres usages Windows).</summary>
    public static bool AtHotEdge(PhibyWindowPrefs prefs, PixelRect monitor, int cursorX, int cursorY)
    {
        if (!prefs.EdgeHover) return false;
        var onEdge = prefs.Side == "left" ? cursorX <= monitor.X + 1 : cursorX >= monitor.Right - 2;
        return onEdge && cursorY > monitor.Y + 40 && cursorY < monitor.Bottom - 40 && cursorY >= monitor.Y && cursorY < monitor.Bottom;
    }

    /// <summary>Position de la calculatrice par rapport au panneau : « left » ou « right » du panneau.</summary>
    public static string CalculatorSide(PhibyWindowPrefs prefs, PixelRect panel, PixelRect work, int calcWidth)
    {
        var wanted = prefs.CalcSide != "auto" ? prefs.CalcSide : (panel.X + panel.Width / 2 >= work.X + work.Width / 2 ? "left" : "right");
        // Pas de place du côté voulu : l'autre côté.
        if (wanted == "left" && panel.X - calcWidth - 12 < work.X) return "right";
        if (wanted == "right" && panel.Right + calcWidth + 12 > work.Right) return "left";
        return wanted;
    }
}

/// <summary>Règles du raccourci global : combinaisons qui casseraient Windows ou la saisie, et conflits avec les autres raccourcis de Nemo. Pure, testable.</summary>
public static class HotkeyRules
{
    /// <summary>Raccourcis que Windows ou presque toutes les applications utilisent : refusés d'emblée (un message en français dit pourquoi).</summary>
    public static string? Reserved(Hotkey hotkey)
    {
        var m = hotkey.Modifiers;
        var vk = hotkey.VirtualKey;
        if (m == Hotkey.Alt && vk is 0x73 or 0x09) return "Alt+F4 / Alt+Tab sont réservés par Windows.";
        if (m == Hotkey.Ctrl && vk is 'C' or 'V' or 'X' or 'Z' or 'Y' or 'A' or 'S' or 'F') return "Cette combinaison est celle de la copie, du collage ou de la recherche : elle te gênerait partout.";
        if (m == Hotkey.Ctrl && vk == 0x20) return "Ctrl+Espace est utilisé par le clavier Windows.";
        if ((m & Hotkey.Win) != 0 && vk is 'L' or 'D' or 'E' or 'R') return "Win + L, D, E et R sont réservés par Windows.";
        if (m == (Hotkey.Ctrl | Hotkey.Shift) && vk == 0x1B) return "Ctrl+Maj+Échap ouvre le gestionnaire de tâches.";
        if (m == Hotkey.Shift) return "Maj + une touche, c'est juste une majuscule : ajoute Ctrl ou Alt.";
        return null;
    }

    /// <summary>Pourquoi ce raccourci ne convient pas (réservé, ou déjà pris par un autre raccourci de Nemo : nom → combinaison), sinon null.</summary>
    public static string? Problem(Hotkey hotkey, IEnumerable<KeyValuePair<string, Hotkey>> others)
    {
        if (Reserved(hotkey) is { } reserved) return reserved;
        foreach (var other in others)
            if (other.Value == hotkey) return $"Déjà utilisé par {other.Key} dans Nemo.";
        return null;
    }

    /// <summary>
    /// Construit un raccourci depuis ce que la capture a vu (modificateurs + code de touche Windows). Faux : pas de modificateur, ou touche que le format ne sait pas
    /// écrire (lettres, chiffres, F1 à F12, Espace, Tab, Entrée, ²).
    /// </summary>
    public static bool TryFromCapture(int modifiers, int virtualKey, out Hotkey hotkey)
    {
        hotkey = default;
        if (modifiers == 0) return false;
        var candidate = new Hotkey(modifiers & 15, virtualKey);
        // Le texte affiché doit être relisible : on passe par l'aller-retour Display -> TryParse.
        if (!Hotkey.TryParse(candidate.Display(), out var parsed) || parsed != candidate) return false;
        hotkey = candidate;
        return true;
    }
}
