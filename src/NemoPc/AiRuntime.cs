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

    // ------------------------------------------------------------------ modèles : la vraie liste de chaque fournisseur

    private static ModelCatalogStore? _catalog;
    public static ModelCatalogStore Catalog => _catalog ??= new ModelCatalogStore(AppPaths.ModelCatalog);

    /// <summary>Une liste de modèles vient d'être relue chez un fournisseur (les écrans qui la montrent se redessinent).</summary>
    public static event Action<string>? ModelsChanged;

    /// <summary>Les modèles à proposer pour ce fournisseur : la liste réelle gardée en cache, sinon la liste de secours de Nemo.</summary>
    public static IReadOnlyList<ModelOption> ModelsFor(string providerId)
    {
        var catalog = Catalog.Get(providerId);
        if (catalog.Count > 0) return catalog.Select(m => new ModelOption(m.Id, m.Label)).ToList();
        return AiProviders.Find(providerId)?.Models ?? [];
    }

    /// <summary>Le modèle et l'effort à utiliser VRAIMENT : le choix enregistré, sauf si ce modèle n'existe plus chez le fournisseur (alors le premier proposé).</summary>
    public static ModelEffort ChoiceFor(string providerId) =>
        ModelChoiceResolver.Resolve(Prefs.ChoiceFor(providerId), Catalog.Get(providerId), savedWasDefault: !Prefs.Choices.ContainsKey(providerId));

    /// <summary>Les niveaux d'effort que ce modèle accepte (null = on ne sait pas : tous).</summary>
    public static IReadOnlyList<string>? EffortsOf(string providerId, string model) =>
        Catalog.Get(providerId).FirstOrDefault(m => string.Equals(m.Id, model, StringComparison.OrdinalIgnoreCase))?.Efforts;

    public static string CatalogAge(string providerId)
    {
        if (Catalog.FetchedAt(providerId) is not { } at) return "liste de secours";
        var age = DateTimeOffset.Now - at;
        return age < TimeSpan.FromMinutes(2) ? "à l'instant"
            : age < TimeSpan.FromHours(1) ? $"il y a {(int)age.TotalMinutes} min"
            : age < TimeSpan.FromDays(1) ? $"il y a {(int)age.TotalHours} h"
            : $"il y a {(int)age.TotalDays} j";
    }

    /// <summary>
    /// Demande au fournisseur les modèles qu'il propose AUJOURD'HUI (avec le premier compte qui répond) et les garde. Ne lève jamais : une panne laisse la liste
    /// précédente (ou celle de secours). Vrai si une liste fraîche a été obtenue.
    /// </summary>
    public static async Task<bool> RefreshModelsAsync(string providerId, CancellationToken ct = default)
    {
        foreach (var account in Prefs.Ordered(providerId).Where(AccountReady))
        {
            try
            {
                if (CreateSingleClient(account) is not IModelLister lister) return false;
                var models = await lister.ListModelsAsync(ct).ConfigureAwait(false);
                if (models.Count == 0) { Log.Warn($"IA : {providerId} n'a renvoyé aucun modèle (liste précédente gardée)."); continue; }
                Catalog.Set(providerId, models, DateTimeOffset.Now);
                Log.Info($"IA : {models.Count} modèle(s) chez {providerId} ({string.Join(", ", models.Take(4).Select(m => m.Id))}…).");
                ModelsChanged?.Invoke(providerId);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Warn($"IA : liste des modèles de {providerId} non lue (compte « {account.Label} ») : {ex.Message}");
            }
        }
        return false;
    }

    /// <summary>Relit en arrière-plan la liste de chaque fournisseur connecté dont la dernière lecture date de plus de 12 h.</summary>
    public static void RefreshStaleModelsInBackground()
    {
        foreach (var info in AiProviders.Natives)
            if (IsReady(info.Id) && Catalog.IsStale(info.Id, DateTimeOffset.Now)) _ = RefreshModelsAsync(info.Id);
    }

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

    /// <summary>
    /// « Vérifier le forfait » : ce que le fournisseur dit de CE compte. OpenAI : le forfait et la consommation de chaque fenêtre de limite (5 h, 7 j) ; Claude et Gemini : la clé
    /// est-elle valide (ces fournisseurs ne donnent pas le quota restant). Lève une <see cref="LlmException"/> lisible si la connexion est refusée.
    /// </summary>
    public static async Task<string> CheckAccountAsync(AiAccount account, CancellationToken ct = default)
    {
        var client = CreateAccountClient(account);
        var text = client switch
        {
            OpenAiCodexClient openAi => await openAi.UsageSummaryAsync(ct).ConfigureAwait(false),
            IModelLister lister => $"Clé valide · {(await lister.ListModelsAsync(ct).ConfigureAwait(false)).Count} modèle(s) accessibles (ce fournisseur ne donne pas le quota restant : un appel refusé le dira dans le lecteur de génération).",
            _ => "Compte prêt."
        };
        if (Cooldowns.CoolingUntil(account.Id) is { } until) text += $" · en pause dans Nemo jusqu'à {until:HH:mm} (limite atteinte)";
        return text;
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

    /// <summary>
    /// L'élève a choisi un fournisseur NATIF pour ses séances mais aucun de ses comptes n'est prêt (clé absente, compte à reconnecter) : un AUTRE fournisseur déjà connecté
    /// (OpenAI, Claude par clé, puis Gemini en dernier recours) prend la main, plutôt que de passer tout de suite par le site. Null s'il n'en a choisi aucun ou qu'aucun n'est prêt.
    /// </summary>
    public static ProviderInfo? AnyReadyNativeProvider()
    {
        if (Config is null || AiProviders.Find(Prefs.SessionProvider) is not { IsNative: true }) return null;
        foreach (var id in new[] { AiProviders.OpenAi, AiProviders.ClaudeApi, AiProviders.Gemini })
            if (AiProviders.Find(id) is { IsNative: true } info && IsReady(id)) return info;
        return null;
    }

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
/// (GET /api/exercises/recent) ; <see cref="Failed"/> se déclenche seulement quand TOUS les fournisseurs prêts ont échoué (OpenAI, puis Claude par clé,
/// puis Gemini en dernier recours), pour retomber sur le site de l'assistant plutôt que d'attendre pour rien — jamais de PC verrouillé devant un écran
/// d'attente éternel. <see cref="Feed"/> raconte tout ce qui se passe (voir <see cref="GenerationFeed"/>) ; <see cref="PreviewChanged"/> en donne le texte.
/// </summary>
internal sealed class NativeBuildRun : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<string> _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private NativeBuildRun()
    {
    }

    public string ProviderLabel { get; private set; } = "";

    /// <summary>Le journal complet de la génération (outils, résultats, bascules de compte ou de fournisseur, texte en direct).</summary>
    public GenerationFeed Feed { get; } = new();

    /// <summary>Le journal rendu en texte, à chaque changement (appelé depuis un fil d'arrière-plan).</summary>
    public event Action<string>? PreviewChanged;

    /// <summary>Terminé en échec, avec la raison (jamais en cas d'annulation volontaire).</summary>
    public Task<string> Failed => _failed.Task;

    private void Changed() => PreviewChanged?.Invoke(Feed.Render());

    /// <summary>Un jeton annulé quand ce fournisseur échoue OU quand <paramref name="outer"/> l'est : pour interrompre l'attente de la publication.</summary>
    public CancellationTokenSource LinkTo(CancellationToken outer)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _ = _failed.Task.ContinueWith(_ => { try { linked.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
        return linked;
    }

    private sealed record Attempt(ProviderInfo Info, ILlmClient Client, ModelEffort Choice);

    /// <summary>Démarre la construction si un fournisseur natif est choisi et prêt ; sinon null (l'appelant utilise le site, comme avant).</summary>
    /// <param name="prompt">La demande telle qu'écrite pour le site (commande <c>/nemo-prompt-…</c> comprise) : adaptée ici en consigne écrite.</param>
    /// <param name="background">En arrière-plan : le plus petit modèle du fournisseur si l'option « arrière-plan » est cochée.</param>
    public static NativeBuildRun? TryStart(string prompt, bool background, bool scan = false)
    {
        if ((AiRuntime.SessionProviderIfNative() ?? AiRuntime.AnyReadyNativeProvider()) is not { } primary) return null;
        var attempts = BuildChain(primary, background);
        if (attempts.Count == 0) return null;
        var run = new NativeBuildRun { ProviderLabel = attempts[0].Info.Label };
        var written = Core.Assistants.AssistantSite.ChatGpt.Adapt(prompt); // pas de commandes à barre oblique hors du site : la consigne écrite
        Log.Info($"Construction native : {string.Join(" puis ", attempts.Select(a => $"{a.Info.Label} ({a.Choice.Model})"))}{(background ? " (arrière-plan)" : "")}.");
        _ = run.RunAsync(attempts, written, scan);
        return run;
    }

    /// <summary>Le fournisseur choisi d'abord, puis les autres déjà connectés : OpenAI, Claude (clé), et Gemini TOUT À LA FIN (dernier recours).</summary>
    private static List<Attempt> BuildChain(ProviderInfo primary, bool background)
    {
        var ids = new List<string> { primary.Id };
        foreach (var id in new[] { AiProviders.OpenAi, AiProviders.ClaudeApi, AiProviders.Gemini })
            if (!ids.Contains(id) && AiProviders.Find(id) is { IsNative: true } && AiRuntime.IsReady(id)) ids.Add(id);
        var attempts = new List<Attempt>();
        foreach (var id in ids)
        {
            if (AiProviders.Find(id) is not { } info || AiRuntime.CreateClient(id) is not { } client) continue;
            var choice = AiRuntime.ChoiceFor(id);
            if (background && ModelSettings.Current.BackgroundSmallest) choice = Smallest(info, choice);
            attempts.Add(new Attempt(info, client, choice));
        }
        return attempts;
    }

    /// <summary>Le plus petit modèle proposé par le fournisseur, avec un effort MOYEN : à l'effort bas, il s'arrêtait sans rien publier (constaté le 18/11/2026).</summary>
    private static ModelEffort Smallest(ProviderInfo info, ModelEffort current)
    {
        // Le plus petit modèle que le fournisseur propose MAINTENANT ; sans liste, le nom habituel (jamais gpt-5-mini : un compte ChatGPT le refuse).
        var cheapest = ModelChoiceResolver.Smallest(AiRuntime.Catalog.Get(info.Id))?.Id ?? info.Id switch
        {
            AiProviders.Gemini => "gemini-2.5-flash-lite",
            AiProviders.ClaudeApi => "claude-haiku-5-5",
            _ => current.Model
        };
        return new ModelEffort(cheapest, info.HasEffort("medium") ? "medium" : current.Effort);
    }

    private async Task RunAsync(IReadOnlyList<Attempt> attempts, string prompt, bool scan)
    {
        void OnSwitch(AiAccount account, string why)
        {
            Feed.Note(FeedKind.Switch, $"Compte « {account.Label} » ({account.Provider}) indisponible : {why} → compte suivant");
            Changed();
        }
        AiRuntime.AccountSwitched += OnSwitch;
        try
        {
            Feed.Note(FeedKind.Info, "Connexion au serveur Nemo…");
            Changed();
            var mcp = AiRuntime.CreateNemoMcp();
            await mcp.ConnectAsync(_cts.Token).ConfigureAwait(false);
            Feed.Note(FeedKind.Ok, "Serveur Nemo connecté");
            string? lastError = null;
            for (var i = 0; i < attempts.Count; i++)
            {
                var attempt = attempts[i];
                ProviderLabel = attempt.Info.Label;
                Feed.Note(FeedKind.Info, $"{attempt.Info.Label} · modèle {attempt.Choice.Model} · effort {attempt.Choice.Effort}{(i > 0 ? " (repli)" : "")}");
                Changed();
                SessionBuildAgent.Result result;
                // Panne PASSAGÈRE du fournisseur (« forte demande », 503) : jusqu'à 3 essais chez lui, 6 s d'écart, avant de passer au suivant.
                for (var retry = 0; ; retry++)
                {
                    result = await SessionBuildAgent.RunAsync(attempt.Client, mcp, attempt.Choice, prompt,
                        e =>
                        {
                            if (e is AgentToolStarted s) Log.Info($"Construction native : outil {s.Name}.");
                            Feed.Add(e);
                            Changed();
                        }, _cts.Token,
                        scan ? SessionBuildAgent.ScanSystemPrompt : null, scan ? SessionBuildAgent.IsScanDoneTool : null,
                        scan ? SessionBuildAgent.ScanNudge : null).ConfigureAwait(false);
                    if (result.Published || retry >= 2 || !UsageLimit.IsTransient(result.Error)) break;
                    Feed.Note(FeedKind.Switch, $"{attempt.Info.Label} : panne passagère ({result.Error}) — nouvel essai dans 6 s");
                    Changed();
                    await Task.Delay(TimeSpan.FromSeconds(6), _cts.Token).ConfigureAwait(false);
                }
                if (result.Published)
                {
                    Log.Info(scan ? "Tâche native terminée." : $"Construction native : séance publiée ({attempt.Info.Label}).");
                    Feed.Note(FeedKind.Ok, scan ? "Tâche terminée" : "Séance publiée");
                    Changed();
                    return;
                }
                lastError = result.Error ?? "le modèle n'a rien publié";
                Log.Warn($"Construction native : {attempt.Info.Label} a échoué : {lastError}");
                Feed.Note(FeedKind.Fail, $"{attempt.Info.Label} a échoué : {lastError}");
                if (i + 1 < attempts.Count) Feed.Note(FeedKind.Switch, $"Bascule sur {attempts[i + 1].Info.Label}");
                Changed();
            }
            Fail(lastError ?? "Le modèle n'a rien publié.");
        }
        catch (OperationCanceledException)
        {
            // annulé volontairement : ni échec ni bruit
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
        finally
        {
            AiRuntime.AccountSwitched -= OnSwitch;
        }
    }

    private void Fail(string reason)
    {
        Log.Warn($"Construction native en échec ({ProviderLabel}) : {reason}");
        Feed.Note(FeedKind.Fail, "Tous les fournisseurs ont échoué : " + reason);
        Changed();
        _failed.TrySetResult(reason);
    }

    public void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>L'élève préfère passer par le site de l'assistant : la construction native s'arrête et l'appelant retombe sur le site (comme après un échec).</summary>
    public void GiveUp()
    {
        Log.Info("Construction native abandonnée par l'élève : passage par le site de l'assistant.");
        _failed.TrySetResult("abandonnée par l'élève");
        Cancel();
    }

    public void Dispose()
    {
        Cancel();
        _cts.Dispose();
    }
}
