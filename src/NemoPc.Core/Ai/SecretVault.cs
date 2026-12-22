using System.Text;
using System.Text.Json;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Ai;

/// <summary>
/// Le coffre des secrets de l'IA (clés d'API, jetons de connexion) : un fichier à part, chaque valeur chiffrée avec DPAPI (<see cref="ISecretProtector"/>).
/// Rien n'est jamais écrit en clair ni journalisé. Un fichier illisible (autre compte Windows, abîmé) donne un coffre vide : on redemandera la connexion.
/// </summary>
public sealed class SecretVault
{
    private readonly string _path;
    private readonly ISecretProtector _protector;
    private readonly object _gate = new();
    private Dictionary<string, string> _items;
    // Empreinte du CONTENU vu en dernier : la date et la taille ne suffisent pas (deux jetons de même longueur écrits dans la même
    // milliseconde passaient inaperçus, et l'autre processus gardait un jeton de renouvellement déjà consommé).
    private string? _seenHash;
    // Plusieurs processus Nemo partagent ce fichier : sans verrou commun ni relecture, l'un écrasait les jetons renouvelés par l'autre
    // (le jeton de renouvellement n'est valable qu'une fois : « connexion refusée » ensuite).
    private readonly Mutex _shared;

    public SecretVault(string path, ISecretProtector protector)
    {
        _path = path;
        _protector = protector;
        _items = Load(path);
        Remember();
        _shared = new Mutex(false, @"Local\NemoPcSecrets-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..16]);
    }

    private static string? HashOfFile(string path)
    {
        try { return File.Exists(path) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) : null; }
        catch (IOException) { return "?"; } // fichier en cours d'écriture : on relira au prochain appel
        catch (UnauthorizedAccessException) { return "?"; }
    }

    private void Remember() => _seenHash = HashOfFile(_path);

    /// <summary>Relit le fichier s'il a changé depuis (un autre processus y a écrit).</summary>
    private void Refresh()
    {
        var hash = HashOfFile(_path);
        if (hash == "?" || hash == _seenHash) return;
        _items = Load(_path);
        _seenHash = hash;
    }

    /// <summary>
    /// Verrou entre processus utilisable autour d'un <c>await</c> (renouvellement d'un jeton à usage unique) : un fichier ouvert sans partage.
    /// Au bout de 30 s sans l'obtenir, on continue sans lui plutôt que de bloquer la connexion.
    /// </summary>
    public async Task<IDisposable> LockAsync(string name, CancellationToken ct = default)
    {
        var path = _path + ".lock-" + Convert.ToHexString(SHA256Of(name))[..12];
        var until = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (DateTime.UtcNow < until)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new NoLock();
            }
        }
    }

    private sealed class NoLock : IDisposable { public void Dispose() { } }

    private static byte[] SHA256Of(string text) => System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));

    /// <summary>Exécute <paramref name="action"/> seul, tous processus Nemo confondus (verrou nommé de la session Windows).</summary>
    public T WithSharedLock<T>(Func<T> action)
    {
        var owned = false;
        try
        {
            try { owned = _shared.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { owned = true; }
            return action();
        }
        finally
        {
            if (owned) _shared.ReleaseMutex();
        }
    }

    public string? Get(string name)
    {
        lock (_gate)
        {
            Refresh();
            if (!_items.TryGetValue(name, out var stored)) return null;
            try
            {
                return Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(stored)));
            }
            catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
            {
                return null;
            }
        }
    }

    public bool Has(string name) => Get(name) is { Length: > 0 };

    public void Set(string name, string value)
    {
        lock (_gate)
        {
            WithSharedLock(() =>
            {
                Refresh();
                _items[name] = Convert.ToBase64String(_protector.Protect(Encoding.UTF8.GetBytes(value)));
                Save();
                return 0;
            });
        }
    }

    public void Remove(string name)
    {
        lock (_gate)
        {
            WithSharedLock(() =>
            {
                Refresh();
                if (_items.Remove(name)) Save();
                return 0;
            });
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_items));
        File.Move(temp, _path, overwrite: true);
        Remember();
    }

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new();
        }
    }

    // Noms des secrets : un seul endroit pour ne pas se tromper de clé.
    public const string OpenAiTokens = "openai-tokens";
    public static string ApiKey(string providerId) => "apikey-" + providerId;

    /// <summary>Le secret d'un compte (jetons ChatGPT en JSON, ou clé d'API) : voir <see cref="AiAccount"/>. Les deux noms ci-dessus sont ceux d'AVANT les comptes multiples.</summary>
    public static string AccountSecret(string accountId) => "account-" + accountId;
}
