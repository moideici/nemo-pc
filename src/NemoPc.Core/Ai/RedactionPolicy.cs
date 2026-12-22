using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

/// <summary>
/// La rédaction longue (question ouverte rédigée, synthèse, paragraphe argumenté, problème sur documents à rédiger) n'est proposée QUE si un contrôle de la même
/// matière tombe dans les 3 jours (demande du 22/12/2026). La règle est écrite UNE fois côté serveur (nemo-https, <c>redaction.js</c>) et imposée par
/// <c>publish_session</c> / <c>publish_exercise</c> ; ici : la consigne du modèle, et le garde-fou qui l'empêche de s'accorder lui-même l'exception
/// <c>redactionAsked</c> — elle n'existe que si l'élève a demandé une rédaction dans sa demande.
/// </summary>
public static class RedactionPolicy
{
    public const int WindowDays = 3;

    public const string Directive =
        "RÉDACTION : une question ouverte rédigée, une synthèse, un paragraphe argumenté ou un problème sur documents à rédiger ne se propose QUE si un contrôle (DS, évaluation) " +
        "de la MÊME matière tombe dans les 3 jours (le brief le dit : redaction, declaredExams) ; sinon des formats actifs et courts (calcul, trous, frise, repérer l'erreur…). " +
        "Quelques mots (un calcul, un mot, une date) ne sont pas une rédaction. N'écris redactionAsked:true que si l'élève a EXPLICITEMENT demandé une rédaction dans sa demande.";

    // Une demande explicite : un verbe de demande, puis (à quelques mots) une rédaction, une synthèse, un paragraphe, une dissertation, un commentaire ou une question ouverte.
    private static readonly Regex Asked = new(
        @"\b(?:fais|fait|faire|prépare|prepare|donne|écris|ecris|génère|genere|propose|veux|voudrais|souhaite|besoin d|entraîne|entraine)\b[^.\n]{0,50}?\b(?:r[ée]daction|synth[èe]se|paragraphe argument|dissertation|commentaire (?:compos|de texte)|question ouverte|r[ée]ponse r[ée]dig|devoir [àa] rendre)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>L'élève a-t-il demandé une rédaction dans sa demande (le prompt de la construction) ?</summary>
    public static bool AskedExplicitly(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        try { return Asked.IsMatch(prompt); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>
    /// Les arguments de publication sans <c>redactionAsked:true</c> quand l'élève n'a rien demandé de tel, ou null s'il n'y a rien à retirer. Le modèle ne se donne pas l'exception à lui-même.
    /// </summary>
    public static string? StripUnasked(string argumentsJson, bool asked)
    {
        if (asked) return null;
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson) is not JsonObject node) return null;
            if (node["redactionAsked"] is not JsonValue flag) return null;
            var on = flag.TryGetValue<bool>(out var b) ? b : flag.TryGetValue<string>(out var text) && text.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (!on) return null;
            node.Remove("redactionAsked");
            return node.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
