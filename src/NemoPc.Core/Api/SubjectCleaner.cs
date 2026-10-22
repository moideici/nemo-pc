using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Api;

/// <summary>
/// Un filet de sécurité pour l'accueil : les matières d'un élève sont une douzaine, mais le champ « matière » d'un exercice est du texte libre écrit par l'assistant
/// (« Révisions multi-matières », « révision multi-matières », un titre…), et chaque variante devenait une carte (des centaines). Le serveur range désormais
/// les résultats sous la bonne matière (nemo-https, <c>subjects.js</c>) ; ici, même avec un serveur pas encore à jour : les variantes d'écriture sont fusionnées, ce
/// qui n'est pas une matière est écarté, et il n'y a jamais plus de <see cref="MaxCards"/> cartes. Rien n'est jamais supprimé côté serveur : seule l'affichage change.
/// </summary>
public static class SubjectCleaner
{
    public const int MaxCards = 12;

    private static readonly Regex[] Generic =
    [
        new(@"multi[\s-]*mati", RegexOptions.Compiled),
        new(@"^revisions?$", RegexOptions.Compiled),
        new(@"^revisions?\s+(generale|generales|du jour|mixte|mixtes|diverses)$", RegexOptions.Compiled),
        new(@"^(divers|diverses|autre|autres|mixte|mixtes|general|generale|generales|toutes?|tout|matieres?|matiere)$", RegexOptions.Compiled),
        new(@"^toutes?\s+(les\s+)?matieres?$", RegexOptions.Compiled),
        new(@"^(parcours|session|seance|echauffement|mise en pratique|pratique|exercices?|qcm|cours|lecon|fiche)$", RegexOptions.Compiled),
        new(@"^(session|parcours|seance)\s", RegexOptions.Compiled)
    ];

    // Les écritures usuelles d'une même matière, ramenées à une racine (mêmes que le serveur).
    private static readonly Dictionary<string, string> Stems = new()
    {
        ["maths"] = "math", ["math"] = "math", ["mathematiques"] = "math", ["mathematique"] = "math",
        ["histoire"] = "hg", ["hist"] = "hg", ["geographie"] = "hg", ["geo"] = "hg", ["hg"] = "hg",
        ["physique"] = "pc", ["phys"] = "pc", ["chimie"] = "pc", ["pc"] = "pc", ["pct"] = "pc",
        ["francais"] = "fr", ["fr"] = "fr", ["lettres"] = "fr",
        ["anglais"] = "en", ["ang"] = "en", ["english"] = "en",
        ["espagnol"] = "es", ["esp"] = "es", ["allemand"] = "de", ["all"] = "de",
        ["philosophie"] = "philo", ["philo"] = "philo", ["informatique"] = "nsi", ["nsi"] = "nsi",
        ["economie"] = "ses", ["ses"] = "ses", ["eps"] = "eps", ["sport"] = "eps"
    };

    private static readonly HashSet<string> Noise = ["lv1", "lv2", "lv3", "specialite", "option", "et", "de", "du", "des", "la", "le", "les", "en", "d", "l", "cours", "revision", "revisions"];

    /// <summary>Clé de comparaison : sans accents ni casse, espaces normalisés.</summary>
    public static string Key(string? text)
    {
        var decomposed = (text ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return Regex.Replace(sb.ToString().ToLowerInvariant(), @"\s+", " ").Trim();
    }

    public static bool IsGeneric(string? text)
    {
        var key = Key(text);
        return key.Length == 0 || Generic.Any(rx => rx.IsMatch(key));
    }

    /// <summary>La clé de fusion : l'ensemble des racines des mots (« Histoire-Géo », « histoire géographie » et « Histoire » donnent la même).</summary>
    private static string StemKey(string text)
    {
        var stems = Regex.Split(Key(text), @"[^a-z0-9]+")
            .Where(t => t.Length > 0 && !Noise.Contains(t))
            .Select(t => Stems.TryGetValue(t, out var stem) ? stem : t)
            .Distinct().OrderBy(t => t, StringComparer.Ordinal);
        return string.Join('|', stems);
    }

    /// <summary>Fusionne les variantes, écarte ce qui n'est pas une matière, garde les <see cref="MaxCards"/> plus récentes.</summary>
    public static IReadOnlyList<SubjectCard> Clean(IReadOnlyList<SubjectCard> cards)
    {
        var groups = new Dictionary<string, List<SubjectCard>>();
        foreach (var card in cards)
        {
            if (IsGeneric(card.Subject)) continue;
            var key = StemKey(card.Subject);
            if (key.Length == 0) continue;
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(card);
        }
        var merged = groups.Values.Select(Merge).ToList();
        return merged
            .OrderByDescending(c => c.LastAt ?? "", StringComparer.Ordinal)
            .ThenBy(c => c.Subject, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxCards)
            .ToList();
    }

    /// <summary>Une seule carte pour toutes les variantes : le nom de la plus fournie, le total des résultats, et le dernier score de la plus récente.</summary>
    private static SubjectCard Merge(List<SubjectCard> variants)
    {
        if (variants.Count == 1) return variants[0];
        var name = variants.OrderByDescending(v => v.Sessions).ThenBy(v => v.Subject.Length).First();
        var latest = variants.OrderByDescending(v => v.LastAt ?? "", StringComparer.Ordinal).First();
        return name with
        {
            Latest = latest.Latest, Trend = latest.Trend, Points = latest.Points,
            Sessions = variants.Sum(v => v.Sessions), LastAt = latest.LastAt
        };
    }
}
