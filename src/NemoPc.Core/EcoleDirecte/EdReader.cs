using System.Globalization;
using System.Text.Json.Nodes;

namespace NemoPc.Core.EcoleDirecte;

/// <summary>Une lecture prête à envoyer au serveur Nemo (contrat de nemo-https, src/ecoledirecte/pcSnapshot.js) et ce qui n'a pas pu être lu.</summary>
public sealed record EdReading(JsonObject Push, IReadOnlyList<string> Missing, int Calls);

/// <summary>
/// Ce que Nemo lit, et rien d'autre : l'emploi du temps (de J-9 à J+21), le cahier de texte (la vue d'ensemble, le détail des jours qui ont un devoir et des
/// jours de cours récents) et les notes. Les appels partent UN PAR UN, espacés : jamais de rafale. Une partie qui échoue est signalée et n'efface rien côté
/// serveur ; un refus, une session expirée ou une panne réseau arrêtent la lecture.
/// </summary>
public sealed class EdReader(EdClient client, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const int DaysBefore = 9;
    public const int DaysAfter = 21;
    public const int MaxHomeworkDays = 25;
    public static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(400);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((span, ct) => Task.Delay(span, ct));
    private int _calls;

    private async Task<JsonNode> GetAsync(string path, JsonObject payload, CancellationToken ct)
    {
        if (_calls++ > 0) await _delay(Spacing, ct).ConfigureAwait(false);
        return await client.DataAsync(path + "?verbe=get", payload, ct).ConfigureAwait(false);
    }

    private static bool Stops(EdException ex) => ex.Kind is EdFailureKind.Refused or EdFailureKind.SessionExpired or EdFailureKind.Network or EdFailureKind.Blocked or EdFailureKind.StaleVersion;
    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    private static JsonObject Success(JsonNode data) => new() { ["code"] = 200, ["data"] = data };

    public async Task<EdReading> ReadAsync(string studentId, DateTimeOffset now, CancellationToken ct)
    {
        _calls = 0;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var push = new JsonObject { ["v"] = 1 };
        var missing = new List<string>();
        EdException? lastFailure = null;
        var lessonDays = new List<DateOnly>();

        var from = today.AddDays(-DaysBefore);
        var to = today.AddDays(DaysAfter);
        try
        {
            var lessons = await GetAsync($"/E/{studentId}/emploidutemps.awp", new JsonObject { ["dateDebut"] = Day(from), ["dateFin"] = Day(to), ["avecTrous"] = false }, ct).ConfigureAwait(false);
            if (lessons is not JsonArray list) throw new EdException(EdFailureKind.Protocol, "Emploi du temps illisible.");
            foreach (var lesson in list)
            {
                var start = (lesson?["start_date"] ?? lesson?["date_debut"])?.ToString();
                if (start is { Length: >= 10 } && DateOnly.TryParseExact(start[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day <= today && lesson?["typeCours"]?.ToString() != "CONGE")
                    lessonDays.Add(day);
            }
            push["timetable"] = new JsonObject { ["readAt"] = Stamp(now), ["from"] = Day(from), ["to"] = Day(to), ["body"] = Success(lessons) };
        }
        catch (EdException ex) when (!Stops(ex))
        {
            missing.Add("emploi du temps");
            lastFailure = ex;
        }

        try
        {
            var overview = await GetAsync($"/Eleves/{studentId}/cahierdetexte.awp", new JsonObject(), ct).ConfigureAwait(false);
            // Les jours à détailler : ceux qui ont un devoir (les plus proches d'abord), puis aujourd'hui et les jours de cours récents (ce qui a été vu).
            var wanted = new List<string>();
            if (overview is JsonObject dated) wanted.AddRange(dated.Select(entry => entry.Key).Where(IsDate).Order(StringComparer.Ordinal));
            wanted.Add(Day(today));
            wanted.AddRange(lessonDays.Distinct().OrderDescending().Select(Day));
            var days = new JsonObject();
            var failedDays = 0;
            foreach (var date in wanted.Distinct().Take(MaxHomeworkDays))
            {
                try
                {
                    if (await GetAsync($"/Eleves/{studentId}/cahierdetexte/{date}.awp", new JsonObject(), ct).ConfigureAwait(false) is JsonObject detail) days[date] = Success(detail);
                }
                catch (EdException ex) when (!Stops(ex))
                {
                    failedDays++;
                }
            }
            if (failedDays > 0) missing.Add($"détail de {failedDays} jour(s) de devoirs");
            push["homework"] = new JsonObject { ["readAt"] = Stamp(now), ["overview"] = Success(overview), ["days"] = days };
        }
        catch (EdException ex) when (!Stops(ex))
        {
            missing.Add("devoirs");
            lastFailure = ex;
        }

        try
        {
            var grades = await GetAsync($"/eleves/{studentId}/notes.awp", new JsonObject(), ct).ConfigureAwait(false);
            push["grades"] = new JsonObject { ["readAt"] = Stamp(now), ["body"] = Success(grades) };
        }
        catch (EdException ex) when (!Stops(ex))
        {
            missing.Add("notes");
            lastFailure = ex;
        }

        if (push.Count == 1) throw lastFailure ?? new EdException(EdFailureKind.Protocol, "EcoleDirecte n'a rien laissé lire.");
        return new EdReading(push, missing, _calls);
    }

    private static bool IsDate(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
