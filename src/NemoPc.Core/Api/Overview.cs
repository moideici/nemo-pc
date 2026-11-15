using System.Text.Json;

namespace NemoPc.Core.Api;

// « Mon espace » : tout l'accueil (semaine, activité, matières, notions dues, prochaine séance et prochain contrôle) en UNE réponse du serveur
// (GET /api/me/overview, src/overview.js). Le site, l'app Android et cette app lisent les mêmes chiffres. Lecture tolérante : un champ manquant
// ou d'un autre type donne une valeur vide, jamais une exception (un vieux serveur renvoie 404 : l'appelant garde l'accueil sans chiffres).

public sealed record WeekSummary(int Exercises, int Answered, double? Rate, double? PreviousRate, double? Grade20, int ActiveDays, string? Best, string? Fragile, string? Improved)
{
    public static WeekSummary Empty { get; } = new(0, 0, null, null, null, 0, null, null, null);
}

public sealed record ActivityDay(string Date, int Count);

/// <summary>Une matière : dernier score (null = pas encore d'exercice), tendance (up, down, flat, new, none), derniers scores, couleur 0-4 de la palette.</summary>
public sealed record SubjectCard(string Subject, int Accent, double? Latest, string Trend, IReadOnlyList<double> Points, int Sessions, string? LastAt);

public sealed record NextSession(DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Start, string End, int Minutes, string Label, bool InProgress);

public sealed record NextExam(string Subject, string Date, int DaysLeft, string Label, bool TodaySession);

public sealed record RecentItem(string Id, string Title, string Subject, string Type, DateTimeOffset? CreatedAt, int? Score, int? Total);

/// <summary>
/// <c>StreakDays</c> : LA série de jours, celle du jeu (champ <c>streak</c> du serveur : une réponse suffit, deux repos par semaine), la même
/// que l'accueil du site, la pastille, le lecteur et /jalons ; repli sur l'ancien <c>streakDays</c> d'un vieux serveur. <c>Rest</c> : repos
/// utilisés cette semaine (sur 2).
/// </summary>
public sealed record Overview(
    string Name, WeekSummary Week, int StreakDays, IReadOnlyList<ActivityDay> Activity, IReadOnlyList<SubjectCard> Subjects, int Due,
    NextSession? NextSession, NextExam? NextExam, IReadOnlyList<RecentItem> Recent)
{
    public static Overview Empty { get; } = new("", WeekSummary.Empty, 0, [], [], 0, null, null, []);

    /// <summary>Jours de repos utilisés cette semaine (0 à 2), qui ne cassent pas la série.</summary>
    public int Rest { get; init; }

    /// <summary>Un résumé court qui change quand les chiffres changent : l'accueil ne se redessine que si la signature a bougé.</summary>
    public string Signature => string.Join('|', Week.Exercises, Week.Answered, StreakDays, Rest, Due, NextSession?.StartsAt, NextExam?.DaysLeft, string.Join(',', Activity.Select(a => a.Count)),
        string.Join(',', Subjects.Select(s => $"{s.Subject}:{s.Latest:0.00}:{s.Sessions}")));

    /// <summary>« Bonjour » le jour, « Bonsoir » à partir de 18 h et la nuit.</summary>
    public static string Greeting(int hour) => hour >= 18 || hour < 5 ? "Bonsoir" : "Bonjour";

    public static Overview Parse(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return Empty;
            var week = r.TryGetProperty("week", out var w) && w.ValueKind == JsonValueKind.Object
                ? new WeekSummary(Int(w, "exercises"), Int(w, "answered"), Dbl(w, "rate"), Dbl(w, "previousRate"), Dbl(w, "grade20"), Int(w, "activeDays"), Str(w, "best"), Str(w, "fragile"), Str(w, "improved"))
                : WeekSummary.Empty;
            return new Overview(
                Str(r, "name") ?? "", week, Math.Max(0, IntN(r, "streak") ?? Int(r, "streakDays")),
                Items(r, "activity", a => new ActivityDay(Str(a, "date") ?? "", Int(a, "count"))),
                Items(r, "subjects", s => new SubjectCard(
                    Str(s, "subject") ?? "", Math.Clamp(Int(s, "accent"), 0, 4), Dbl(s, "latest"), Str(s, "trend") ?? "none",
                    s.TryGetProperty("points", out var pts) && pts.ValueKind == JsonValueKind.Array ? pts.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Number).Select(p => p.GetDouble()).ToList() : [],
                    Int(s, "sessions"), Str(s, "lastAt"))).Where(s => s.Subject.Length > 0).ToList() is { } subjects ? SubjectCleaner.Clean(subjects) : [],
                Int(r, "due"), ParseSession(r), ParseExam(r),
                Items(r, "recent", e => new RecentItem(Str(e, "id") ?? "", Str(e, "title") ?? "", Str(e, "subject") ?? "", Str(e, "type") ?? "", Date(e, "createdAt"), IntN(e, "score"), IntN(e, "total"))))
            { Rest = Math.Clamp(Int(r, "rest"), 0, 7) };
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static NextSession? ParseSession(JsonElement r)
    {
        if (!r.TryGetProperty("nextSession", out var s) || s.ValueKind != JsonValueKind.Object) return null;
        if (Date(s, "startsAt") is not { } start || Date(s, "endsAt") is not { } end) return null;
        return new NextSession(start, end, Str(s, "start") ?? "", Str(s, "end") ?? "", Int(s, "minutes"), Str(s, "label") ?? "Révision", s.TryGetProperty("inProgress", out var p) && p.ValueKind == JsonValueKind.True);
    }

    private static NextExam? ParseExam(JsonElement r)
    {
        if (!r.TryGetProperty("nextExam", out var e) || e.ValueKind != JsonValueKind.Object || Str(e, "subject") is not { } subject) return null;
        return new NextExam(subject, Str(e, "date") ?? "", Int(e, "daysLeft"), Str(e, "label") ?? "", e.TryGetProperty("todaySession", out var t) && t.ValueKind == JsonValueKind.True);
    }

    private static List<T> Items<T>(JsonElement parent, string key, Func<JsonElement, T> read) =>
        parent.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(read).ToList() : [];

    private static string? Str(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int Int(JsonElement o, string key) => IntN(o, key) ?? 0;
    private static int? IntN(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (int)Math.Round(d) : null;
    private static double? Dbl(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static DateTimeOffset? Date(JsonElement o, string key) => Str(o, key) is { } t && DateTimeOffset.TryParse(t, out var d) ? d : null;
}

/// <summary>La dernière détection de contrôles faite par l'assistant (GET /api/exams/scan) : quand elle s'est terminée et combien il en a déclaré. At = null : jamais.</summary>
public sealed record ExamScanStatus(DateTimeOffset? At, int Found)
{
    public static ExamScanStatus Parse(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return new(null, 0);
            var at = r.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(a.GetString(), out var parsed) ? parsed : (DateTimeOffset?)null;
            var found = r.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetInt32(out var n) ? Math.Max(0, n) : 0;
            return new(at, found);
        }
        catch (JsonException)
        {
            return new(null, 0);
        }
    }
}

/// <summary>Ce que le prof a écrit au cahier de texte pour une matière (GET /api/me/taught) : la base de « ce qu'on a vu aujourd'hui ».</summary>
public sealed record TaughtItem(string Subject, string Date, bool Today, string Text)
{
    /// <summary>Lit la réponse du serveur. Illisible ou vide : aucune ligne, jamais une exception (EcoleDirecte absent ou en panne = liste vide).</summary>
    public static IReadOnlyList<TaughtItem> ParseAll(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return [];
            var list = new List<TaughtItem>();
            foreach (var e in items.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var subject = e.TryGetProperty("subject", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                var text = e.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(text)) continue;
                var date = e.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                list.Add(new TaughtItem(subject!, date, e.TryGetProperty("today", out var td) && td.ValueKind == JsonValueKind.True, text!));
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Le texte pré-rempli de « Ce qu'on a vu » : « Maths : le discriminant ; SVT : les enzymes ». Le contenu d'AUJOURD'HUI d'abord ; à défaut, les derniers jours
    /// (l'élève corrige). Au plus 5 matières, 110 caractères chacune.
    /// </summary>
    public static string Prefill(IReadOnlyList<TaughtItem> items)
    {
        var today = items.Where(i => i.Today).ToList();
        var picked = (today.Count > 0 ? today : items.Take(3).ToList()).Take(5);
        return string.Join("; ", picked.Select(i => $"{i.Subject} : {(i.Text.Length > 110 ? i.Text[..110] : i.Text)}"));
    }
}
