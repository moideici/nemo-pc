using System.Text;
using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>
/// Le forfait d'un compte ChatGPT, lu comme le fait le CLI Codex (<c>GET https://chatgpt.com/backend-api/wham/usage</c>) : le type de forfait et, pour chaque fenêtre
/// de limite (5 h, 7 j…), la part utilisée et le renouvellement. Lecture tolérante : le format n'est pas documenté, un champ absent ne casse rien.
/// Pur : testable sans réseau.
/// </summary>
public static class OpenAiUsage
{
    public const string Url = "https://chatgpt.com/backend-api/wham/usage";

    /// <summary>« Forfait Plus · 5 h : 100 % utilisé, revient dans 1 h 12 · 7 j : 38 % utilisé », ou une phrase honnête quand rien n'est lisible.</summary>
    public static string Summarize(string json, DateTimeOffset? now = null)
    {
        now ??= DateTimeOffset.Now;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var parts = new List<string>();
            var plan = Str(root, "plan_type");
            parts.Add(plan is null ? "Compte connecté" : $"Forfait {UsageLimit.PlanLabel(plan)}");
            var limits = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("rate_limit", out var rl) && rl.ValueKind == JsonValueKind.Object ? rl : root;
            foreach (var name in new[] { "primary_window", "secondary_window" })
            {
                if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object) continue;
                var label = Window(Num(window, "limit_window_seconds"));
                var text = Num(window, "used_percent") is { } used ? $"{label}{Math.Round(used)} % utilisé" : label.TrimEnd(' ', ':');
                if (Num(window, "reset_after_seconds") is { } after && after > 0) text += $", revient dans {UsageLimit.Duration(TimeSpan.FromSeconds(after))}";
                else if (Num(window, "reset_at") is { } at && at > 1_000_000_000) text += $", revient vers {DateTimeOffset.FromUnixTimeSeconds((long)at).ToLocalTime():HH:mm}";
                parts.Add(text);
            }
            if (limits.ValueKind == JsonValueKind.Object && limits.TryGetProperty("limit_reached", out var reached) && reached.ValueKind == JsonValueKind.True) parts.Add("limite atteinte");
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("credits", out var credits) && credits.ValueKind == JsonValueKind.Object
                && credits.TryGetProperty("balance", out var balance) && balance.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                parts.Add($"crédits : {balance}");
            return parts.Count == 1 && plan is null ? "Compte connecté (le détail du forfait n'est pas lisible chez OpenAI)" : string.Join(" · ", parts);
        }
        catch (JsonException)
        {
            return "Compte connecté (réponse d'OpenAI illisible)";
        }
    }

    private static string Window(double? seconds) => seconds switch
    {
        null => "",
        <= 0 => "",
        var s when s % 604800 == 0 => $"{(int)(s / 604800) * 7} j : ",
        var s when s % 86400 == 0 => $"{(int)(s / 86400)} j : ",
        var s when s % 3600 == 0 => $"{(int)(s / 3600)} h : ",
        var s => $"{(int)Math.Round(s.Value / 60)} min : "
    };

    private static string? Str(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
}
