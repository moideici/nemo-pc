using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

public enum PublishKind
{
    /// <summary>Pas un outil de publication.</summary>
    NotPublish,
    /// <summary>publish_session avec dryRun:true, accepté : RIEN n'est publié.</summary>
    DryRunOk,
    /// <summary>publish_session avec dryRun:true, refusé : la séance est à corriger.</summary>
    DryRunRefused,
    /// <summary>Une vraie publication, réussie.</summary>
    Published,
    /// <summary>Une vraie publication, refusée par le serveur (rien n'est publié).</summary>
    Refused
}

/// <summary>
/// Lit le résultat d'un outil de publication. Avant le 24/11/2026, TOUT appel réussi de <c>publish_*</c> comptait comme « publié » : un
/// <c>dryRun:true</c> accepté (qui ne publie rien) arrêtait la construction sur un faux succès, et le modèle qui s'arrêtait juste après n'était
/// même pas relancé — la séance était « écrite mais jamais publiée ». Pur : testable sans réseau.
/// </summary>
public static class PublishDetector
{
    public static bool IsPublishTool(string name) => name.StartsWith("publish_", StringComparison.Ordinal);

    public static PublishKind Classify(string tool, string? argumentsJson, bool ok, string? resultText)
    {
        if (!IsPublishTool(tool)) return PublishKind.NotPublish;
        var dry = IsDryRun(argumentsJson) || ReportsDryRun(resultText);
        if (dry) return ok ? PublishKind.DryRunOk : PublishKind.DryRunRefused;
        return ok ? PublishKind.Published : PublishKind.Refused;
    }

    /// <summary>L'appel demande-t-il une simple vérification (<c>"dryRun": true</c>) ?</summary>
    public static bool IsDryRun(string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("dryRun", out var v)) return false;
            return v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static readonly Regex DryRunInResult = new("\"dryRun\"\\s*:\\s*true", RegexOptions.IgnoreCase);
    private static readonly Regex UrlInResult = new("\"exerciseUrl\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
    private static readonly Regex SlotMention = new("slot|créneau|creneau", RegexOptions.IgnoreCase);

    /// <summary>Le serveur dit lui-même que rien n'est publié (<c>"dryRun": true</c> dans sa réponse).</summary>
    public static bool ReportsDryRun(string? resultText) => resultText is not null && DryRunInResult.IsMatch(resultText);

    /// <summary>Le lien de la séance publiée (<c>exerciseUrl</c> de la réponse), ou null.</summary>
    public static string? UrlOf(string? resultText) =>
        resultText is not null && UrlInResult.Match(resultText) is { Success: true } m ? m.Groups[1].Value.Replace("\\/", "/") : null;

    public static bool MentionsSlot(string? text) => text is not null && SlotMention.IsMatch(text);
}

/// <summary>
/// Réduit un résultat d'outil trop gros pour la fenêtre du modèle SANS le casser : un JSON (le brief de <c>prepare_*</c>) reste un JSON valide, ses plus
/// longs textes (extraits de cours…) sont raccourcis jusqu'à tenir, la structure (parties, règles, exemples, avertissements) reste entière. Jamais
/// silencieux : une note dit combien a été retiré et comment relire la suite. Autre texte : début et fin gardés.
/// </summary>
public static class JsonShrinker
{
    private const int MinString = 1500;
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };

    public static string Fit(string text, int maxChars, out int omitted)
    {
        omitted = 0;
        if (text.Length <= maxChars) return text;
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException) { root = null; }
        if (root is JsonObject or JsonArray)
        {
            var best = ShrinkJson(root, text.Length, maxChars, out omitted);
            if (best is not null) return best;
        }
        return CutMiddle(text, maxChars, out omitted);
    }

    private static string? ShrinkJson(JsonNode root, int originalLength, int maxChars, out int omitted)
    {
        omitted = 0;
        var removed = 0;
        for (var i = 0; i < 400; i++)
        {
            var size = root.ToJsonString(Compact).Length;
            if (size + 200 <= maxChars)
            {
                omitted = Math.Max(removed, originalLength - size);
                if (removed > 0 && root is JsonObject obj)
                    obj["nemoNote"] = $"Résultat réduit par l'app (trop volumineux pour la fenêtre du modèle) : {removed} caractères de texte long ont été raccourcis (marqués « […tronqué] »). La structure est intacte ; pour relire un passage coupé, rappelle l'outil de lecture du cours avec `sections` ou `outline`.";
                return root.ToJsonString(Compact);
            }
            if (FindLongestString(root) is not { } longest || longest.Value.Length <= MinString) return null; // plus rien à raccourcir : coupe franche
            var keep = Math.Max(MinString, longest.Value.Length / 2);
            if (longest.Value.Length - keep < 200) keep = Math.Max(MinString, longest.Value.Length - 200);
            var shortened = longest.Value[..keep] + " […tronqué]";
            removed += longest.Value.Length - keep;
            longest.Set(shortened);
        }
        return null;
    }

    private readonly record struct StringRef(string Value, Action<string> Set);

    private static StringRef? FindLongestString(JsonNode root)
    {
        StringRef? best = null;
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var key in o.Select(kv => kv.Key).ToList())
                    {
                        var child = o[key];
                        if (child is JsonValue v && v.TryGetValue<string>(out var s)) Consider(s, value => o[key] = value);
                        else Walk(child);
                    }
                    break;
                case JsonArray a:
                    for (var i = 0; i < a.Count; i++)
                    {
                        var index = i;
                        var child = a[i];
                        if (child is JsonValue v && v.TryGetValue<string>(out var s)) Consider(s, value => a[index] = value);
                        else Walk(child);
                    }
                    break;
            }
        }
        void Consider(string value, Action<string> set)
        {
            if (best is null || value.Length > best.Value.Value.Length) best = new StringRef(value, set);
        }
        Walk(root);
        return best;
    }

    private static string CutMiddle(string text, int maxChars, out int omitted)
    {
        var budget = Math.Max(500, maxChars - 300);
        var head = budget * 7 / 10;
        var tail = budget - head;
        omitted = text.Length - head - tail;
        return text[..head] + $"\n\n[… {omitted} caractères omis par l'app : résultat trop volumineux pour la fenêtre du modèle. Rappelle l'outil avec des paramètres plus précis pour relire le passage utile …]\n\n" + text[^tail..];
    }
}

/// <summary>Réglages du garde-fou autour des outils Nemo pendant une construction.</summary>
/// <param name="Slot">Le créneau du planning visé : ajouté à la publication si le modèle l'oublie (le serveur y rattache la séance, sans doublon).</param>
/// <param name="MaxResultChars">Au-delà, un résultat est réduit (un brief fait au plus ~120 000 caractères côté serveur).</param>
/// <param name="TotalBudgetChars">Cumul des résultats lus : au-delà, les résultats suivants sont réduits à <paramref name="LateResultChars"/>.</param>
/// <param name="Compact">Version réduite (après un « trop volumineux ») : plafonds divisés.</param>
public sealed record BuildGuardOptions(string? Slot = null, int MaxResultChars = 130_000, int TotalBudgetChars = 420_000, int LateResultChars = 14_000, bool Compact = false)
{
    public int EffectiveMaxResult => Compact ? Math.Min(MaxResultChars, 55_000) : MaxResultChars;
    public int EffectiveTotal => Compact ? Math.Min(TotalBudgetChars, 200_000) : TotalBudgetChars;
    public int EffectiveLate => Compact ? Math.Min(LateResultChars, 6_000) : LateResultChars;
}

/// <summary>
/// Les outils du serveur Nemo, tels que le modèle les appelle pendant une construction, avec quatre garde-fous (tous testés) :
/// 1. un résultat trop gros est réduit sans être cassé (<see cref="JsonShrinker"/>), et le cumul est borné ;
/// 2. UNE seule publication : après une réussite, un second appel de publication n'atteint pas le serveur (« déjà publiée : ne republie pas ») ;
/// 3. le créneau du planning est ajouté à la publication si le modèle l'a oublié (jamais deux séances pour un créneau) ;
/// 4. une publication dont la réponse n'est jamais arrivée (réseau coupé) n'est pas rejouée à l'aveugle : le modèle doit d'abord vérifier
///    qu'elle n'est pas déjà publiée ; et un serveur Nemo injoignable deux fois de suite arrête la construction (reprise plus tard) au lieu de la laisser tourner à vide.
/// </summary>
public sealed class BuildToolGuard : IToolSource
{
    private readonly IToolSource _inner;
    private readonly BuildGuardOptions _options;
    private readonly Action<string>? _note;
    private int _totalChars;
    private bool _slotRejected;
    private int _consecutiveTransportFailures;

    public BuildToolGuard(IToolSource inner, BuildGuardOptions options, Action<string>? note = null)
    {
        _inner = inner;
        _options = options;
        _note = note;
    }

    /// <summary>Le lien de la séance publiée par CE modèle (null tant que rien n'est publié).</summary>
    public string? PublishedUrl { get; private set; }
    public bool Published { get; private set; }
    public int DryRunsRefused { get; private set; }
    public bool LastDryRunOk { get; private set; }
    /// <summary>Le serveur Nemo est injoignable (ou refuse l'app) au point d'arrêter la construction : la cause, classée.</summary>
    public BuildFailure? FatalFailure { get; private set; }
    public IReadOnlyList<LlmTool> Tools => _inner.Tools;
    public bool Owns(string toolName) => _inner.Owns(toolName);

    public async Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        var isPublish = PublishDetector.IsPublishTool(toolName);
        // Erreurs de forme courantes des petits modèles, corrigées ici plutôt que refusées : « items » écrit comme un texte JSON, « dryRun » comme le texte « true ».
        if (isPublish && NormalizeArguments(argumentsJson) is { } fixedArguments) argumentsJson = fixedArguments;
        var dry = isPublish && PublishDetector.IsDryRun(argumentsJson);
        if (isPublish && !dry && Published)
            return new ToolOutcome($"Déjà publiée{(PublishedUrl is null ? "" : " : " + PublishedUrl)}. Ne republie pas : Nemo n'ouvre que la première séance publiée. Termine par une phrase.");

        var injected = false;
        if (isPublish && _options.Slot is { Length: > 0 } slot && !_slotRejected && TryAddSlot(argumentsJson, slot) is { } withSlot)
        {
            argumentsJson = withSlot;
            injected = true;
        }

        ToolOutcome outcome;
        try
        {
            outcome = await _inner.CallAsync(toolName, argumentsJson, ct).ConfigureAwait(false);
            _consecutiveTransportFailures = 0;
        }
        catch (LlmException ex) when (BuildFailure.IsNemoMessage(ex.Message))
        {
            var failure = BuildFailure.FromLlm(ex);
            if (failure.Kind == BuildFailureKind.NemoAuth || ++_consecutiveTransportFailures >= 2)
            {
                FatalFailure = failure;
                throw new FatalToolException(ex.Message, ex);
            }
            return new ToolOutcome(isPublish && !dry
                ? $"{ex.Message}. La séance a peut-être été publiée malgré tout : appelle list_recent_exercises AVANT de republier, et ne republie pas si elle y figure. S'il n'y a rien, republie une fois."
                : $"{ex.Message}. Réessaie cet appel une fois.", IsError: true);
        }

        var text = outcome.Text;
        if (text.Length > _options.EffectiveMaxResult || (_totalChars > _options.EffectiveTotal && text.Length > _options.EffectiveLate))
        {
            var cap = text.Length > _options.EffectiveMaxResult ? _options.EffectiveMaxResult : _options.EffectiveLate;
            var fitted = JsonShrinker.Fit(text, cap, out var omitted);
            _note?.Invoke($"« {toolName} » : résultat volumineux ({text.Length} caractères), réduit de {omitted} pour tenir dans la fenêtre du modèle.");
            text = fitted;
            outcome = outcome with { Text = text };
        }
        _totalChars += text.Length;

        switch (PublishDetector.Classify(toolName, argumentsJson, !outcome.IsError, outcome.Text))
        {
            case PublishKind.Published:
                Published = true;
                PublishedUrl = PublishDetector.UrlOf(outcome.Text) ?? PublishedUrl;
                break;
            case PublishKind.DryRunOk:
                LastDryRunOk = true;
                break;
            case PublishKind.DryRunRefused:
                LastDryRunOk = false;
                DryRunsRefused++;
                if (injected && PublishDetector.MentionsSlot(outcome.Text) && outcome.Text.Contains("slot", StringComparison.OrdinalIgnoreCase)) _slotRejected = true;
                break;
            case PublishKind.Refused:
                if (injected && PublishDetector.MentionsSlot(outcome.Text) && outcome.Text.Contains("slot", StringComparison.OrdinalIgnoreCase)) _slotRejected = true; // le créneau injecté est refusé : on n'insiste pas
                break;
        }
        return outcome;
    }

    /// <summary>Les arguments de publication avec <c>items</c> (texte JSON → tableau) et <c>dryRun</c> (« true »/« false » → booléen) corrigés, ou null si rien à corriger.</summary>
    public static string? NormalizeArguments(string argumentsJson)
    {
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson) is not JsonObject node) return null;
            var changed = false;
            if (node["items"] is JsonValue items && items.TryGetValue<string>(out var text) && text.TrimStart().StartsWith('[') && JsonNode.Parse(text) is JsonArray array)
            {
                node["items"] = array;
                changed = true;
            }
            if (node["dryRun"] is JsonValue flag && flag.TryGetValue<string>(out var word) && (word.Equals("true", StringComparison.OrdinalIgnoreCase) || word.Equals("false", StringComparison.OrdinalIgnoreCase)))
            {
                node["dryRun"] = word.Equals("true", StringComparison.OrdinalIgnoreCase);
                changed = true;
            }
            return changed ? node.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Les arguments avec « slot » ajouté, ou null s'il y est déjà (ou si le JSON est illisible : le modèle verra l'erreur du serveur).</summary>
    internal static string? TryAddSlot(string argumentsJson, string slot)
    {
        try
        {
            var node = JsonNode.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson) as JsonObject;
            if (node is null) return null;
            if (node["slot"] is JsonValue existing && existing.TryGetValue<string>(out var current) && !string.IsNullOrWhiteSpace(current)) return null;
            node["slot"] = slot;
            return node.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
