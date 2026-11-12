using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Startup;

public sealed record SubjectTint(Rgba Background, Rgba Ink, Rgba Dot);

/// <summary>Teintes Sobre et classification ordonnée de brand.js, sans dépendance graphique.</summary>
public static class SubjectTints
{
    private static readonly (string Key, string Pattern, string Light, string Dark)[] Entries =
    [
        ("maths", "math", "#E3ECF4 #1F4E79 #2F6BA3", "#1B2B3A #A9CBEA #6FA8DC"),
        ("francais", "fran|lettre|lecture", "#F1E6EE #7A2F5A #A8467F", "#33202D #E8B3D0 #CF7FAC"),
        ("svt", "svt|bio|vie et de la terre|science", "#E1EFE7 #1F6B47 #2F8A5E", "#1B2F25 #9ED8B8 #5FB88A"),
        ("histgeo", "hist|geo|emc|civique", "#F2EBD9 #6B4E0F #A67D1E", "#332B17 #E6CC8A #C9A23F"),
        ("anglais", "angl|anglais|langue|espagnol|allemand|latin", "#E8E6F4 #4A3F8F #6C5FBF", "#25213D #C3BCF0 #9488DC"),
        ("eps", @"\beps\b|sport|education physique", "#E9ECEF #3F4A55 #66727E", "#222A31 #BCC6CF #8A97A4"),
        ("physique", "phys|chim|techno", "#DDEEF0 #19666F #2A8E9B", "#17303A #92D6DF #4FB5C3"),
        ("arts", @"\barts?\b|dessin|musique|theatre|cinema", "#F4E5DC #8A4520 #C2622D", "#38261C #F0BC9C #D98458")
    ];

    public static string? Classify(string? subject)
    {
        var normalized = new string((subject ?? "").Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        foreach (var entry in Entries)
            if (Regex.IsMatch(normalized, entry.Pattern, RegexOptions.CultureInvariant | RegexOptions.ECMAScript)) return entry.Key;
        return null;
    }

    public static SubjectTint? ForSubject(string? subject, bool dark)
    {
        var key = Classify(subject);
        foreach (var entry in Entries)
        {
            if (entry.Key != key) continue;
            var colors = (dark ? entry.Dark : entry.Light).Split(' ').Select(s => Rgba.Parse(s)!.Value).ToArray();
            return new(colors[0], colors[1], colors[2]);
        }
        return null;
    }
}
