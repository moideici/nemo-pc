using System.Text.Json;
using System.Text.Json.Serialization;
using NemoPc.Core.Security;

namespace NemoPc.HostsHelper;

/// <summary>
/// <c>%ProgramFiles%\NemoPc\helper.json</c>, écrit par l'installation élevée et modifiable par les seuls administrateurs :
/// le compte Windows de l'élève (SID) et l'exécutable de l'app autorisé à demander un blocage.
/// </summary>
internal sealed record HelperConfig(
    [property: JsonPropertyName("userSid")] string UserSid,
    [property: JsonPropertyName("uiExe")] string UiExe)
{
    public static HelperConfig? Load(string path)
    {
        try
        {
            if (!File.Exists(path) || HelperLog.IsReparsePoint(path)) return null;
            var config = JsonSerializer.Deserialize<HelperConfig>(File.ReadAllText(path));
            return config is not null && HelperLocation.IsUserSid(config.UserSid) && Path.IsPathFullyQualified(config.UiExe) ? config : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
