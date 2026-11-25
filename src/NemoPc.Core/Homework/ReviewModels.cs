using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NemoPc.Core.Homework;

/// <summary>Ce que la relecture dit d'une remarque : à corriger (bloquant), à améliorer, bien.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemarkKind { Fix, Improve, Good }

/// <summary>
/// Une remarque de la relecture (plan §6.1) : OÙ (partie, page, ligne), un court EXTRAIT, POURQUOI, une PISTE pour corriger. Jamais le texte corrigé :
/// il n'y a tout simplement pas de champ pour le recevoir (voir <see cref="ReviewParser"/>).
/// </summary>
public sealed record ReviewRemark(RemarkKind Kind, string Where, string Quote, string Why, string Hint, bool Uncertain = false);

/// <summary>Une source de la relecture : consigne, fichier ouvert, écran, cours ; <see cref="State"/> = « read » (lue), « denied » (droit non coché), « unavailable » (rien à lire).</summary>
public sealed record ReviewSource(string Key, string Label, string State, string? Detail = null);

public sealed record ReviewResult(IReadOnlyList<string> Criteria, IReadOnlyList<ReviewRemark> Remarks, IReadOnlyList<ReviewSource> Sources, string Provider, DateTimeOffset At)
{
    public int Count(RemarkKind kind, IReadOnlyCollection<int>? resolved = null) =>
        Remarks.Where((r, i) => r.Kind == kind && resolved?.Contains(i) != true).Count();

    /// <summary>« notyet » (au moins une remarque à corriger non réglée), « almost » (seulement des améliorations), « ready » (prêt à rendre). Calculé ICI, jamais pris tel quel du modèle.</summary>
    public string Verdict(IReadOnlyCollection<int>? resolved = null) =>
        Count(RemarkKind.Fix, resolved) > 0 ? "notyet" : Count(RemarkKind.Improve, resolved) > 0 ? "almost" : "ready";

    /// <summary>La phrase de la notification Windows : « relecture prête : 2 à corriger, 1 à améliorer ».</summary>
    public string Summary(IReadOnlyCollection<int>? resolved = null)
    {
        var fix = Count(RemarkKind.Fix, resolved);
        var imp = Count(RemarkKind.Improve, resolved);
        if (fix == 0 && imp == 0) return "relecture prête : prêt à rendre";
        var parts = new List<string>();
        if (fix > 0) parts.Add($"{fix} à corriger");
        if (imp > 0) parts.Add($"{imp} à améliorer");
        return "relecture prête : " + string.Join(", ", parts);
    }
}

/// <summary>Le résultat de la lecture de la réponse du modèle : une relecture exploitable, ou la raison pour laquelle elle ne l'est pas.</summary>
public sealed record ReviewParse(ReviewResult? Result, string? Problem, int Dropped);

/// <summary>
/// Lit et VALIDE la réponse du modèle (JSON). Ce qui n'est pas une remarque complète est écarté plutôt que montré : une remarque sans lieu ou sans raison
/// ne dit pas à l'élève quoi faire ; un type inconnu non plus. Seuls les champs prévus passent (kind, where, quote, why, hint, uncertain) : un champ « correction »,
/// « corrige » ou « texte_corrige » que le modèle ajouterait malgré la consigne est ignoré, et un passage réécrit glissé dans une piste est coupé (<see cref="Guard"/>).
/// </summary>
public static class ReviewParser
{
    public const int MaxRemarks = 12, MaxCriteria = 8, MaxWhere = 100, MaxQuote = 160, MaxWhy = 300, MaxHint = 200;

    public static ReviewParse Parse(string? modelText, IReadOnlyList<ReviewSource> sources, string provider, DateTimeOffset now)
    {
        if (ExtractJson(modelText) is not { } json) return new ReviewParse(null, "La réponse du modèle n'est pas un JSON.", 0);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("remarks", out var list) || list.ValueKind != JsonValueKind.Array)
                return new ReviewParse(null, "Le JSON n'a pas de liste « remarks ».", 0);
            var remarks = new List<ReviewRemark>();
            var dropped = 0;
            var seen = new HashSet<string>();
            foreach (var e in list.EnumerateArray())
            {
                if (ReadRemark(e) is not { } remark) { dropped++; continue; }
                if (!seen.Add($"{remark.Kind}|{remark.Where}|{remark.Why}")) continue;
                if (remarks.Count >= MaxRemarks) { dropped++; continue; }
                remarks.Add(remark);
            }
            if (remarks.Count == 0 && dropped > 0) return new ReviewParse(null, $"{dropped} remarque(s) refusée(s) (sans lieu, sans raison ou de type inconnu) : rien d'exploitable.", dropped);
            var criteria = new List<string>();
            if (root.TryGetProperty("criteria", out var crit) && crit.ValueKind == JsonValueKind.Array)
                foreach (var c in crit.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.String && Cut(c.GetString(), 120) is { Length: > 0 } text && criteria.Count < MaxCriteria) criteria.Add(text);
            // À corriger d'abord, puis à améliorer, puis bien : l'ordre de lecture (le tri est stable, l'ordre du modèle est gardé dans chaque classe).
            var ordered = remarks.OrderBy(r => r.Kind).ToList();
            return new ReviewParse(new ReviewResult(criteria, ordered, sources, provider, now), null, dropped);
        }
        catch (JsonException ex)
        {
            return new ReviewParse(null, "JSON invalide : " + ex.Message, 0);
        }
    }

    private static ReviewRemark? ReadRemark(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        if (KindOf(Str(e, "kind")) is not { } kind) return null;
        var where = Cut(Str(e, "where"), MaxWhere);
        var why = Cut(Str(e, "why"), MaxWhy);
        if (where.Length == 0 || why.Length == 0) return null; // « remarque sans lieu » (ou sans raison) : écartée
        var quote = Cut(Str(e, "quote"), MaxQuote);
        var hint = Cut(Guard(Str(e, "hint")), MaxHint);
        var uncertain = e.TryGetProperty("uncertain", out var u) && u.ValueKind == JsonValueKind.True;
        return new ReviewRemark(kind, where, quote, why, kind == RemarkKind.Good ? "" : hint, uncertain);
    }

    public static RemarkKind? KindOf(string? text) => (text ?? "").Trim().ToLowerInvariant().Replace(' ', '-').Replace('à', 'a') switch
    {
        "fix" or "a-corriger" or "error" or "erreur" => RemarkKind.Fix,
        "imp" or "improve" or "a-ameliorer" or "improvement" => RemarkKind.Improve,
        "good" or "bien" or "ok" => RemarkKind.Good,
        _ => null
    };

    /// <summary>
    /// « Jamais le texte corrigé » : une piste donne une direction, pas la phrase réécrite. Un passage entre guillemets de plus de 60 caractères (une phrase refaite)
    /// est remplacé par « … » ; une piste qui annonce une version corrigée est vidée.
    /// </summary>
    public static string Guard(string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint)) return "";
        var text = hint.Trim();
        var lowered = text.ToLowerInvariant();
        if (lowered.StartsWith("version corrigée") || lowered.StartsWith("texte corrigé") || lowered.StartsWith("corrigé :") || lowered.StartsWith("corrected")) return "";
        var sb = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var open = text[i];
            var close = open switch { '«' => '»', '"' => '"', '“' => '”', _ => '\0' };
            if (close != '\0' && text.IndexOf(close, i + 1) is var end and > 0 && end - i - 1 > 60)
            {
                sb.Append(open).Append('…').Append(close);
                i = end + 1;
                continue;
            }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Cut(string? text, int max)
    {
        var flat = string.Join(' ', (text ?? "").Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        return flat.Length <= max ? flat : flat[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>Le premier objet JSON de la réponse, même entouré de texte ou d'une clôture de code (équilibre des accolades, chaînes respectées).</summary>
    public static string? ExtractJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.IndexOf('{');
        while (start >= 0)
        {
            var depth = 0;
            var inString = false;
            for (var i = start; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0) return text[start..(i + 1)];
            }
            start = text.IndexOf('{', start + 1);
        }
        return null;
    }
}
