using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Api;

/// <summary>La dernière version publiée, telle que la décrit <c>latest.json</c> de maj.moideici.tech/nemo-pc.</summary>
public sealed record ReleaseInfo(long VersionCode, string Version, string File, string Sha256, long Size, string? Minimum, string Notes);

/// <summary>Une mise à jour qui ne peut pas aller plus loin : <see cref="StudentMessage"/> est montrable à l'élève, <see cref="Exception.Message"/> va au journal.</summary>
public sealed class UpdateFailedException(string logMessage, string studentMessage, bool serverUnavailable = false) : Exception(logMessage)
{
    public string StudentMessage { get; } = studentMessage;

    /// <summary>Vrai si le serveur ne propose pas (encore) de mise à jour : le développeur peut alors repasser par gh.</summary>
    public bool ServerUnavailable { get; } = serverUnavailable;
}

/// <summary>
/// Mise à jour SANS outil de développeur : le bouton « Mettre à jour » lit <c>latest.json</c> sur maj.moideici.tech (public, sans jeton), télécharge le zip
/// publié par la CI, vérifie sa taille et son SHA-256, l'extrait, puis scripts\install.ps1 -Source revérifie chaque fichier contre manifest.json,
/// garde l'ancienne version et la remet en place si la nouvelle ne démarre pas. Testable sans Windows ni réseau réel.
/// </summary>
public static class ServerUpdate
{
    /// <summary>Le zip PC fait quelques dizaines de Mo : au-delà, ce n'est pas un build Nemo.</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    /// <summary>Dossier de l'app dans le seau des mises à jour (Worker maj-moideici).</summary>
    public const string BaseUrl = "https://maj.moideici.tech/nemo-pc/";

    private static readonly Regex VersionRe = new(@"^\d{1,6}(\.\d{1,6}){1,3}$", RegexOptions.CultureInvariant);
    private static readonly Regex ShaRe = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex FileRe = new(@"^[\w.-]+\.zip$", RegexOptions.CultureInvariant);

    /// <summary>latest.json, vérifié champ par champ ; null s'il est illisible ou incohérent. Le fichier est un simple nom (jamais un chemin ni un lien).</summary>
    public static ReleaseInfo? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var version = Str("versionName");
            var sha = Str("sha256")?.ToLowerInvariant();
            var file = Str("file");
            if (version is null || !VersionRe.IsMatch(version) || sha is null || !ShaRe.IsMatch(sha) || file is null || !FileRe.IsMatch(file) || file.Contains("..")) return null;
            if (!r.TryGetProperty("versionCode", out var c) || c.ValueKind != JsonValueKind.Number || !c.TryGetInt64(out var code) || code <= 0) return null;
            if (!r.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out var size) || size <= 0 || size > MaxBytes) return null;
            var min = Str("minimum");
            return new ReleaseInfo(code, version, file, sha, size, min is not null && VersionRe.IsMatch(min) ? min : null, Str("notes") ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Installer seulement une version PLUS RÉCENTE (jamais un retour en arrière imposé par le réseau) ; version inconnue (build local) = oui.</summary>
    public static bool IsNewer(string? installed, ReleaseInfo release) =>
        string.IsNullOrWhiteSpace(installed) || VersionCheck.Compare(release.Version, installed) > 0;

    private static Uri Url(string baseUrl, string name) => new(baseUrl.TrimEnd('/') + "/" + name);

    private const string Unreachable = "Nemo n'arrive pas à joindre le serveur de mises à jour. Réessaie plus tard.";

    /// <summary>GET latest.json (public, sans jeton). Lève <see cref="UpdateFailedException"/> avec un message court pour l'élève.</summary>
    public static async Task<ReleaseInfo> GetLatestAsync(HttpClient http, string baseUrl = BaseUrl, CancellationToken ct = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(Url(baseUrl, "latest.json"), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new UpdateFailedException("Serveur de mises à jour injoignable : " + ex.Message, Unreachable);
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateFailedException("Mise à jour : aucune version publiée (404).", SelfUpdate.UnavailableHelp, serverUnavailable: true);
            if (!response.IsSuccessStatusCode)
                throw new UpdateFailedException($"Mise à jour : réponse {(int)response.StatusCode} du serveur de mises à jour.", Unreachable);
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                throw new UpdateFailedException("Lecture de latest.json interrompue : " + ex.Message, Unreachable);
            }
            return Parse(body) ?? throw new UpdateFailedException("Mise à jour : latest.json illisible.", "La mise à jour proposée est illisible : réessaie plus tard.");
        }
    }

    /// <summary>
    /// Télécharge le fichier de <paramref name="release"/> dans <paramref name="destination"/> en calculant le SHA-256 au passage ; refuse (et efface)
    /// un fichier trop long, trop court ou d'empreinte différente. Rien n'est installé tant que cette méthode n'a pas réussi.
    /// </summary>
    public static async Task DownloadVerifiedAsync(HttpClient http, ReleaseInfo release, string destination, string baseUrl = BaseUrl, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync(Url(baseUrl, release.File), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new UpdateFailedException($"Téléchargement : réponse {(int)response.StatusCode}.", "Le téléchargement de la mise à jour a échoué : réessaie plus tard.");
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await CopyVerifiedAsync(input, output, release.Sha256, release.Size, progress, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            TryDelete(destination);
            throw new UpdateFailedException("Téléchargement interrompu : " + ex.Message, "Le téléchargement de la mise à jour a été interrompu. Vérifie la connexion Internet, puis réessaie.");
        }
        catch (UpdateFailedException)
        {
            TryDelete(destination);
            throw;
        }
    }

    /// <summary>Copie en vérifiant taille et SHA-256 ; lève <see cref="UpdateFailedException"/> au premier écart (rien n'est gardé de bon gré).</summary>
    public static async Task CopyVerifiedAsync(Stream input, Stream output, string expectedSha256, long expectedSize, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > expectedSize)
                throw new UpdateFailedException($"Fichier plus long que annoncé ({expectedSize} octets).", "Le fichier téléchargé ne correspond pas à la mise à jour annoncée : rien n'a été installé.");
            sha.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report((double)total / expectedSize);
        }
        if (total != expectedSize)
            throw new UpdateFailedException($"Fichier tronqué : {total} octets sur {expectedSize}.", "Le téléchargement de la mise à jour est incomplet : rien n'a été installé. Réessaie.");
        var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        if (actual != expectedSha256)
            throw new UpdateFailedException($"Empreinte SHA-256 différente : {actual} au lieu de {expectedSha256}.", "Le fichier téléchargé ne correspond pas à la mise à jour annoncée : rien n'a été installé.");
    }

    /// <summary>
    /// Extrait le zip vérifié dans un dossier VIDE et vérifie qu'il contient bien une app Nemo PC (exécutable, manifest.json, script d'installation).
    /// L'extraction de .NET refuse déjà un chemin qui sort du dossier (« zip slip ») ; install.ps1 revérifie ensuite chaque fichier contre le manifeste.
    /// </summary>
    public static string ExtractPackage(string zipPath, string destination)
    {
        if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        Directory.CreateDirectory(destination);
        try
        {
            ZipFile.ExtractToDirectory(zipPath, destination);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new UpdateFailedException("Zip de mise à jour illisible : " + ex.Message, "Le fichier de mise à jour est illisible : rien n'a été installé.");
        }
        foreach (var required in new[] { "NemoPc.exe", "manifest.json", Path.Combine("scripts", "install.ps1") })
        {
            if (!File.Exists(Path.Combine(destination, required)))
                throw new UpdateFailedException($"Zip de mise à jour incomplet : {required} absent.", "Le fichier de mise à jour est incomplet : rien n'a été installé.");
        }
        return destination;
    }

    /// <summary>Les arguments de powershell.exe : le script du paquet vérifié installe depuis le dossier extrait, sans fenêtre ni question, sans gh.</summary>
    public static string SourceArguments(string scriptPath, string sourceDir, string installDir) =>
        SelfUpdate.SilentArguments(scriptPath, installDir) + " -Source " + SelfUpdate.FileArgument(sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
