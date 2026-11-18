using System.Globalization;
using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>
/// Le détail d'une limite d'usage atteinte. Le backend ChatGPT répond par une erreur de type « usage_limit_reached » avec le forfait
/// (<c>plan_type</c>) et le moment du renouvellement (<c>resets_in_seconds</c> / <c>resets_at</c>) : au lieu du seul « The usage limit has been reached », on dit
/// « Limite atteinte (forfait Plus) : revient dans 2 h 14 » — l'élève voit si le forfait est bien là et quand il revient. Pur : testable sans réseau.
/// </summary>
public sealed record UsageLimit(string Message, TimeSpan? ResetsIn, string? Plan)
{
    public static UsageLimit? Parse(string body, DateTimeOffset? now = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e : root;
            var type = Str(error, "type") ?? Str(error, "code") ?? "";
            var message = Str(error, "message") ?? "";
            var limited = type.Contains("usage_limit", StringComparison.OrdinalIgnoreCase) || message.Contains("usage limit", StringComparison.OrdinalIgnoreCase);
            if (!limited) return null;
            var plan = Str(error, "plan_type");
            TimeSpan? resets = null;
            if (Num(error, "resets_in_seconds") is { } seconds && seconds >= 0) resets = TimeSpan.FromSeconds(seconds);
            else if (Num(error, "resets_at") is { } at && at > 1_000_000_000) resets = DateTimeOffset.FromUnixTimeSeconds((long)at) - (now ?? DateTimeOffset.Now);
            if (resets is { } r && r < TimeSpan.Zero) resets = TimeSpan.Zero;
            return new UsageLimit(Describe(plan, resets, now ?? DateTimeOffset.Now), resets, plan);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>« Limite d'usage atteinte (forfait Plus) : revient dans 2 h 14 (vers 20:14) ». Contient « usage limit » en repère : le relais sur un autre compte le reconnaît.</summary>
    public static string Describe(string? plan, TimeSpan? resetsIn, DateTimeOffset now)
    {
        var text = "Limite d'usage atteinte (usage limit)";
        if (!string.IsNullOrWhiteSpace(plan)) text += $" — forfait {PlanLabel(plan)}";
        if (resetsIn is { } wait) text += $" : revient dans {Duration(wait)} (vers {(now + wait).ToLocalTime():HH:mm})";
        return text;
    }

    /// <summary>Une panne PASSAGÈRE du fournisseur (forte demande, surcharge, 503) : on réessaie le même fournisseur au lieu de le déclarer en échec.</summary>
    public static bool IsTransient(string? error) =>
        error is not null && (error.Contains("high demand", StringComparison.OrdinalIgnoreCase) || error.Contains("overloaded", StringComparison.OrdinalIgnoreCase)
            || error.Contains("try again later", StringComparison.OrdinalIgnoreCase) || error.Contains("temporarily", StringComparison.OrdinalIgnoreCase)
            || error.Contains("unavailable", StringComparison.OrdinalIgnoreCase) || error.Contains("injoignable", StringComparison.OrdinalIgnoreCase) || error.Contains("HTTP 503", StringComparison.OrdinalIgnoreCase));

    public static string PlanLabel(string? plan) => string.IsNullOrWhiteSpace(plan) ? "inconnu" : char.ToUpper(plan[0], CultureInfo.InvariantCulture) + plan[1..];

    /// <summary>« 2 h 14 », « 37 min », « moins d'une minute ».</summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1)) return "moins d'une minute";
        if (span < TimeSpan.FromHours(1)) return $"{(int)Math.Ceiling(span.TotalMinutes)} min";
        if (span < TimeSpan.FromDays(2)) return $"{(int)span.TotalHours} h {span.Minutes:00}";
        return $"{(int)span.TotalDays} j";
    }

    private static string? Str(JsonElement obj, string name) => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement obj, string name) => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
}
