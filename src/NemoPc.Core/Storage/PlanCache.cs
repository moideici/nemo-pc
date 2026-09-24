using System.Text.Json;
using NemoPc.Core.Models;

namespace NemoPc.Core.Storage;

/// <summary>
/// Le dernier planning reçu, sur le disque : si le serveur est injoignable au moment d'une session, l'app
/// continue de fonctionner hors ligne (dans la limite de <see cref="Scheduling.SchedulerOptions.MaxPlanAge"/>).
/// </summary>
public sealed class PlanCache
{
    private readonly string _path;

    public PlanCache(string path) => _path = path;

    public void Save(Plan plan, DateTimeOffset obtainedAt)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new CacheFile { ObtainedAt = obtainedAt, Plan = plan }, Plan.Json));
        File.Move(temp, _path, overwrite: true);
    }

    public (Plan Plan, DateTimeOffset ObtainedAt)? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var file = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(_path), Plan.Json);
            return file?.Plan is null ? null : (file.Plan, file.ObtainedAt);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private sealed class CacheFile
    {
        public DateTimeOffset ObtainedAt { get; set; }
        public Plan? Plan { get; set; }
    }
}
