using System.Globalization;
using System.Text.Json;

namespace NemoPc.Core.Api;

/// <summary>L'état d'une source de données montré à l'élève : <c>ok</c>, <c>ancien</c>, <c>action</c> (il doit agir) ou <c>absent</c> (jamais lue). Contrat §6.</summary>
public sealed record SourceState(string Status, DateTimeOffset? At, string? Message);

/// <summary><c>GET /api/me/sources</c> : l'état des cours (lus par l'agent) et des devoirs (lus par EcoleDirecte). Une donnée absente reste absente.</summary>
public sealed record SourcesInfo(SourceState Courses, SourceState Homework, bool AgentOnline)
{
    /// <summary>Lit la réponse. Illisible, ou sans les blocs attendus : null (le panneau ne dit rien), jamais une exception.</summary>
    public static SourcesInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("courses", out var courses) || !root.TryGetProperty("homework", out var homework)) return null;
            var online = root.TryGetProperty("agent", out var agent) && agent.ValueKind == JsonValueKind.Object && agent.TryGetProperty("online", out var o) && o.ValueKind == JsonValueKind.True;
            return new SourcesInfo(One(courses), One(homework), online);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static SourceState One(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return new SourceState("absent", null, null);
        var status = e.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "absent";
        DateTimeOffset? at = e.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(a.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
        var message = e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        return new SourceState(status, at, message);
    }
}

/// <summary>
/// La ligne de l'accueil sur l'état des données : rien quand tout va bien. « Reconnecte EcoleDirecte » (action), « Devoirs lus il y a 2 h » (ancien) ; une donnée jamais
/// lue se dit absente, mais seulement si la lecture est branchée sur ce PC (sinon ce n'est pas un problème).
/// </summary>
public static class SourcesLine
{
    public static string? For(SourcesInfo? sources, DateTimeOffset now, bool homeworkExpected)
    {
        if (sources is null) return null;
        var homework = sources.Homework;
        if (homework.Status == "action") return Short(homework.Message) ?? "Reconnecte EcoleDirecte";
        var courses = sources.Courses;
        if (courses.Status == "action") return Short(courses.Message) ?? "Cours à vérifier";
        if (homework.Status == "ancien") return "Devoirs lus " + Ago(homework.At, now);
        if (courses.Status == "ancien") return "Cours lus " + Ago(courses.At, now);
        if (homework.Status == "absent" && homeworkExpected) return "Devoirs pas encore lus";
        return null;
    }

    /// <summary>« il y a 2 h », « il y a 3 j », « il y a 12 min » ; sans date, « il y a longtemps » (jamais une heure inventée).</summary>
    public static string Ago(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } moment) return "il y a longtemps";
        var span = now - moment;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalMinutes < 60 ? $"il y a {Math.Max(1, (int)span.TotalMinutes)} min"
            : span.TotalHours < 48 ? $"il y a {(int)span.TotalHours} h"
            : $"il y a {(int)span.TotalDays} j";
    }

    /// <summary>Le message du serveur, sur une ligne et court ; vide = null.</summary>
    private static string? Short(string? message)
    {
        var flat = string.Join(' ', (message ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length == 0 ? null : flat.Length <= 80 ? flat : flat[..79].TrimEnd() + "…";
    }
}
