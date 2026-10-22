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

    public SecretVault(string path, ISecretProtector protector)
    {
        _path = path;
        _protector = protector;
        _items = Load(path);
    }

    public string? Get(string name)
    {
        lock (_gate)
        {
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
            _items[name] = Convert.ToBase64String(_protector.Protect(Encoding.UTF8.GetBytes(value)));
            Save();
        }
    }

    public void Remove(string name)
    {
        lock (_gate)
        {
            if (_items.Remove(name)) Save();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_items));
        File.Move(temp, _path, overwrite: true);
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
