using System.Runtime.CompilerServices;
using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>
/// Un compte chez un fournisseur (un abonnement ChatGPT, une clé Gemini, une clé Claude…). On peut en connecter plusieurs par fournisseur : un compte
/// épuisé (quota, limite horaire) laisse la main au suivant sans que l'élève ait rien à faire (<see cref="FailoverClient"/>).
/// Le secret (jetons ou clé) est dans le coffre chiffré, sous <see cref="SecretName"/> ; ici, jamais de secret.
/// </summary>
public sealed record AiAccount(string Id, string Provider, string Label)
{
    public string SecretName => SecretVault.AccountSecret(Id);

    public static AiAccount New(string provider, string label) =>
        new(Guid.NewGuid().ToString("N")[..8], provider, string.IsNullOrWhiteSpace(label) ? "Compte" : label.Trim());
}

public static class AiAccountBook
{
    /// <summary>Les comptes d'un fournisseur, le compte par défaut d'abord, puis dans l'ordre où ils ont été ajoutés.</summary>
    public static IReadOnlyList<AiAccount> Ordered(this AiPrefs prefs, string provider)
    {
        var mine = prefs.Accounts.Where(a => a.Provider == provider).ToList();
        if (prefs.DefaultAccount.TryGetValue(provider, out var first) && mine.FindIndex(a => a.Id == first) is var i and > 0)
        {
            var chosen = mine[i];
            mine.RemoveAt(i);
            mine.Insert(0, chosen);
        }
        return mine;
    }

    public static AiPrefs WithAccount(this AiPrefs prefs, AiAccount account)
    {
        var accounts = prefs.Accounts.Where(a => a.Id != account.Id).Append(account).ToList();
        var defaults = new Dictionary<string, string>(prefs.DefaultAccount);
        defaults.TryAdd(account.Provider, account.Id); // le premier compte d'un fournisseur en devient le compte par défaut
        return (prefs with { Accounts = accounts, DefaultAccount = defaults }).Normalized();
    }

    public static AiPrefs WithoutAccount(this AiPrefs prefs, string accountId)
    {
        var gone = prefs.Accounts.FirstOrDefault(a => a.Id == accountId);
        if (gone is null) return prefs;
        var accounts = prefs.Accounts.Where(a => a.Id != accountId).ToList();
        var defaults = new Dictionary<string, string>(prefs.DefaultAccount);
        if (defaults.TryGetValue(gone.Provider, out var d) && d == accountId)
        {
            defaults.Remove(gone.Provider);
            if (accounts.FirstOrDefault(a => a.Provider == gone.Provider) is { } next) defaults[gone.Provider] = next.Id;
        }
        return (prefs with { Accounts = accounts, DefaultAccount = defaults }).Normalized();
    }

    public static AiPrefs Renamed(this AiPrefs prefs, string accountId, string label) =>
        (prefs with { Accounts = prefs.Accounts.Select(a => a.Id == accountId && !string.IsNullOrWhiteSpace(label) ? a with { Label = label.Trim() } : a).ToList() }).Normalized();

    public static AiPrefs WithDefaultAccount(this AiPrefs prefs, string accountId)
    {
        if (prefs.Accounts.FirstOrDefault(a => a.Id == accountId) is not { } account) return prefs;
        var defaults = new Dictionary<string, string>(prefs.DefaultAccount) { [account.Provider] = account.Id };
        return (prefs with { DefaultAccount = defaults }).Normalized();
    }

    /// <summary>
    /// Reprend les anciens secrets uniques (un seul compte ChatGPT, une seule clé par fournisseur, d'avant les comptes multiples) comme « Compte principal »
    /// de leur fournisseur. Idempotent : sans ancien secret, ou si le fournisseur a déjà un compte, rien ne change.
    /// </summary>
    public static AiPrefs MigrateLegacySecrets(this AiPrefs prefs, SecretVault vault)
    {
        var result = prefs;
        foreach (var provider in AiProviders.Natives)
        {
            if (result.Accounts.Any(a => a.Provider == provider.Id)) continue;
            var legacyName = provider.Auth == AuthKind.DeviceCode ? SecretVault.OpenAiTokens : SecretVault.ApiKey(provider.Id);
            if (vault.Get(legacyName) is not { Length: > 0 } secret) continue;
            var account = new AiAccount("main-" + provider.Id, provider.Id, "Compte principal");
            vault.Set(account.SecretName, secret);
            vault.Remove(legacyName);
            result = result.WithAccount(account);
        }
        return result;
    }
}

/// <summary>Quels comptes sont « en pause » (quota atteint) et jusqu'à quand : on ne les réessaie pas à chaque question.</summary>
public sealed class CooldownBook(Func<DateTimeOffset> clock)
{
    private readonly Dictionary<string, DateTimeOffset> _until = [];
    private readonly object _gate = new();

    public static readonly TimeSpan Default = TimeSpan.FromMinutes(10);

    public void Cool(string accountId, TimeSpan? span = null)
    {
        lock (_gate) _until[accountId] = clock() + (span ?? Default);
    }

    public bool IsCooling(string accountId)
    {
        lock (_gate) return _until.TryGetValue(accountId, out var until) && clock() < until;
    }

    public void Clear(string accountId)
    {
        lock (_gate) _until.Remove(accountId);
    }

    public DateTimeOffset? CoolingUntil(string accountId)
    {
        lock (_gate) return _until.TryGetValue(accountId, out var until) && clock() < until ? until : null;
    }
}

/// <summary>
/// Plusieurs comptes d'un même fournisseur derrière un seul client : la question part au premier compte disponible ; si celui-ci refuse AVANT d'avoir
/// répondu quoi que ce soit (quota ou limite atteinte, connexion perdue, serveur surchargé), le suivant prend le relais et le compte épuisé est mis en pause.
/// Une erreur en plein milieu d'une réponse n'est jamais rejouée sur un autre compte (la réponse serait coupée ou doublée).
/// </summary>
public sealed class FailoverClient : ILlmClient
{
    private readonly IReadOnlyList<(AiAccount Account, ILlmClient Client)> _clients;
    private readonly CooldownBook _cooldowns;
    private readonly Action<AiAccount, string>? _onSwitch;

    public FailoverClient(IReadOnlyList<(AiAccount Account, ILlmClient Client)> clients, CooldownBook cooldowns, Action<AiAccount, string>? onSwitch = null)
    {
        _clients = clients;
        _cooldowns = cooldowns;
        _onSwitch = onSwitch;
    }

    /// <summary>Faut-il essayer le compte suivant après cette erreur ? Quota / limite, connexion refusée, serveur en panne : oui. Une demande invalide : non (le suivant dirait pareil).</summary>
    public static bool ShouldFailOver(LlmException ex) =>
        ex.AuthProblem || ex.Status is 402 or 429 or >= 500 ||
        ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("usage limit", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("limite", StringComparison.OrdinalIgnoreCase);

    public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (_clients.Count == 0) throw new LlmException("Aucun compte connecté pour ce fournisseur.", authProblem: true);
        // Les comptes en pause passent en dernier recours : s'ils sont tous en pause, on réessaie quand même (la pause est une estimation).
        var order = _clients.Where(c => !_cooldowns.IsCooling(c.Account.Id)).Concat(_clients.Where(c => _cooldowns.IsCooling(c.Account.Id))).ToList();
        LlmException? last = null;
        for (var i = 0; i < order.Count; i++)
        {
            var (account, client) = order[i];
            var yielded = false;
            await using var enumerator = client.StreamAsync(request, ct).GetAsyncEnumerator(ct);
            while (true)
            {
                bool has;
                try
                {
                    has = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (LlmException ex) when (!yielded && ShouldFailOver(ex) && i + 1 < order.Count)
                {
                    last = ex;
                    _cooldowns.Cool(account.Id, ex.AuthProblem ? TimeSpan.FromHours(1) : ex.RetryAfter is { } wait && wait > TimeSpan.Zero ? wait : CooldownBook.Default);
                    _onSwitch?.Invoke(account, ex.Message);
                    break; // compte suivant
                }
                if (!has)
                {
                    _cooldowns.Clear(account.Id);
                    yield break;
                }
                yielded = true;
                yield return enumerator.Current;
            }
        }
        throw last ?? new LlmException("Aucun compte n'a pu répondre.");
    }
}
