using System.Diagnostics;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;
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

    /// <summary>Identifiant stable du PC : le serveur partage le bail IA entre ses appareils sans recevoir le jeton OpenAI.</summary>
    public static string? DeviceId { get; set; }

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

    private static GenerationLedgerStore? _ledger;
    /// <summary>Le journal des générations, un seul pour toute l'app (il porte le budget d'appels de chaque créneau).</summary>
    public static GenerationLedgerStore Ledger => _ledger ??= new GenerationLedgerStore(AppPaths.GenerationLedger);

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
    /// précédente (ou celle de secours) et dit pourquoi. Le client est celui du compte SANS le bail de génération : lire une liste n'est pas une génération.
    /// </summary>
    public static async Task<ModelRefreshResult> TryRefreshModelsAsync(string providerId, CancellationToken ct = default)
    {
        var who = Short(providerId);
        ModelRefreshResult last = new(false, "aucun compte prêt");
        foreach (var account in Prefs.Ordered(providerId).Where(AccountReady))
        {
            var result = await ModelRefresh.RunAsync(CreateAccountClient(account), providerId, who, Catalog, DateTimeOffset.Now, ct).ConfigureAwait(false);
            if (result.Ok)
            {
                Log.Info($"IA : {result.Count} modèle(s) chez {providerId} ({string.Join(", ", Catalog.Get(providerId).Take(4).Select(m => m.Id))}…).");
                ModelsChanged?.Invoke(providerId);
                return result;
            }
            Log.Warn($"IA : liste des modèles de {providerId} non lue (compte « {account.Label} ») : {result.Why}");
            last = result;
        }
        return last;
    }

    public static async Task<bool> RefreshModelsAsync(string providerId, CancellationToken ct = default) => (await TryRefreshModelsAsync(providerId, ct).ConfigureAwait(false)).Ok;

    private static string Short(string providerId) => providerId switch
    {
        AiProviders.OpenAi => "OpenAI", AiProviders.Gemini => "Gemini", AiProviders.Nvidia => "NVIDIA", _ => "Claude"
    };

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
        AiProviders.Nvidia => new NvidiaClient(Http, () => Vault.Get(account.SecretName)),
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
        var failover = new FailoverClient(accounts.Select(a => (a, CreateAccountClient(a))).ToList(), Cooldowns, (account, why) =>
        {
            Log.Warn($"IA : compte « {account.Label} » ({account.Provider}) indisponible ({why}) — relais sur le suivant.");
            AccountSwitched?.Invoke(account, why);
        });
        return WithSharedGenerationLease(failover);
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
            NvidiaClient nvidia => $"Clé enregistrée · {(await nvidia.ListModelsAsync(ct).ConfigureAwait(false)).Count} modèle(s) de conversation visibles. NVIDIA ne contrôle la clé qu'à la première question : « Tester » la vérifie.",
            IModelLister lister => $"Clé valide · {(await lister.ListModelsAsync(ct).ConfigureAwait(false)).Count} modèle(s) accessibles (ce fournisseur ne donne pas le quota restant : un appel refusé le dira dans le lecteur de génération).",
            _ => "Compte prêt."
        };
        if (Cooldowns.CoolingUntil(account.Id) is { } until) text += $" · en pause dans Nemo jusqu'à {until:HH:mm} (limite atteinte)";
        return text;
    }

    /// <summary>Un client pour UN compte précis (le test d'un compte, la migration) : pas de relais sur un autre.</summary>
    public static ILlmClient CreateSingleClient(AiAccount account) => WithSharedGenerationLease(CreateAccountClient(account));

    private static ILlmClient WithSharedGenerationLease(ILlmClient client) =>
        Config is { } config && !string.IsNullOrWhiteSpace(DeviceId)
            ? new SharedGenerationClient(client, new NemoApiClient(Http, config), DeviceId)
            : client;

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
    /// Le fournisseur qui construit les séances : natif et prêt, sinon null (= le site de l'assistant, dernier repli). Depuis le 24/11/2026 c'est le chemin PAR DÉFAUT :
    /// celui que l'élève a choisi s'il est prêt, sinon le premier fournisseur connecté (OpenAI, Claude par clé, puis Gemini en dernier recours), sauf choix « site seulement »
    /// (<see cref="AiPrefs.SiteOnly"/>). Voir <see cref="NativePolicy"/>.
    /// </summary>
    public static ProviderInfo? SessionProviderIfNative() =>
        Config is not null && NativePolicy.Primary(Prefs, IsReady) is { } id ? AiProviders.Find(id) : null;

    /// <summary>Les fournisseurs à essayer, dans l'ordre (vide = le site seulement).</summary>
    public static IReadOnlyList<string> NativeChain(string? prefer = null) =>
        Config is null ? [] : NativePolicy.Chain(prefer is null ? Prefs : Prefs with { SessionProvider = prefer, SiteOnly = false }, IsReady);

    /// <summary>Le choix « Changer de fournisseur » : les fournisseurs prêts d'abord (celui en cours marqué), les comptes à reconnecter grisés, puis les sites.</summary>
    public static IReadOnlyList<ProviderOption> ProviderOptions(string? currentId, bool chatGptSite = true) =>
        ProviderChoices.Build(Prefs, AiProviders.Natives.Select(p => new ProviderState(p.Id, ChoiceFor(p.Id).Model, NotReadyReason(p.Id), Prefs.Ordered(p.Id).Count > 0)).ToList(), currentId, chatGptSite);

    /// <summary>Ce qu'il faut dire à l'élève sur sa configuration (aucune IA connectée, fournisseur choisi déconnecté), ou null.</summary>
    public static NativeAdvice? Advice() => NativePolicy.Advise(Prefs, IsReady);

    /// <summary>Les outils du serveur Nemo par MCP (la même adresse que le connecteur de claude.ai / ChatGPT).</summary>
    public static McpClient CreateNemoMcp(Func<string, bool>? allow = null)
    {
        var config = Config ?? throw new InvalidOperationException("Pas de configuration Nemo.");
        // Les outils du pont (pc_*, publications de Jacob) sont réservés aux SITES de Claude et de ChatGPT : un modèle appelé par l'app a les outils locaux directs.
        return new McpClient(Http, Core.Assistants.ChatGptConnector.McpUrl(config),
            name => !Core.Homework.Bridge.PcBridgeProtocol.IsBridgeMcpTool(name) && (allow?.Invoke(name) ?? true));
    }
}

/// <summary>
/// Une construction de session par un fournisseur natif, lancée en tâche de fond, SANS fenêtre. L'appelant continue d'attendre la publication comme avant
/// (GET /api/exercises/recent) ; <see cref="Failed"/> se déclenche seulement quand TOUS les fournisseurs prêts ont échoué (la boucle, les reprises et les
/// bascules sont dans <see cref="BuildOrchestrator"/>, testée), pour retomber sur le site de l'assistant plutôt que d'attendre pour rien — jamais de PC verrouillé
/// devant un écran d'attente éternel. <see cref="Completed"/> donne le résultat (avec le lien de la séance lu dans la réponse du serveur). <see cref="Feed"/> raconte tout
/// (voir <see cref="GenerationFeed"/>) et <see cref="GenerationStatusHub.Shared"/> dit où ça en est (accueil, barre des tâches).
/// </summary>
internal sealed class NativeBuildRun : IDisposable, IStoppableBuild
{
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IReadOnlyList<BuildAttempt> _attempts = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _duration = Stopwatch.StartNew();
    private readonly TaskCompletionSource<string> _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<BuildOutcome> _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _runId = "";
    private bool _timedOut;
    private bool _background;

    /// <summary>Au-delà, une génération est déclarée en échec (un fournisseur qui ne répond plus ne bloque jamais l'app : le site de l'assistant, ou la reprise, prend le relais).</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);

    private NativeBuildRun()
    {
    }

    public string ProviderLabel { get; private set; } = "";

    /// <summary>L'identifiant du fournisseur qui travaille en ce moment (null = inconnu).</summary>
    public string? ProviderId => _attempts.FirstOrDefault(a => a.Label == ProviderLabel)?.ProviderId;

    /// <summary>Le nom court du fournisseur qui travaille (« OpenAI »), pour l'écran d'attente.</summary>
    public string ShortLabel => ProviderId is { } id ? NativePolicy.Short(id) : ProviderLabel;

    /// <summary>Terminé quand plus rien ne tourne : la boucle a fini (publiée, échouée ou annulée). Un changement de fournisseur l'attend avant de relancer.</summary>
    public Task Stopped => _stopped.Task;

    /// <summary>Une séance publiée depuis <paramref name="since"/> ? Interroge le serveur avec un délai court (null = rien trouvé, ou serveur muet).</summary>
    public static async Task<string?> ProbeAsync(Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> wait, DateTimeOffset since)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { return await wait(since, _ => { }, cts.Token); }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { Log.Warn("Vérification avant changement de fournisseur : " + ex.Message); return null; }
    }

    /// <summary>Le journal complet de la génération (outils, résultats, bascules de compte ou de fournisseur, texte en direct).</summary>
    public GenerationFeed Feed { get; } = new();

    /// <summary>Le journal rendu en texte, à chaque changement (appelé depuis un fil d'arrière-plan).</summary>
    public event Action<string>? PreviewChanged;

    /// <summary>Terminé en échec, avec la raison (jamais en cas d'annulation volontaire).</summary>
    public Task<string> Failed => _failed.Task;

    /// <summary>Le résultat final : séance publiée ou échec classé. Jamais terminé par une exception ; annulé si la construction est abandonnée.</summary>
    public Task<BuildOutcome> Completed => _completed.Task;

    /// <summary>La cause de l'échec, classée (null tant que ça n'a pas échoué).</summary>
    public BuildFailure? Failure { get; private set; }

    /// <summary>L'identifiant de cette génération dans <see cref="GenerationStatusHub"/>.</summary>
    public string RunId => _runId;

    /// <summary>Au plus ~5 mises à jour par seconde vers l'interface : le journal ne change que par action, et le rendu se lit une fois par intervalle.</summary>
    private ChangeCoalescer? _coalescer;

    private void Changed() => (_coalescer ??= new ChangeCoalescer(() => PreviewChanged?.Invoke(Feed.Render()), TimeSpan.FromMilliseconds(200))).Trigger();

    /// <summary>Un jeton annulé quand ce fournisseur échoue OU quand <paramref name="outer"/> l'est : pour interrompre l'attente de la publication.</summary>
    public CancellationTokenSource LinkTo(CancellationToken outer)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _ = _failed.Task.ContinueWith(_ => { try { linked.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
        return linked;
    }

    /// <summary>
    /// <paramref name="poll"/>, ou la publication de CETTE construction dès qu'elle est connue : la séance s'ouvre à la réussite, sans attendre que la
    /// détection par le serveur se stabilise.
    /// </summary>
    public Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> OrPublished(
        Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> poll) => async (since, onStatus, ct) =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var polling = poll(since, onStatus, linked.Token);
        _ = polling.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // jamais d'exception non observée
        await Task.WhenAny(polling, Completed);
        if (Completed.IsCompletedSuccessfully && Completed.Result is { Published: true, Url: { Length: > 0 } url })
        {
            linked.Cancel();
            return url;
        }
        return await polling;
    };

    /// <summary>Ce créneau a déjà dépensé ses appels à l'IA.</summary>
    public static bool BudgetSpent(string? slot) => slot is not null && AiRuntime.Ledger.CallsLeft(slot, DateTimeOffset.Now) < CallBudget.MinToStart;

    /// <summary>Démarre la construction si au moins un fournisseur natif est prêt (sauf « site seulement ») ; sinon null (l'appelant utilise le site, comme avant).</summary>
    /// <param name="prompt">La demande telle qu'écrite pour le site (commande <c>/nemo-prompt-…</c> comprise) : adaptée ici en consigne écrite.</param>
    /// <param name="background">En arrière-plan : le plus petit modèle du fournisseur si l'option « arrière-plan » est cochée (le modèle habituel prend la main s'il échoue).</param>
    /// <param name="slot">Le créneau du planning visé : ajouté à la publication si le modèle l'oublie (jamais deux séances pour un créneau).</param>
    /// <param name="title">Le nom montré à l'élève (« Séance de 18 h 30 »…).</param>
    public static NativeBuildRun? TryStart(string prompt, bool background, bool scan = false, string? slot = null, string? title = null, string? prefer = null)
    {
        var attempts = BuildChain(background, prefer);
        if (attempts.Count == 0) return null;
        if (slot is not null && prefer is not null) AiRuntime.Ledger.ResetCalls(slot); // changement demandé par l'élève
        if (BudgetSpent(slot))
        {
            Log.Warn($"Construction native non relancée : budget d'appels dépensé pour le créneau {slot}.");
            return null;
        }
        var run = new NativeBuildRun { ProviderLabel = attempts[0].Label, _attempts = attempts };
        var written = Core.Assistants.AssistantSite.ChatGpt.Adapt(prompt); // pas de commandes à barre oblique hors du site : la consigne écrite
        Log.Info($"Construction native : {string.Join(" puis ", attempts.Select(a => $"{a.Label} ({a.Choice.Model})"))}{(background ? " (arrière-plan)" : "")}{(slot is null ? "" : $", créneau {slot}")}.");
        // La détection des contrôles est une tâche de fond sans rapport avec « ma séance » : pas de ligne d'état à l'accueil (identifiant vide : le hub l'ignore).
        run._runId = scan ? "" : GenerationStatusHub.Shared.Begin(title ?? "Ta séance", slot, background, attempts[0].Label);
        run._background = background;
        _ = run.RunAsync(attempts, written, scan, slot);
        _ = Task.Delay(MaxDuration, run._cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            run._timedOut = true;
            run.Cancel();
        }, TaskScheduler.Default);
        return run;
    }

    /// <summary>Le fournisseur choisi d'abord, puis les autres déjà connectés : OpenAI, Claude (clé), et Gemini TOUT À LA FIN (dernier recours).</summary>
    private static List<BuildAttempt> BuildChain(bool background, string? prefer = null)
    {
        var attempts = new List<BuildAttempt>();
        foreach (var id in AiRuntime.NativeChain(prefer))
        {
            if (AiProviders.Find(id) is not { } info || AiRuntime.CreateClient(id) is not { } client) continue;
            var choice = AiRuntime.ChoiceFor(id);
            ModelEffort? stronger = null;
            if (background && ModelSettings.Current.BackgroundSmallest)
            {
                var small = Smallest(info, choice);
                if (small != choice) { stronger = choice; choice = small; }
            }
            attempts.Add(new BuildAttempt(id, info.Label, client, choice, stronger));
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
            AiProviders.Nvidia => "nvidia/nemotron-3.5-lightning-30b-a3b",
            _ => current.Model
        };
        return new ModelEffort(cheapest, info.HasEffort("medium") ? "medium" : current.Effort);
    }

    private async Task RunAsync(IReadOnlyList<BuildAttempt> attempts, string prompt, bool scan, string? slot)
    {
        var hub = GenerationStatusHub.Shared;
        var stageDuration = Stopwatch.StartNew();
        var lastStage = GenerationStage.Connecting;
        void OnSwitch(AiAccount account, string why)
        {
            Feed.Note(FeedKind.Switch, $"Compte {account.Provider} indisponible → compte suivant");
            Changed();
        }
        AiRuntime.AccountSwitched += OnSwitch;
        try
        {
            var orchestrator = new BuildOrchestrator(attempts, async ct =>
                {
                    var mcp = AiRuntime.CreateNemoMcp(SessionBuildAgent.AllowsTool);
                    await mcp.ConnectAsync(ct).ConfigureAwait(false);
                    return mcp;
                }, Feed,
                changed: Changed,
                progress: (stage, text, provider) =>
                {
                    if (!scan && stage != lastStage)
                    {
                        Log.Info($"Génération : étape {StageLabel(lastStage)} terminée en {stageDuration.Elapsed.TotalSeconds:0}s.");
                        lastStage = stage;
                        stageDuration.Restart();
                    }
                    ProviderLabel = provider;
                    hub.Update(_runId, stage, text, provider);
                },
                budget: slot is null ? null : new CallBudget(() => AiRuntime.Ledger.TryTakeCall(slot, DateTimeOffset.Now)));
            orchestrator.PublishRefused += why => Log.Warn("Séance refusée par la vérification — " + why);
            var outcome = await orchestrator.RunAsync(prompt, slot, scan, _cts.Token).ConfigureAwait(false);
            if (outcome.Published)
            {
                Log.Info(scan ? "Tâche native terminée." : $"Construction native : séance publiée ({outcome.ProviderLabel}){(outcome.Url is null ? "" : ", " + outcome.Url)}, durée {_duration.Elapsed:mm\\:ss}.");
                if (scan) hub.Dismiss(_runId);
                else
                {
                    hub.Complete(_runId, outcome.Url);
                    if (!_background) ReadySound.PlayIfWanted(); // une préparation d'avance ne se fait pas entendre
                }
                _completed.TrySetResult(outcome);
                return;
            }
            Fail(outcome);
        }
        catch (OperationCanceledException)
        {
            if (_timedOut)
            {
                Fail(new BuildOutcome(false, null, new BuildFailure(BuildFailureKind.TimedOut, $"Aucune séance au bout de {MaxDuration.TotalMinutes:0} min."), ProviderLabel));
            }
            else
            {
                // annulé volontairement : ni échec ni bruit
                hub.Dismiss(_runId);
                _completed.TrySetCanceled();
            }
        }
        catch (Exception ex)
        {
            Fail(new BuildOutcome(false, null, BuildFailure.From(ex), ProviderLabel));
        }
        finally
        {
            AiRuntime.AccountSwitched -= OnSwitch;
            _stopped.TrySetResult();
        }
    }

    private void Fail(BuildOutcome outcome)
    {
        var failure = outcome.Failure ?? new BuildFailure(BuildFailureKind.Unknown, "Le modèle n'a rien publié.");
        Failure = failure;
        Log.Warn($"Construction native en échec ({ProviderLabel}) après {_duration.Elapsed:mm\\:ss} : {failure.Kind} — {failure.Detail}");
        Feed.Note(FeedKind.Fail, failure.UserMessage);
        Changed();
        GenerationStatusHub.Shared.Fail(_runId, failure);
        _completed.TrySetResult(outcome);
        _failed.TrySetResult(failure.Detail.Length > 0 ? failure.Detail : failure.UserMessage);
    }

    private static string StageLabel(GenerationStage stage) => stage switch
    {
        GenerationStage.Connecting => "connexion",
        GenerationStage.Reading => "lecture des cours",
        GenerationStage.Writing => "rédaction",
        GenerationStage.Checking => "vérification",
        GenerationStage.Publishing => "publication",
        _ => stage.ToString()
    };

    public void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>L'élève préfère passer par le site de l'assistant : la construction native s'arrête et l'appelant retombe sur le site (comme après un échec).</summary>
    public void GiveUp()
    {
        Log.Info("Construction native abandonnée par l'élève : passage par le site de l'assistant.");
        _failed.TrySetResult("abandonnée par l'élève");
        GenerationStatusHub.Shared.Dismiss(_runId);
        Cancel();
    }

    public void Dispose()
    {
        Cancel();
        _cts.Dispose();
    }
}
