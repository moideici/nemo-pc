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

    public static void Load(AiPrefs prefs) => Prefs = prefs.Normalized();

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

    /// <summary>Le client de modèle d'un fournisseur NATIF, ou null pour un fournisseur « site ».</summary>
    public static ILlmClient? CreateClient(string providerId) => providerId switch
    {
        AiProviders.OpenAi => new OpenAiCodexClient(Http, NewDeviceAuth(), Vault),
        AiProviders.Gemini => new GeminiClient(Http, () => Vault.Get(SecretVault.ApiKey(AiProviders.Gemini))),
        AiProviders.ClaudeApi => new AnthropicClient(Http, () => Vault.Get(SecretVault.ApiKey(AiProviders.ClaudeApi))),
        _ => null
    };

    /// <summary>Pourquoi ce fournisseur ne peut pas servir maintenant (pas connecté, pas de clé…), ou null s'il est prêt.</summary>
    public static string? NotReadyReason(string providerId)
    {
        var info = AiProviders.Find(providerId);
        if (info is null || !info.IsNative) return "ce fournisseur passe par le site de l'assistant";
        return info.Auth switch
        {
            AuthKind.DeviceCode => OpenAiTokens.Parse(Vault.Get(SecretVault.OpenAiTokens)) is null ? "compte ChatGPT pas connecté" : null,
            AuthKind.ApiKey => Vault.Has(SecretVault.ApiKey(providerId)) ? null : "clé d'API pas enregistrée",
            _ => null
        };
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
