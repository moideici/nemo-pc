using System.Globalization;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Security;

/// <summary>
/// Validation STRICTE des domaines qui finissent dans le fichier <c>hosts</c> (écrit par un processus administrateur, voir
/// <c>NemoPcHostsHelper</c>). Une seule règle : seul un nom d'hôte DNS ordinaire passe. Sont refusés : espaces, retours à la
/// ligne, tabulations, caractères de contrôle, <c>#</c> (commentaire hosts), adresses IP, noms sans point, <c>localhost</c>,
/// étiquettes vides ou de plus de 63 caractères, noms de plus de 253 caractères. Les noms internationaux (IDN) sont
/// convertis en punycode (<c>xn--…</c>) AVANT le contrôle : ce qui est écrit est toujours de l'ASCII « lettres, chiffres,
/// tirets, points ». Utilisé des deux côtés : l'app (qui prépare la liste) et le surveillant élevé (qui ne fait confiance à
/// personne et revalide tout).
/// </summary>
public static class HostsDomains
{
    /// <summary>Au-delà, la demande est tronquée : une liste de blocage normale fait quelques dizaines de domaines.</summary>
    public const int MaxDomains = 1000;
    public const int MaxLength = 253;

    // Étiquettes LDH de 1 à 63 caractères, sans tiret au début ni à la fin ; TLD alphabétique ou punycode.
    private static readonly Regex Hostname = new(
        @"^(?=.{4,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{1,59})$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(100));

    private static readonly IdnMapping Idn = new() { UseStd3AsciiRules = true, AllowUnassigned = false };

    /// <summary>Le domaine sous sa forme écrite dans hosts (minuscules, punycode, sans point final), ou null s'il n'est pas un
    /// nom d'hôte valide. Ne « répare » jamais un domaine suspect : un seul caractère interdit et tout est refusé.</summary>
    public static string? Normalize(string? raw)
    {
        if (raw is null) return null;
        var value = raw.Trim();
        if (value.Length == 0 || value.Length > MaxLength + 1) return null;
        foreach (var c in value)
        {
            // Rien qui puisse couper une ligne, ajouter un champ ou un commentaire : ce contrôle passe AVANT la conversion IDN.
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '#' || c == (char)0x2028 || c == (char)0x2029 || c == (char)0xFEFF) return null;
            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) return null;
        }
        if (value.EndsWith('.')) value = value[..^1];
        if (value.Length == 0) return null;

        string ascii;
        if (value.All(c => c < 0x80)) ascii = value.ToLowerInvariant();
        else
        {
            try { ascii = Idn.GetAscii(value).ToLowerInvariant(); }
            catch (ArgumentException) { return null; }
        }

        if (ascii.Length > MaxLength) return null;
        if (ascii == "localhost" || ascii.EndsWith(".localhost", StringComparison.Ordinal)) return null;
        try
        {
            return Hostname.IsMatch(ascii) ? ascii : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>Trie une demande : domaines valides (normalisés, dédoublonnés, au plus <see cref="MaxDomains"/>) et rejetés
    /// (pour le journal, tronqués et nettoyés : jamais une valeur brute recopiée telle quelle).</summary>
    public static (IReadOnlyList<string> Accepted, IReadOnlyList<string> Rejected) Sanitize(IEnumerable<string?>? domains)
    {
        var accepted = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rejected = new List<string>();
        foreach (var raw in domains ?? [])
        {
            var normalized = Normalize(raw);
            if (normalized is null)
            {
                if (rejected.Count < 20) rejected.Add(ForLog(raw));
                continue;
            }
            if (accepted.Count >= MaxDomains)
            {
                if (rejected.Count < 20) rejected.Add("(liste trop longue) " + normalized);
                continue;
            }
            if (seen.Add(normalized)) accepted.Add(normalized);
        }
        return (accepted, rejected);
    }

    /// <summary>Une valeur rejetée, lisible dans un journal sans pouvoir y injecter de ligne.</summary>
    public static string ForLog(string? raw)
    {
        if (raw is null) return "(null)";
        var cleaned = new string(raw.Take(80).Select(c => c < 0x20 || c == 0x7F || char.IsControl(c) || char.IsWhiteSpace(c) && c != ' ' ? '?' : c).ToArray());
        return raw.Length > 80 ? cleaned + "…" : cleaned;
    }
}
