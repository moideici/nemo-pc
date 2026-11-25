using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NemoPc.Core.Storage;

namespace NemoPc.Core.EcoleDirecte;

/// <summary>Les secrets du compte EcoleDirecte : chiffrés (DPAPI, ce compte Windows seulement), jamais envoyés au serveur Nemo, jamais journalisés.</summary>
public sealed record EdAccount(string Identifier, string Password, EdTrust? Trust)
{
    public override string ToString() => "EdAccount (secrets masqués)";
}

/// <summary>Ce que l'app sait des lectures (rien de secret) : de quoi décider quand relire et le dire à l'élève.</summary>
public sealed record EdState
{
    public DateTimeOffset? LastAttempt { get; init; }
    public DateTimeOffset? LastSuccess { get; init; }
    /// <summary>Avant cette heure, aucune lecture automatique (pause après un échec).</summary>
    public DateTimeOffset? NextAllowed { get; init; }
    /// <summary>La raison d'un ARRÊT : rien ne repart tout seul tant que l'élève n'a pas agi.</summary>
    public EdFailureKind? Halt { get; init; }
    public string? Message { get; init; }
}

public sealed class EdAccountStore(string path, ISecretProtector protector)
{
    private sealed class Data
    {
        public int V { get; set; } = 1;
        public string? Account { get; set; }
        public EdState State { get; set; } = new();
    }

    private readonly object _gate = new();

    private Data Read()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data() : new Data(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new Data(); }
    }

    private void Write(Data data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data));
        File.Move(temp, path, overwrite: true);
    }

    public EdAccount? Account()
    {
        lock (_gate)
        {
            if (Read().Account is not { } secret) return null;
            try { return JsonSerializer.Deserialize<EdAccount>(Encoding.UTF8.GetString(protector.Unprotect(Convert.FromBase64String(secret)))); }
            catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return null; } // autre session Windows, fichier abîmé
        }
    }

    public EdState State { get { lock (_gate) return Read().State; } }

    public void SaveAccount(EdAccount account)
    {
        lock (_gate)
        {
            var data = Read();
            data.Account = Convert.ToBase64String(protector.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(account))));
            Write(data);
        }
    }

    public void SaveState(EdState state)
    {
        lock (_gate)
        {
            var data = Read();
            data.State = state;
            Write(data);
        }
    }

    /// <summary>« Oublier mes identifiants » : le fichier disparaît entièrement.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            File.Delete(path + ".tmp");
            File.Delete(path);
        }
    }
}
