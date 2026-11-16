using System.Security.Cryptography;
using System.Text;

namespace NemoPc.Core.Security;

/// <summary>
/// L'empreinte de l'ENSEMBLE des fichiers du surveillant (dossier <c>hosts-helper/</c> de l'artefact), calculée par la CI et gravée dans
/// <c>NemoPc.exe</c> au moment du build (revue sécurité tour 3, M4 ; propriété MSBuild <c>NemoHelperDigest</c>, voir pc-build.yml).
/// <para>
/// Avant chaque fenêtre UAC, l'app (non élevée) relit les fichiers du surveillant EN MÉMOIRE et compare leur empreinte à celle gravée en elle :
/// un surveillant remplacé dans le dossier de l'élève n'est plus lancé avec élévation. L'empreinte est aussi passée au surveillant élevé
/// (<c>--expect-digest</c>), qui la recalcule sur les octets qu'il va copier dans <c>%ProgramFiles%</c> : un fichier échangé entre le contrôle de
/// l'app et la copie est refusé.
/// </para>
/// <para>
/// Limite (honnête) : <c>NemoPc.exe</c> est dans le même dossier modifiable que le surveillant. Qui peut remplacer l'un peut remplacer l'autre, avec
/// une empreinte à sa convenance, et l'invite UAC affiche « éditeur inconnu » dans les deux cas. Ceci ferme l'échange du SEUL surveillant (ou de sa
/// DLL) et la course entre contrôle et copie ; la vraie parade est une signature Authenticode vérifiée avant l'élévation et une première
/// installation par le parent (voir README, « Sécurité du PC »).
/// </para>
/// </summary>
public static class HelperDigest
{
    /// <summary>SHA-256 de la liste triée « chemin-relatif-en-minuscules:sha256 » (une ligne par fichier, « / » comme séparateur).</summary>
    public static string FromHashes(IEnumerable<KeyValuePair<string, string>> fileHashes)
    {
        var lines = fileHashes
            .Select(f => f.Key.Replace('\\', '/').ToLowerInvariant() + ":" + f.Value.ToLowerInvariant() + "\n")
            .OrderBy(l => l, StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines)))).ToLowerInvariant();
    }

    public static string Compute(IReadOnlyDictionary<string, byte[]> files) =>
        FromHashes(files.Select(f => new KeyValuePair<string, string>(f.Key, HelperManifest.Sha256(f.Value))));

    /// <summary>Tous les fichiers d'un dossier, en mémoire (chemin relatif avec « / »). Refuse liens et jonctions.</summary>
    public static Dictionary<string, byte[]> ReadFolder(string dir)
    {
        if (IsReparsePoint(dir)) throw new IOException("le dossier du surveillant est un lien");
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            if (IsReparsePoint(path)) throw new IOException("lien refusé : " + Path.GetFileName(path));
            if (Directory.Exists(path)) continue;
            result[Path.GetRelativePath(dir, path).Replace('\\', '/')] = File.ReadAllBytes(path);
        }
        return result;
    }

    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Lancer le surveillant avec élévation ? <paramref name="embedded"/> : l'empreinte gravée au build (vide pour un build local) ;
    /// <paramref name="actual"/> : celle des fichiers présents. Build livré sans empreinte gravée : refus (on ne lance jamais à l'aveugle).</summary>
    public static (bool Allowed, string Reason) Decide(string? embedded, string actual, bool releaseBuild)
    {
        if (string.IsNullOrWhiteSpace(embedded))
            return releaseBuild ? (false, "build sans empreinte du surveillant (construit hors de la CI)") : (true, "build de développement, sans empreinte");
        return string.Equals(embedded.Trim(), actual, StringComparison.OrdinalIgnoreCase)
            ? (true, "empreinte conforme")
            : (false, "empreinte des fichiers du surveillant différente de celle du build : fichiers remplacés ?");
    }
}
