using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Api;

/// <summary>La dernière version publiée, telle que la décrit le serveur (GET /api/app/pc/latest).</summary>
public sealed record ReleaseInfo(string Version, string Sha256, long Size, string DownloadPath, string? MinVersion, string Notes);

/// <summary>Une mise à jour qui ne peut pas aller plus loin : <see cref="StudentMessage"/> est montrable à l'élève, <see cref="Exception.Message"/> va au journal.</summary>
public sealed class UpdateFailedException(string logMessage, string studentMessage, bool serverUnavailable = false) : Exception(logMessage)
{
    public string StudentMessage { get; } = studentMessage;

    /// <summary>Vrai si le serveur ne propose pas (encore) de mise à jour : le développeur peut alors repasser par gh.</summary>
    public bool ServerUnavailable { get; } = serverUnavailable;
}

/// <summary>
/// Mise à jour SANS outil de développeur (revue du tour 2, C1) : le bouton « Mettre à jour » demande la dernière version au serveur Nemo
/// avec le jeton de l'élève, télécharge le zip publié par la CI, vérifie sa taille et son SHA-256, l'extrait, puis scripts\install.ps1 -Source
/// revérifie chaque fichier contre manifest.json, garde l'ancienne version et la remet en place si la nouvelle ne démarre pas.
/// Tout ce qui est ici est testable sans Windows ni réseau réel.
/// </summary>
public static class ServerUpdate
{
    /// <summary>Le zip PC fait quelques dizaines de Mo : au-delà, ce n'est pas un build Nemo (même borne que le serveur).</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    private static readonly Regex VersionRe = new(@"^\d{1,6}(\.\d{1,6}){1,3}$", RegexOptions.CultureInvariant);
    private static readonly Regex ShaRe = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    public const string LatestPath = "/api/app/pc/latest";

    /// <summary>Le manifeste du serveur, vérifié champ par champ ; null s'il est illisible ou incohérent.</summary>
    public static ReleaseInfo? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var version = Str("version");
            var sha = Str("sha256")?.ToLowerInvariant();
            var download = Str("download");
            if (version is null || !VersionRe.IsMatch(version) || sha is null || !ShaRe.IsMatch(sha)) return null;
            if (!r.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out var size) || size <= 0 || size > MaxBytes) return null;
            // Toujours une adresse RELATIVE sur le même serveur, pour cette version précise : jamais un lien vers ailleurs.
            if (download != $"/api/app/pc/download/{version}") return null;
            var min = Str("minVersion");
            return new ReleaseInfo(version, sha, size, download, min is not null && VersionRe.IsMatch(min) ? min : null, Str("notes") ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Installer seulement une version PLUS RÉCENTE (jamais un retour en arrière imposé par le réseau) ; version inconnue (build local) = oui.</summary>
    public static bool IsNewer(string? installed, ReleaseInfo release) =>
        string.IsNullOrWhiteSpace(installed) || VersionCheck.Compare(release.Version, installed) > 0;

    /// <summary>L'adresse complète d'un chemin du serveur (« https://nemo… » + « /api/… »).</summary>
    public static Uri ServerUri(string serverUrl, string path) => new(serverUrl.TrimEnd('/') + path);

    /// <summary>GET /api/app/pc/latest avec le jeton. Lève <see cref="UpdateFailedException"/> avec un message pour l'élève.</summary>
    public static async Task<ReleaseInfo> GetLatestAsync(HttpClient http, string serverUrl, string token, string? installed, CancellationToken ct = default)
    {
        var path = LatestPath + (string.IsNullOrEmpty(installed) ? "" : "?installed=" + Uri.EscapeDataString(installed));
        using var request = new HttpRequestMessage(HttpMethod.Get, ServerUri(serverUrl, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new UpdateFailedException("Serveur injoignable pour la mise à jour : " + ex.Message, "Nemo n'arrive pas à joindre le serveur. Vérifie la connexion Internet, puis réessaie.");
        }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new UpdateFailedException("Mise à jour : jeton refusé (401).", "Ce PC n'est plus relié à ton compte Nemo : relie-le de nouveau (Réglages), puis réessaie.");
                case HttpStatusCode.TooManyRequests:
                    throw new UpdateFailedException("Mise à jour : trop de demandes (429).", "Trop de tentatives de mise à jour : réessaie un peu plus tard.");
                case HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable:
                    throw new UpdateFailedException($"Mise à jour : aucune version publiée sur le serveur ({(int)response.StatusCode}).", SelfUpdate.UnavailableHelp, serverUnavailable: true);
            }
            if (!response.IsSuccessStatusCode)
                throw new UpdateFailedException($"Mise à jour : réponse {(int)response.StatusCode} du serveur.", "Le serveur Nemo n'a pas répondu correctement : réessaie plus tard.");
            return Parse(body) ?? throw new UpdateFailedException("Mise à jour : manifeste du serveur illisible.", "La mise à jour proposée par le serveur est illisible : réessaie plus tard.");
        }
    }

    /// <summary>
    /// Télécharge le fichier de <paramref name="release"/> dans <paramref name="destination"/> en calculant le SHA-256 au passage ; refuse (et efface)
    /// un fichier trop long, trop court ou d'empreinte différente. Rien n'est installé tant que cette méthode n'a pas réussi.
    /// </summary>
    public static async Task DownloadVerifiedAsync(HttpClient http, string serverUrl, string token, ReleaseInfo release, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ServerUri(serverUrl, release.DownloadPath));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new UpdateFailedException("Téléchargement refusé (429).", "Trop de téléchargements aujourd'hui : réessaie demain.");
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
        SelfUpdate.SilentArguments(scriptPath, installDir) + " -Source " + SelfUpdate.Quote(sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
