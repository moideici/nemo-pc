namespace NemoPc.Core.Startup;

/// <summary>La règle de date d'une fête : jour fixe, décalage par rapport à Pâques, ou Nouvel an chinois (table).</summary>
public abstract record EventRule
{
    public sealed record Fixed(int Month, int Day) : EventRule;
    public sealed record Easter(int Offset) : EventRule;
    public sealed record ChineseNewYear : EventRule;
}

/// <summary>Une fête et son thème (même catalogue que <c>nemo-https/src/themeEvents.js</c>) : <c>Before</c> / <c>After</c> = jours autour du jour J où le thème s'applique tout seul.</summary>
public sealed record NativeThemeEvent(string Id, string Name, string Emoji, string Note, EventRule Rule, int Before, int After, IReadOnlyList<string> Swatch, IReadOnlyDictionary<string, string> Vars)
{
    /// <summary>Le thème de la fête sous la forme d'un thème natif (jours = 0 : jamais verrouillé), prêt pour <see cref="NativeThemes.Style"/> et la charte.</summary>
    public NativeTheme ToTheme() => new(Id, Name, 0, Note, Vars.TryGetValue("color-scheme", out var cs) && cs == "dark", Swatch, Vars);
}

/// <summary>La fenêtre (bornes incluses) pendant laquelle une fête s'applique.</summary>
public readonly record struct EventWindow(string Id, DateOnly From, DateOnly To)
{
    public bool Contains(DateOnly day) => day >= From && day <= To;
}

/// <summary>
/// Les 21 thèmes de fête du site : ils passent AUTOMATIQUEMENT au-dessus de tous les autres thèmes pendant la fenêtre [jour J − avant, jour J + après] (date de Paris), sauf si
/// l'élève les a coupés. Pâques est calculé, le Nouvel an chinois vient d'une table jusqu'en 2040 (hors table : pas de fête cette année-là). Pur et testé.
/// </summary>
public static class NativeThemeEvents
{
    private static readonly Dictionary<int, DateOnly> ChineseNewYearTable = new()
    {
        [2024] = new(2024, 2, 10), [2025] = new(2025, 1, 29), [2026] = new(2026, 2, 17), [2027] = new(2027, 2, 6), [2028] = new(2028, 1, 26), [2029] = new(2029, 2, 13),
        [2030] = new(2030, 2, 3), [2031] = new(2031, 1, 23), [2032] = new(2032, 2, 11), [2033] = new(2033, 1, 31), [2034] = new(2034, 2, 19), [2035] = new(2035, 2, 8),
        [2036] = new(2036, 1, 28), [2037] = new(2037, 2, 15), [2038] = new(2038, 2, 4), [2039] = new(2039, 1, 24), [2040] = new(2040, 2, 12)
    };

    /// <summary>Dimanche de Pâques (calendrier grégorien, algorithme de Meeus/Jones/Butcher).</summary>
    public static DateOnly EasterSunday(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100;
        int d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30, i = c / 4, k = c % 4;
        int l = (32 + 2 * e + 2 * i - h - k) % 7, m = (a + 11 * h + 22 * l) / 451;
        int month = (h + l - 7 * m + 114) / 31, day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }

    /// <summary>Premier jour du Nouvel an chinois ; null hors de la table (2024-2040).</summary>
    public static DateOnly? ChineseNewYear(int year) => ChineseNewYearTable.TryGetValue(year, out var d) ? d : null;

    private const string Serif = "serif";
    private const string Mono = "mono";

    // Même construction que « mk » du site : les variables CSS d'un thème de fête (les polices en clés « mono » / « serif » de la charte).
    private static Dictionary<string, string> Mk(bool dark, string bg, string card, string text, string sub, string line, string border, string accent, string on, string accentBg,
        string radius = "14px", string stroke = "2px", string shadow = "3px 3px 0 rgba(0, 0, 0, 0.25)", string? font = null)
    {
        var v = new Dictionary<string, string>();
        if (dark) v["color-scheme"] = "dark";
        v["--bg"] = bg; v["--bg-card"] = card; v["--text"] = text; v["--text-secondary"] = sub; v["--line"] = line; v["--border"] = border;
        v["--accent"] = accent; v["--on-accent"] = on; v["--accent-bg"] = accentBg; v["--radius"] = radius; v["--stroke"] = stroke; v["--shadow"] = shadow; v["--grid"] = "transparent";
        if (font is not null) { v["--font-body"] = font; v["--font-display"] = font; }
        return v;
    }

    private static EventRule Day(int month, int day) => new EventRule.Fixed(month, day);

    public static readonly IReadOnlyList<NativeThemeEvent> Catalog =
    [
        new("fete-nouvel-an", "Nouvel an", "🎆", "Minuit passé : or et nuit profonde.", Day(1, 1), 1, 1, ["#0B1026", "#151C3A", "#FFD54A"],
            Mk(true, "#0B1026", "#151C3A", "#FFF8E1", "#E5D7A5", "#FFD54A", "#2C3566", "#FFD54A", "#0B1026", "#1F2850", "12px", shadow: "0 0 16px rgba(255, 213, 74, 0.4)")),
        new("fete-epiphanie", "Épiphanie", "👑", "La galette et sa fève.", Day(1, 6), 1, 1, ["#FFF6DA", "#FFFFFF", "#D9A400"],
            Mk(false, "#FFF6DA", "#FFFFFF", "#4A2F00", "#7A5A1F", "#4A2F00", "#F0DC9B", "#D9A400", "#FFFFFF", "#FFEFB0")),
        new("fete-nouvel-an-chinois", "Nouvel an chinois", "🧧", "Rouge et or, pour l'année qui commence.", new EventRule.ChineseNewYear(), 1, 2, ["#7A0C0C", "#9A1414", "#FFC83D"],
            Mk(true, "#7A0C0C", "#9A1414", "#FFF1D0", "#F6C8A0", "#FFC83D", "#B72A2A", "#FFC83D", "#7A0C0C", "#A81C1C", shadow: "4px 4px 0 #FFC83D")),
        new("fete-saint-valentin", "Saint-Valentin", "💘", "Rose tendre, coins ronds.", Day(2, 14), 1, 1, ["#FFF0F3", "#FFFFFF", "#E0306A"],
            Mk(false, "#FFF0F3", "#FFFFFF", "#5C1030", "#8A3A55", "#5C1030", "#F7C6D4", "#E0306A", "#FFFFFF", "#FFD9E4", "22px", shadow: "0 6px 0 rgba(224, 48, 106, 0.2)")),
        new("fete-mardi-gras", "Mardi gras", "🎭", "Violet, or et turquoise de carnaval.", new EventRule.Easter(-47), 1, 1, ["#2B1055", "#3C1A73", "#FFB400"],
            Mk(true, "#2B1055", "#3C1A73", "#FFF4FF", "#D9C2F5", "#00C2A8", "#5B2FA5", "#FFB400", "#2B1055", "#4D2490", "10px", shadow: "4px 4px 0 #00C2A8")),
        new("fete-pi-day", "Pi Day", "🥧", "3,14 : le jour des maths.", Day(3, 14), 1, 1, ["#0F1B2D", "#16273F", "#FF7AB6"],
            Mk(true, "#0F1B2D", "#16273F", "#E8F1FF", "#A9C2E6", "#7AD7FF", "#25406A", "#FF7AB6", "#0F1B2D", "#1B3356", "6px", font: Mono)),
        new("fete-saint-patrick", "Saint-Patrick", "☘️", "Tout en vert irlandais.", Day(3, 17), 1, 1, ["#0E3B1E", "#145229", "#7BE595"],
            Mk(true, "#0E3B1E", "#145229", "#E9FBE8", "#B4E3B8", "#7BE595", "#1F7A3E", "#7BE595", "#0E3B1E", "#1A6B35")),
        new("fete-printemps", "Printemps", "🌸", "Les premiers beaux jours.", Day(3, 20), 1, 1, ["#F3FFF0", "#FFFFFF", "#3DBE6C"],
            Mk(false, "#F3FFF0", "#FFFFFF", "#1F4D2B", "#4E7A5A", "#1F4D2B", "#CFEFC8", "#3DBE6C", "#FFFFFF", "#DDF8D6", "20px", shadow: "0 5px 0 rgba(61, 190, 108, 0.25)")),
        new("fete-poisson-avril", "Poisson d'avril", "🐟", "Bleu vif et rose corail. Rien n'est sérieux.", Day(4, 1), 1, 1, ["#E8F7FF", "#FFFFFF", "#FF6B6B"],
            Mk(false, "#E8F7FF", "#FFFFFF", "#0A3A5A", "#3F6C88", "#0A3A5A", "#BFE6F7", "#FF6B6B", "#FFFFFF", "#D5F1FF", "18px", shadow: "4px 4px 0 #0A3A5A")),
        new("fete-paques", "Pâques", "🐣", "Pastels de printemps, œufs et cloches.", new EventRule.Easter(0), 1, 1, ["#FFF9E6", "#FFFFFF", "#B58CF2"],
            Mk(false, "#FFF9E6", "#FFFFFF", "#4B3A6B", "#75679A", "#4B3A6B", "#F3E3B5", "#B58CF2", "#2C1B4B", "#F1E6FF", "24px", shadow: "0 6px 0 rgba(181, 140, 242, 0.3)")),
        new("fete-terre", "Jour de la Terre", "🌍", "Vert et bleu, pour la planète.", Day(4, 22), 1, 1, ["#EAF6EA", "#FFFFFF", "#2E8B57"],
            Mk(false, "#EAF6EA", "#FFFFFF", "#12351F", "#44704F", "#12351F", "#BFE3C4", "#2E8B57", "#FFFFFF", "#D8F0DC")),
        new("fete-livre", "Journée du livre", "📚", "Papier crème, encre brune.", Day(4, 23), 1, 1, ["#F6EFE2", "#FFFBF2", "#8C3B2E"],
            Mk(false, "#F6EFE2", "#FFFBF2", "#3A2A1A", "#6B5238", "#3A2A1A", "#E2D2B5", "#8C3B2E", "#FFFFFF", "#F1E2C8", "8px", font: Serif)),
        new("fete-travail", "1er mai", "💐", "Du muguet, tout en blanc et vert.", Day(5, 1), 1, 1, ["#F8FFF9", "#FFFFFF", "#2F9E5B"],
            Mk(false, "#F8FFF9", "#FFFFFF", "#1B3A2A", "#4B7360", "#1B3A2A", "#D4EEDA", "#2F9E5B", "#FFFFFF", "#E3F6E8", "18px")),
        new("fete-star-wars", "4 mai", "🚀", "Que la Force soit avec toi.", Day(5, 4), 1, 1, ["#05060A", "#0E1118", "#FFE81F"],
            Mk(true, "#05060A", "#0E1118", "#F5E9A8", "#BDB27A", "#FFE81F", "#2A2F3A", "#FFE81F", "#05060A", "#181C26", "2px", shadow: "none", font: Mono)),
        new("fete-musique", "Fête de la musique", "🎵", "Néons violets et cyan.", Day(6, 21), 1, 1, ["#1A0B2E", "#2A1347", "#FF4FA3"],
            Mk(true, "#1A0B2E", "#2A1347", "#FFF0FA", "#D9B8EE", "#3DF2E0", "#4A2A78", "#FF4FA3", "#1A0B2E", "#35195C", "8px", shadow: "0 0 14px rgba(61, 242, 224, 0.5)")),
        new("fete-14-juillet", "14 juillet", "🎇", "Bleu, blanc, rouge.", Day(7, 14), 1, 1, ["#F5F8FF", "#FFFFFF", "#E1202F"],
            Mk(false, "#F5F8FF", "#FFFFFF", "#0A1F5C", "#3F5190", "#0A1F5C", "#C9D6F5", "#E1202F", "#FFFFFF", "#E4ECFF", shadow: "4px 4px 0 #E1202F")),
        new("fete-rentree", "Rentrée", "🎒", "Cahier neuf et soleil de septembre.", Day(9, 1), 1, 2, ["#FFF7E0", "#FFFFFF", "#F28C28"],
            Mk(false, "#FFF7E0", "#FFFFFF", "#1D2A4D", "#4D5C84", "#1D2A4D", "#F3DCA7", "#F28C28", "#1D2A4D", "#FFE9B8")),
        new("fete-automne", "Automne", "🍂", "Brun, orange et feuilles mortes.", Day(9, 22), 1, 1, ["#3A1F0F", "#4D2A14", "#F28C28"],
            Mk(true, "#3A1F0F", "#4D2A14", "#FFF0DC", "#E6C9A5", "#E2A159", "#6B3E1F", "#F28C28", "#3A1F0F", "#5C3319")),
        new("fete-halloween", "Halloween", "🎃", "Citrouille et nuit violette. Une semaine d'ambiance.", Day(10, 31), 3, 1, ["#120A1F", "#1E1233", "#FF7A18"],
            Mk(true, "#120A1F", "#1E1233", "#FFE9D1", "#D9B79A", "#FF7A18", "#3A2360", "#FF7A18", "#120A1F", "#2A1A47", "8px", shadow: "4px 4px 0 #7A2EFF")),
        new("fete-lumieres", "Fête des lumières", "🕯️", "Des bougies sur la nuit.", Day(12, 8), 1, 1, ["#1B1203", "#2B1D08", "#FFB84D"],
            Mk(true, "#1B1203", "#2B1D08", "#FFF0C8", "#E3C98B", "#FFB84D", "#5A3E12", "#FFB84D", "#1B1203", "#3A2808", shadow: "0 0 16px rgba(255, 184, 77, 0.4)")),
        new("fete-noel", "Noël", "🎄", "Vert sapin et rouge. Toute la période.", Day(12, 25), 3, 1, ["#0F3B24", "#14502F", "#E63946"],
            Mk(true, "#0F3B24", "#14502F", "#FFF6E8", "#CFE8D2", "#FFD166", "#1F7A46", "#E63946", "#FFFFFF", "#1B6A3C", shadow: "4px 4px 0 #E63946")),
    ];

    public static NativeThemeEvent? ById(string? id) => Catalog.FirstOrDefault(e => e.Id == id);

    /// <summary>Le jour J d'une fête pour une année ; null si la règle n'a pas de date (Nouvel an chinois hors table).</summary>
    public static DateOnly? DayOf(NativeThemeEvent ev, int year) => ev.Rule switch
    {
        EventRule.Fixed f => new DateOnly(year, f.Month, f.Day),
        EventRule.Easter e => EasterSunday(year).AddDays(e.Offset),
        EventRule.ChineseNewYear => ChineseNewYear(year),
        _ => null
    };

    /// <summary>Les fenêtres des fêtes d'une année (une fête sans date cette année-là est absente).</summary>
    public static IReadOnlyList<EventWindow> Windows(int year)
    {
        var list = new List<EventWindow>();
        foreach (var ev in Catalog)
            if (DayOf(ev, year) is { } day) list.Add(new EventWindow(ev.Id, day.AddDays(-ev.Before), day.AddDays(ev.After)));
        return list;
    }

    /// <summary>La fenêtre d'une fête pour une année, ou null.</summary>
    public static EventWindow? WindowOf(NativeThemeEvent ev, int year) =>
        Windows(year).Where(w => w.Id == ev.Id).Select(w => (EventWindow?)w).FirstOrDefault();

    /// <summary>La fête active à une date de Paris (la première de la liste si deux se chevauchent), ou null. Regarde aussi l'année d'avant et d'après : une fête du 1er janvier déborde sur décembre.</summary>
    public static NativeThemeEvent? ActiveEvent(DateOnly parisDate)
    {
        var y = parisDate.Year;
        var windows = new List<EventWindow>();
        foreach (var year in new[] { y - 1, y, y + 1 })
            if (year is >= 1 and <= 9998) windows.AddRange(Windows(year));
        // L'ordre du catalogue décide en cas de chevauchement.
        foreach (var ev in Catalog)
            if (windows.Any(w => w.Id == ev.Id && w.Contains(parisDate))) return ev;
        return null;
    }

    /// <summary>Les variables du thème de fête traduites pour l'app (même traduction que les thèmes de série).</summary>
    public static ThemeStyle Style(NativeThemeEvent ev, bool systemDark) => NativeThemes.Style(ev.ToTheme(), systemDark);

    /// <summary>La date du jour à Paris (la fête suit l'heure de Paris, pas celle du PC).</summary>
    public static DateOnly ParisToday(DateTimeOffset now)
    {
        TimeZoneInfo? tz = null;
        foreach (var id in new[] { "Europe/Paris", "Romance Standard Time" })
        {
            try { tz = TimeZoneInfo.FindSystemTimeZoneById(id); break; }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        }
        var local = tz is null ? now.ToLocalTime() : TimeZoneInfo.ConvertTime(now, tz);
        return DateOnly.FromDateTime(local.DateTime);
    }
}
