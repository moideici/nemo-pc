using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

/// <summary>
/// La langue de tout ce que l'élève lit : le français, sauf en cours de langue (anglais, espagnol, allemand, italien…) où la consigne de l'exercice dit la langue.
/// Deux outils : la consigne ajoutée à chaque prompt système (<see cref="Directive"/>) et la vérification après coup (<see cref="Problem"/>), la même heuristique que
/// <c>languageProblem</c> du serveur (nemo-https, <c>qualitySecondPass.js</c> et <c>contentLint.js</c>) : un texte surtout fait de mots outils anglais est refusé.
/// </summary>
public static class LanguagePolicy
{
    public const string Directive =
        "LANGUE : tout ce que l'élève lit (questions, énoncés, propositions de réponse, consignes, indices, explications, corrections, titres, messages) est écrit en FRANÇAIS, " +
        "même si tes outils, tes sources ou la demande sont en anglais ; ne pose jamais une question en anglais. Seule exception : un cours de langue vivante (anglais, espagnol, allemand, italien…), " +
        "où la consigne de l'exercice dit dans quelle langue écrire le texte étudié et les réponses ; les consignes restent en français.";

    /// <summary>Ajoute la consigne de langue à la fin d'un prompt système.</summary>
    public static string WithDirective(string system) => system.Contains(Directive, StringComparison.Ordinal) ? system : system + "\n\n" + Directive;

    /// <summary>Redemande une réponse en français (une seule fois, voir <see cref="PhibyChat"/> et <see cref="BuildToolGuard"/>).</summary>
    public const string RedoInFrench = "Ta réponse n'est pas en français. Réécris-la entièrement en français (garde les mots d'une langue étudiée seulement si le cours est un cours de langue).";

    private static readonly Regex LivingLanguage = new("anglais|espagnol|allemand|italien|portugais|chinois|japonais|arabe|russe|latin|langue|lv[123]|english|spanish|german|italian", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex En = new(@"\b(?:the|what|which|is|are|of|and|derivative|how|does|with)\b", RegexOptions.IgnoreCase | RegexOptions.ECMAScript);
    private static readonly Regex Fr = new(@"\b(?:le|la|les|est|quel|quelle|de|des|et|du|une|un|que|qui)\b", RegexOptions.IgnoreCase | RegexOptions.ECMAScript);
    private static readonly Regex Math = new(@"\$[^$]*\$", RegexOptions.CultureInvariant);

    /// <summary>La matière est un cours de langue : le texte peut y être dans la langue étudiée.</summary>
    public static bool IsLivingLanguage(string? subject) => !string.IsNullOrWhiteSpace(subject) && LivingLanguage.IsMatch(subject);

    /// <summary>Le message à renvoyer au modèle si le texte n'est pas en français (hors cours de langue), sinon null.</summary>
    public static string? Problem(string? text, string? subject = null)
    {
        if (string.IsNullOrWhiteSpace(text) || IsLivingLanguage(subject)) return null;
        var plain = Math.Replace(text, " ");
        var en = En.Matches(plain).Count;
        var fr = Fr.Matches(plain).Count;
        return en >= 3 && en > fr ? $"Le texte n'est pas en français ({en} mots outils anglais pour {fr} français) : écris tout en français, sauf en cours de langue." : null;
    }

    private static readonly HashSet<string> NotText = new(StringComparer.OrdinalIgnoreCase) { "type", "id", "subject", "slot", "device", "dryRun", "op", "path", "difficulty" };

    /// <summary>
    /// Vérifie les textes d'un appel de publication (JSON). Un objet dont la matière est une langue vivante est ignoré avec tout ce qu'il contient ;
    /// les noms de champs, identifiants et formules entre dollars ne comptent pas. JSON illisible : null (le serveur le refusera lui-même).
    /// </summary>
    public static string? ProblemInJson(string? json, string? subject = null)
    {
        if (string.IsNullOrWhiteSpace(json) || IsLivingLanguage(subject)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var all = new StringBuilder();
            Collect(doc.RootElement, all);
            return Problem(all.ToString());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Collect(JsonElement element, StringBuilder into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("subject", out var s) && s.ValueKind == JsonValueKind.String && IsLivingLanguage(s.GetString())) return;
                foreach (var property in element.EnumerateObject())
                    if (!NotText.Contains(property.Name)) Collect(property.Value, into);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) Collect(item, into);
                break;
            case JsonValueKind.String:
                into.Append(element.GetString()).Append(' ');
                break;
        }
    }
}
