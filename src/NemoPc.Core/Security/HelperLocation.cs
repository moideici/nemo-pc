using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Security;

/// <summary>
/// Où vit le surveillant élevé, et comment on vérifie ce qu'on y copie. Règle : le programme lancé avec les droits
/// administrateur sans invite (tâche planifiée) n'est JAMAIS dans un dossier où l'élève peut écrire. Il vit sous
/// <c>%ProgramFiles%\NemoPc\HostsHelper</c> (modifiable par les seuls administrateurs) et y est copié par l'étape
/// d'installation élevée (une fenêtre UAC), après contrôle des empreintes SHA-256 du manifeste produit par la CI.
/// </summary>
public static class HelperLocation
{
    public const string ExeName = "NemoPcHostsHelper.exe";
    public const string TaskName = "NemoPcHostsHelper";
    /// <summary>Sous-dossier de l'artefact CI (et du dossier de l'app) qui contient le surveillant à installer.</summary>
    public const string ArtifactFolder = "hosts-helper";
    public const string ManifestName = "manifest.json";

    public static string Root(string programFiles) => Path.Combine(programFiles, "NemoPc");
    public static string HelperDir(string programFiles) => Path.Combine(Root(programFiles), "HostsHelper");
    public static string HelperExe(string programFiles) => Path.Combine(HelperDir(programFiles), ExeName);
    public static string ConfigFile(string programFiles) => Path.Combine(Root(programFiles), "helper.json");
    public static string LogDir(string programFiles) => Path.Combine(Root(programFiles), "logs");

    /// <summary>Vrai si <paramref name="path"/> est DANS <paramref name="root"/> (après normalisation : « .. », casse,
    /// séparateurs). Un préfixe de nom ne suffit pas : « C:\Program Files\NemoPcX » n'est pas dans « …\NemoPc ».</summary>
    public static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            var parent = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return full.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Le surveillant ne tourne en mode service QUE depuis son dossier protégé : copié ailleurs (dossier de l'élève,
    /// clé USB…), il refuse de démarrer.</summary>
    public static bool IsProtectedHelperExe(string? exePath, string programFiles) =>
        SamePath(exePath, HelperExe(programFiles));

    /// <summary>SID du compte SYSTEM : le surveillant crée son tube avec ce propriétaire.</summary>
    public const string LocalSystemSid = "S-1-5-18";

    /// <summary>
    /// L'app parle-t-elle au vrai surveillant ? Depuis un compte NON administrateur, Windows refuse d'ouvrir un processus SYSTEM
    /// (OpenProcess : accès refusé, constaté le 18/11/2026) : le chemin de l'exécutable du serveur est donc illisible et l'ancienne règle
    /// « chemin = surveillant protégé » rejetait toujours le vrai surveillant. Règle : chemin lisible → il doit être celui du dossier protégé ;
    /// chemin illisible → le tube doit appartenir à SYSTEM (un élève sans droits d'administrateur ne peut pas créer un tube dont SYSTEM est
    /// propriétaire : un faux tube sera refusé).
    /// </summary>
    public static bool IsTrustedPipeServer(string? serverExe, string? pipeOwnerSid, string programFiles) =>
        serverExe is not null
            ? IsProtectedHelperExe(serverExe, programFiles)
            : string.Equals(pipeOwnerSid, LocalSystemSid, StringComparison.OrdinalIgnoreCase);

    /// <summary>Chemin relatif sûr dans un manifeste : pas absolu, pas de « .. », pas de flux NTFS ni de caractère interdit.</summary>
    public static bool IsSafeRelativePath(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 200) return false;
        if (Path.IsPathRooted(relative) || relative.StartsWith('/') || relative.StartsWith('\\')) return false;
        if (relative.Contains(':') || relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || relative.Any(c => c < 0x20)) return false;
        var parts = relative.Split('/', '\\');
        return parts.All(p => p.Length > 0 && p != "." && p != ".." && !p.EndsWith(' ') && !p.EndsWith('.'));
    }

    private static readonly Regex Sid = new(@"^S-1-5-21-\d{1,10}-\d{1,10}-\d{1,10}-\d{1,10}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>Le SID d'un compte local ou de domaine ordinaire (S-1-5-21-…) : le seul compte autorisé à parler au surveillant.</summary>
    public static bool IsUserSid(string? sid) => sid is not null && Sid.IsMatch(sid);
}

/// <summary>Manifeste <c>manifest.json</c> de l'artefact CI : chemin relatif → SHA-256 (hexadécimal minuscule) de chaque fichier.</summary>
public sealed class HelperManifest
{
    public IReadOnlyDictionary<string, string> Files { get; }

    private HelperManifest(Dictionary<string, string> files) => Files = files;

    private static readonly Regex Hex = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>Lit le manifeste ; null s'il est mal formé ou contient un chemin ou une empreinte invalide (on refuse tout,
    /// jamais « ce qui passe »).</summary>
    public static HelperManifest? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object) return null;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in files.EnumerateObject())
            {
                var relative = entry.Name.Replace('\\', '/');
                var hash = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString()?.ToLowerInvariant() : null;
                if (!HelperLocation.IsSafeRelativePath(relative) || hash is null || !Hex.IsMatch(hash)) return null;
                if (!map.TryAdd(relative, hash)) return null;
            }
            return map.Count == 0 ? null : new HelperManifest(map);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Les fichiers du surveillant (sous <see cref="HelperLocation.ArtifactFolder"/>/), chemin relatif à ce dossier.</summary>
    public IReadOnlyDictionary<string, string> HelperFiles() =>
        Files.Where(f => f.Key.StartsWith(HelperLocation.ArtifactFolder + "/", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f.Key[(HelperLocation.ArtifactFolder.Length + 1)..], f => f.Value, StringComparer.OrdinalIgnoreCase);

    public static string Sha256(ReadOnlySpan<byte> content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    /// <summary>Contrôle un ensemble de fichiers (chemin relatif → contenu) contre les empreintes attendues : chaque fichier
    /// attendu présent et identique, aucun fichier en trop. Renvoie la liste des problèmes (vide = tout est bon).</summary>
    public static IReadOnlyList<string> Verify(IReadOnlyDictionary<string, string> expected, IReadOnlyDictionary<string, byte[]> actual)
    {
        var problems = new List<string>();
        if (expected.Count == 0) problems.Add("aucun fichier attendu");
        foreach (var (relative, hash) in expected)
        {
            if (!actual.TryGetValue(relative, out var content)) problems.Add("manquant : " + relative);
            else if (Sha256(content) != hash) problems.Add("empreinte différente : " + relative);
        }
        foreach (var relative in actual.Keys.Where(k => !expected.ContainsKey(k))) problems.Add("fichier inattendu : " + relative);
        return problems;
    }
}
