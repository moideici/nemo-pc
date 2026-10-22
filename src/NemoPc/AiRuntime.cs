using NemoPc.Core.Ai;
using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc;

/// <summary>
/// Le point d'accès de l'app à l'IA « native » (sans le site d'un assistant) : réglages (<see cref="AiPrefs"/>, gardés dans l'état de l'app comme
/// <see cref="ModelSettings"/>), coffre des secrets (clés d'API, jetons ChatGPT), et fabrique des clients de modèle. Tout ce qui est logique est dans
/// NemoPc.Core.Ai (testé) ; ici, seulement la colle.
/// </summary>
internal static class AiRuntime
{
    public static AiPrefs Prefs { get; private set; } = AiPrefs.Default.Normalized();

    /// <summary>Appelé à chaque changement de réglage pour l'enregistrer (branché par SessionRunner sur l'état de l'app).</summary>
    public static Action<AiPrefs>? Persist { get; set; }

    /// <summary>Adresse et jeton de Nemo (le serveur que lisent aussi les outils MCP).</summary>
    public static AppConfig? Config { get; set; }

    public static event Action? Changed;

    public static void Load(AiPrefs prefs)
    {
        Prefs = prefs.Normalized();
        // Les anciens secrets uniques (un compte ChatGPT, une clé par fournisseur) deviennent « Compte principal » : rien à refaire par l'élève.
        var migrated = Prefs.MigrateLegacySecrets(Vault);
        if (migrated.Accounts.Count != Prefs.Accounts.Count)
        {
            Prefs = migrated;
            Persist?.Invoke(Prefs);
            Log.Info("IA : anciens comptes repris comme « Compte principal ».");
        }
    }

    public static void Update(Func<AiPrefs, AiPrefs> change)
    {
        Prefs = change(Prefs).Normalized();
        Persist?.Invoke(Prefs);
        Changed?.Invoke();
    }

    private static SecretVault? _vault;
    public static SecretVault Vault => _vault ??= new SecretVault(AppPaths.Secrets, new DpapiProtector());

    // Pas de délai global : un flux de réponse dure ce qu'il dure ; l'annulation (jeton) et les garde-fous de la boucle le bornent.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public static OpenAiDeviceAuth NewDeviceAuth() => new(Http);

    /// <summary>Les comptes en pause (quota atteint) : partagés par tout ce qui appelle un modèle, pour ne pas réessayer un compte épuisé à chaque question.</summary>
    public static CooldownBook Cooldowns { get; } = new(() => DateTimeOffset.Now);

    /// <summary>Un compte vient de refuser (quota…) et un autre prend le relais : (compte épuisé, raison). L'interface peut le dire à l'élève.</summary>
    public static event Action<AiAccount, string>? AccountSwitched;

    private static ILlmClient CreateAccountClient(AiAccount account) => account.Provider switch
    {
        AiProviders.OpenAi => new OpenAiCodexClient(Http, NewDeviceAuth(), Vault, secretName: account.SecretName),
        AiProviders.Gemini => new GeminiClient(Http, () => Vault.Get(account.SecretName)),
        _ => new AnthropicClient(Http, () => Vault.Get(account.SecretName))
    };

    /// <summary>Un compte est utilisable quand son secret (jetons ou clé) est dans le coffre.</summary>
    public static bool AccountReady(AiAccount account) => Vault.Has(account.SecretName);

    /// <summary>
    /// Le client de modèle d'un fournisseur NATIF (ou null pour un fournisseur « site ») : tous ses comptes prêts derrière un seul client qui passe au
    /// suivant quand un compte est épuisé. <paramref name="preferredAccountId"/> : ce compte répond en premier (choix fait dans le panneau de Phiby).
    /// </summary>
    public static ILlmClient? CreateClient(string providerId, string? preferredAccountId = null)
    {
        if (AiProviders.Find(providerId) is not { IsNative: true }) return null;
        var accounts = Prefs.Ordered(providerId).Where(AccountReady).ToList();
        if (preferredAccountId is not null && accounts.FindIndex(a => a.Id == preferredAccountId) is var i and > 0)
        {
            var chosen = accounts[i];
            accounts.RemoveAt(i);
            accounts.Insert(0, chosen);
        }
        return new FailoverClient(accounts.Select(a => (a, CreateAccountClient(a))).ToList(), Cooldowns, (account, why) =>
        {
            Log.Warn($"IA : compte « {account.Label} » ({account.Provider}) indisponible ({why}) — relais sur le suivant.");
            AccountSwitched?.Invoke(account, why);
        });
    }

    /// <summary>Un client pour UN compte précis (le test d'un compte, la migration) : pas de relais sur un autre.</summary>
    public static ILlmClient CreateSingleClient(AiAccount account) => CreateAccountClient(account);

    /// <summary>Pourquoi ce fournisseur ne peut pas servir maintenant (aucun compte connecté…), ou null si au moins un compte est prêt.</summary>
    public static string? NotReadyReason(string providerId)
    {
        var info = AiProviders.Find(providerId);
        if (info is null || !info.IsNative) return "ce fournisseur passe par le site de l'assistant";
        if (Prefs.Ordered(providerId).Any(AccountReady)) return null;
        return info.Auth == AuthKind.DeviceCode ? "compte ChatGPT pas connecté" : "clé d'API pas enregistrée";
    }

    public static bool IsReady(string providerId) => NotReadyReason(providerId) is null;

    /// <summary>Le fournisseur qui construit les sessions : natif et prêt, sinon null (= le site de l'assistant, comme avant).</summary>
    public static ProviderInfo? SessionProviderIfNative()
    {
        var id = Prefs.SessionProvider;
        return AiProviders.Find(id) is { IsNative: true } info && Config is not null && IsReady(id) ? info : null;
    }

    /// <summary>Les outils du serveur Nemo par MCP (la même adresse que le connecteur de claude.ai / ChatGPT).</summary>
    public static McpClient CreateNemoMcp(Func<string, bool>? allow = null)
    {
        var config = Config ?? throw new InvalidOperationException("Pas de configuration Nemo.");
        return new McpClient(Http, Core.Assistants.ChatGptConnector.McpUrl(config), allow);
    }
}

/// <summary>
/// Une construction de session par un fournisseur natif, lancée en tâche de fond. L'appelant continue d'attendre la publication comme avant
/// (GET /api/exercises/recent) ; <see cref="Failed"/> se déclenche si le modèle s'arrête sans rien publier ou plante, pour retomber sur le site
/// de l'assistant plutôt que d'attendre pour rien — jamais de PC verrouillé devant un écran d'attente éternel.
/// </summary>
internal sealed class NativeBuildRun : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<string> _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private NativeBuildRun()
    {
    }

    public string ProviderLabel { get; private set; } = "";

    /// <summary>Terminé en échec, avec la raison (jamais en cas d'annulation volontaire).</summary>
    public Task<string> Failed => _failed.Task;

    /// <summary>Un jeton annulé quand ce fournisseur échoue OU quand <paramref name="outer"/> l'est : pour interrompre l'attente de la publication.</summary>
    public CancellationTokenSource LinkTo(CancellationToken outer)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _ = _failed.Task.ContinueWith(_ => { try { linked.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
        return linked;
    }

    /// <summary>Démarre la construction si un fournisseur natif est choisi et prêt ; sinon null (l'appelant utilise le site, comme avant).</summary>
    /// <param name="prompt">La demande telle qu'écrite pour le site (commande <c>/nemo-prompt-…</c> comprise) : adaptée ici en consigne écrite.</param>
    /// <param name="background">En arrière-plan : le plus petit modèle du fournisseur si l'option « arrière-plan » est cochée.</param>
    public static NativeBuildRun? TryStart(string prompt, bool background, bool scan = false)
    {
        if (AiRuntime.SessionProviderIfNative() is not { } info || AiRuntime.CreateClient(info.Id) is not { } client) return null;
        var run = new NativeBuildRun { ProviderLabel = info.Label };
        var choice = AiRuntime.Prefs.ChoiceFor(info.Id);
        if (background && ModelSettings.Current.BackgroundSmallest) choice = Smallest(info, choice);
        var written = Core.Assistants.AssistantSite.ChatGpt.Adapt(prompt); // pas de commandes à barre oblique hors du site : la consigne écrite
        Log.Info($"Construction native : {info.Label}, modèle {choice.Model}, effort {choice.Effort}{(background ? " (arrière-plan)" : "")}.");
        _ = run.RunAsync(client, written, choice, scan);
        return run;
    }

    /// <summary>Le plus petit modèle proposé par le fournisseur (le premier de sa liste est le plus petit ou le défaut), effort au plus bas.</summary>
    private static ModelEffort Smallest(ProviderInfo info, ModelEffort current)
    {
        var cheapest = info.Id switch
        {
            AiProviders.OpenAi => "gpt-5-mini",
            AiProviders.Gemini => "gemini-2.5-flash-lite",
            AiProviders.ClaudeApi => "claude-haiku-5-5",
            _ => current.Model
        };
        return new ModelEffort(cheapest, info.HasEffort("low") ? "low" : current.Effort);
    }

    private async Task RunAsync(ILlmClient client, string prompt, ModelEffort choice, bool scan)
    {
        var mcp = AiRuntime.CreateNemoMcp();
        try
        {
            await mcp.ConnectAsync(_cts.Token).ConfigureAwait(false);
            var result = await SessionBuildAgent.RunAsync(client, mcp, choice, prompt,
                e => { if (e is AgentToolStarted s) Log.Info($"Construction native : outil {s.Name}."); }, _cts.Token,
                scan ? SessionBuildAgent.ScanSystemPrompt : null, scan ? SessionBuildAgent.IsScanDoneTool : null).ConfigureAwait(false);
            if (result.Published) Log.Info(scan ? "Tâche native terminée." : "Construction native : séance publiée.");
            else Fail(result.Error ?? "Le modèle n'a rien publié.");
        }
        catch (OperationCanceledException)
        {
            // annulé volontairement : ni échec ni bruit
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void Fail(string reason)
    {
        Log.Warn($"Construction native en échec ({ProviderLabel}) : {reason}");
        _failed.TrySetResult(reason);
    }

    public void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Cancel();
        _cts.Dispose();
    }
}
