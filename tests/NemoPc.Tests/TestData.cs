using NemoPc.Core.Models;

namespace NemoPc.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 9, 28, 15, 25, 0, TimeSpan.Zero); // lundi 17h25 à Paris

    public static PlanSession Session(string id, DateTimeOffset startsAt, int minutes = 40) => new()
    {
        Id = id,
        Date = "2026-09-28",
        Start = "17:25",
        End = "18:05",
        Minutes = minutes,
        StartsAt = startsAt,
        EndsAt = startsAt.AddMinutes(minutes)
    };

    public static Plan PlanOf(bool reliable, params PlanSession[] sessions) => new()
    {
        Reliable = reliable,
        GeneratedAt = Now,
        Days = new List<PlanDay> { new() { Date = "2026-09-28", Weekday = 1, SchoolDay = true, Sessions = sessions.ToList() } }
    };

    /// <summary>La forme exacte de GET /api/plan (extrait d'une vraie réponse de nemo-https).</summary>
    public const string PlanJson = """
    {
      "timezone": "Europe/Paris",
      "generatedAt": "2026-09-24T13:36:38.769Z",
      "settings": { "commuteMinutes": 25, "sessionMinutes": { "min": 20, "max": 40 } },
      "days": [
        {
          "date": "2026-09-28", "weekday": 1, "schoolDay": true,
          "lessons": [ { "start": "08:00", "end": "15:40", "matiere": "MATHS", "isCancelled": false } ],
          "window": { "start": "16:05", "end": "21:00" },
          "unavailable": [ { "start": "12:00", "end": "14:00", "label": "Midi" } ],
          "sessions": [
            { "id": "2026-09-28T16:05", "date": "2026-09-28", "start": "16:05", "end": "16:45", "minutes": 40,
              "startsAt": "2026-09-28T14:05:00.000Z", "endsAt": "2026-09-28T14:45:00.000Z" }
          ]
        }
      ],
      "reliable": true,
      "availability": [],
      "timetable": { "used": true, "available": true, "reason": null, "fetchedAt": "2026-09-24T13:36:38.769Z", "lastError": null }
    }
    """;
}

/// <summary>« Chiffrement » réversible pour les tests : suffit à vérifier que le jeton n'est pas écrit en clair.</summary>
internal sealed class XorProtector : NemoPc.Core.Storage.ISecretProtector
{
    public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).Reverse().ToArray();
    public byte[] Unprotect(byte[] protectedData) => protectedData.Reverse().Select(b => (byte)(b ^ 0x5A)).ToArray();
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nemopc-tests-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { /* nettoyage au mieux */ }
    }
}

internal static class TestPaths
{
    /// <summary>La racine du dépôt (dossier de NemoPc.sln), depuis le dossier de sortie des tests.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NemoPc.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("NemoPc.sln introuvable");
    }
}
