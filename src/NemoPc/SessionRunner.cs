using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Win32;
using NemoPc.Core.Api;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;
using NemoPc.Locking;

namespace NemoPc;

/// <summary>
/// Le chef d'orchestre : lit le planning du serveur (avec cache disque hors ligne), et à l'heure d'une session
/// prévient puis verrouille le PC sur la page de révision. Toutes les règles de sécurité sont dans
/// <see cref="SessionScheduler"/> et <see cref="LockSession"/> (testées) ; ici, seulement la colle.
/// </summary>
internal sealed class SessionRunner
{
    private const int MaxStartAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(60);

    private readonly AppConfig _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly NemoApiClient _api;
    /// <summary>Client dédié, délai plus long : SEULEMENT pour RefreshReserveExerciseAsync, qui peut retomber sur
    /// une génération IA (voir plus bas) — largement au-delà des 20 s du client partagé, utilisé au plus 1x/jour
    /// donc sans impact sur la réactivité du reste de l'app.</summary>
    private readonly HttpClient _reserveHttp = new() { Timeout = TimeSpan.FromSeconds(90) };
    private readonly NemoApiClient _reserveApi;
    private readonly PlanCache _cache = new(AppPaths.PlanCache);
    private readonly StateStore _state = new(AppPaths.State);
    private readonly TrayController _tray;
    private readonly LockController _lock = new();
    private readonly bool _devEscape;
    private readonly Dictionary<string, int> _attempts = new();
    private readonly Dictionary<string, DateTimeOffset> _nextAttempt = new();
    /// <summary>Sessions actives déjà proposées (notification affichée) en attente d'un clic — évite de spammer
    /// une notification à chaque tick de 15 s tant que ce n'est pas cliqué. Volontairement en mémoire seulement :
    /// au pire, un redémarrage de l'app la re-propose une fois, ce qui est très bien.</summary>
    private readonly HashSet<string> _offered = new();
    /// <summary>Pré-construction en arrière-plan (~5 min avant un créneau, voir StartBackgroundPreWarm) : pour QUELLE
    /// session, et la tâche en cours (ou déjà terminée). En mémoire seulement — un redémarrage repart simplement
    /// sans pré-construction pour cette fois, sans conséquence (BeginSessionAsync retombe sur le chemin normal).</summary>
    private PlanSession? _pendingBuildSession;
    private Task<string?>? _pendingBuild;
    private CancellationTokenSource? _pendingBuildCts;
    /// <summary>Résultat d'une personnalisation (clic sur la notif de pré-construction, précisions ajoutées) :
    /// prioritaire sur la pré-construction silencieuse pour LA session concernée.</summary>
    private readonly Dictionary<string, string> _customizedForSession = new();
    private readonly DispatcherTimer _schedulerTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private Plan? _plan;
    private DateTimeOffset _planObtainedAt;
    private string _lastPlanError = "";
    /// <summary>Plafonds internes (préavis, plafond de verrou, âges de confiance…) — corrigeables sur /planning
    /// (voir RefreshPlanConfigAsync). Repli sur les défauts codés en dur tant qu'aucun fetch n'a réussi.</summary>
    private SchedulerOptions _schedulerOptions = new();
    private TimeSpan _lockMaxDuration = LockSession.MaxDuration;
    private bool _starting;

    public SessionRunner(AppConfig config, TrayController tray, bool devEscape)
    {
        _config = config;
        _tray = tray;
        _devEscape = devEscape;
        _api = new NemoApiClient(_http, config);
        _reserveApi = new NemoApiClient(_reserveHttp, config);
        if (_cache.Load() is { } cached)
        {
            _plan = cached.Plan;
            _planObtainedAt = cached.ObtainedAt;
        }

        _tray.NextSessionText = NextSessionText;
        _tray.StatusText = StatusText;
        _tray.IsLocked = () => _lock.IsLocked;
        _tray.OnRefresh = () => _ = RefreshPlanAsync();
        _tray.OnStartFree = reason => _ = StartFreeSessionAsync(reason);
        _tray.OnOpenPlanning = OpenPlanning;
        _tray.OnConnectClaude = () => _ = ConnectClaudeAsync();
        _tray.OnLastExercise = () => _ = OpenLastExerciseAsync();
    }

    public bool IsLocked => _lock.IsLocked;

    public void Start()
    {
        _schedulerTimer.Tick += (_, _) => _ = TickAsync();
        _refreshTimer.Tick += (_, _) => _ = RefreshPlanAsync();
        _schedulerTimer.Start();
        _refreshTimer.Start();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _ = RefreshPlanAsync();
        ReconcileAfterWake();
        Log.Info($"Démarré ({_config.ServerUrl}), planning en cache : {(_plan is null ? "aucun" : $"obtenu {_planObtainedAt.ToLocalTime():dd/MM HH:mm}")}.");
    }

    public void Stop()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _schedulerTimer.Stop();
        _refreshTimer.Stop();
        _http.Dispose();
        _reserveHttp.Dispose();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) ReconcileAfterWake();
    }

    /// <summary>
    /// Au démarrage de l'app et à chaque réveil du PC : que faire d'une éventuelle session interrompue (mise en
    /// veille/fermeture pendant un verrou) — proposer de la reprendre (même créneau), un vrai choix (heure
    /// neutre), ou l'abandonner silencieusement (un autre créneau est actif / jour différent). Le cas « créneau
    /// jamais démarré faute d'avoir été averti à temps » est géré séparément par <see cref="TickAsync"/>
    /// (<see cref="ActionKind.OfferStart"/>), pas ici.
    /// </summary>
    private void ReconcileAfterWake()
    {
        if (_lock.IsLocked || _state.LoadResumable() is not { } resumable) return;
        switch (SessionScheduler.DecideResume(resumable, _plan, DateTimeOffset.Now, _schedulerOptions))
        {
            case SessionScheduler.ResumeDecision.SameSlot:
                _tray.NotifyActionable("Reprendre ta session de révision ?", "Elle a été interrompue (PC en veille). Clique pour la reprendre.",
                    () => _ = BeginSessionAsync(resumable.Session, resumable.ExerciseUrl));
                break;
            case SessionScheduler.ResumeDecision.Neutral:
                var description = string.IsNullOrEmpty(resumable.Session.Start) ? "Ta session de révision" : $"Ta session de révision ({resumable.Session.Start})";
                var choice = new ResumeChoiceWindow(description);
                choice.ShowDialog();
                if (choice.Choice == ResumeChoice.Resume)
                {
                    var resumed = resumable.Session with { StartsAt = DateTimeOffset.Now, EndsAt = DateTimeOffset.Now.AddMinutes(Math.Max(5, resumable.Session.Minutes)) };
                    _ = BeginSessionAsync(resumed, resumable.ExerciseUrl);
                }
                else if (choice.Choice == ResumeChoice.Fresh)
                {
                    _state.ClearResumable();
                    var fresh = resumable.Session with { Id = "fresh-" + Guid.NewGuid().ToString("N")[..8], StartsAt = DateTimeOffset.Now, EndsAt = DateTimeOffset.Now.AddMinutes(30) };
                    _ = BeginSessionAsync(fresh);
                }
                break;
            case SessionScheduler.ResumeDecision.Stale:
                _state.ClearResumable();
                break;
        }
    }

    public async Task RefreshPlanAsync()
    {
        try
        {
            var plan = await _api.GetPlanAsync(3);
            _plan = plan;
            _planObtainedAt = DateTimeOffset.Now;
            _lastPlanError = "";
            _cache.Save(plan, _planObtainedAt);
            Log.Info($"Planning reçu : fiable={plan.Reliable}, {plan.AllSessions.Count()} session(s) sur 3 jours.");
        }
        catch (NemoApiException ex)
        {
            _lastPlanError = ex.Message;
            Log.Warn("Planning non rafraîchi : " + ex.Message);
        }
        await RefreshReserveExerciseAsync();
        await RefreshPlanConfigAsync();
    }

    /// <summary>
    /// Les plafonds internes (partie E2 du plan robustesse) sont corrigeables sur /planning au lieu d'être figés
    /// dans le code : lus ici à chaque rafraîchissement de planning, avec repli silencieux sur les défauts codés
    /// en dur si le serveur ne répond pas (jamais de comportement dégradé faute d'un fetch).
    /// </summary>
    private async Task RefreshPlanConfigAsync()
    {
        try
        {
            var config = await _api.GetPlanConfigAsync();
            var s = config.Settings;
            _schedulerOptions = new SchedulerOptions
            {
                WarnLead = TimeSpan.FromMinutes(s.WarnLeadMinutes),
                MinRemainingToStart = TimeSpan.FromMinutes(s.MinRemainingToStartMinutes),
                MaxPlanAge = TimeSpan.FromHours(s.PlanTrustMaxAgeHours)
            };
            _lockMaxDuration = TimeSpan.FromMinutes(s.LockMaxDurationMinutes);
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Réglages du planning non rafraîchis, plafonds par défaut conservés : " + ex.Message);
        }
    }

    private static readonly TimeSpan ReserveRefreshInterval = TimeSpan.FromDays(1);

    /// <summary>
    /// Filet de secours hors ligne (partie D) : rafraîchit, au plus 1x/jour, un exercice du chemin FROID (cartes
    /// dues, sans IA — <see cref="NemoApiClient.StartSessionAsync"/>, rapide et fiable) et le pré-visite dans une
    /// fenêtre WebView2 hors écran pour que le service worker de nemo-https le mette en cache. Contrairement à la
    /// pré-construction Claude (voir <see cref="StartBackgroundPreWarm"/>), découplé de toute session précise :
    /// sert uniquement si une construction Claude échoue totalement (voir <see cref="LockController"/>).
    /// </summary>
    private async Task RefreshReserveExerciseAsync()
    {
        var existing = _state.LoadReserveExercise();
        if (existing is not null && DateTimeOffset.Now - existing.CachedAt < ReserveRefreshInterval) return;

        string url;
        try
        {
            // SANS noAi : contrairement à un essai précédent, on ACCEPTE ici le repli IA si rien n'est dû — sinon
            // la réserve ne se constitue JAMAIS pour un compte qui n'a quasiment pas de cartes en retard (constaté
            // en pratique : aucune réserve en plusieurs jours, le filet de secours était donc vide pile quand le
            // réseau a manqué). Le coût reste borné : au plus 1 génération IA par jour grâce au throttle ci-dessus,
            // largement acceptable pour un vrai filet de secours plutôt qu'un qui ne se déclenche jamais.
            var started = await _reserveApi.StartSessionAsync(20);
            if (started.Kind == "none" || string.IsNullOrEmpty(started.ExerciseUrl)) return;
            url = started.ExerciseUrl;
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Réserve hors ligne non rafraîchie : " + ex.Message);
            return;
        }

        var window = new LockWindow(locked: false, "Nemo — mise en cache")
        {
            AllowClose = true,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false
        };
        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée (même hors écran)
            await window.InitializeAsync(new Uri(url).Host);
            var loaded = new TaskCompletionSource();
            window.PageLoaded += () => loaded.TrySetResult();
            window.Navigate(url);
            await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            _state.SaveReserveExercise(new ReserveExercise(url, DateTimeOffset.Now));
            Log.Info("Réserve hors ligne rafraîchie.");
        }
        catch (Exception ex)
        {
            Log.Warn("Mise en cache de la réserve hors ligne impossible : " + ex.Message);
        }
        finally
        {
            window.AllowClose = true;
            window.Close();
        }
    }

    private async Task TickAsync()
    {
        if (_lock.IsLocked || _starting) return;
        var now = DateTimeOffset.Now;
        var action = SessionScheduler.Decide(_plan, _planObtainedAt, now, _state.Handled, _state.Warned, _schedulerOptions);
        switch (action.Kind)
        {
            case ActionKind.Warn:
                _state.MarkWarned(action.Session!.Id, now);
                StartBackgroundPreWarm(action.Session);
                _tray.NotifyActionable("Ta session de révision se prépare",
                    $"En arrière-plan, jusqu'à {action.Session.StartsAt.ToLocalTime():HH:mm}. Clique pour ajouter des précisions avant qu'elle démarre.",
                    () => _ = CustomizeUpcomingSessionAsync(action.Session));
                break;
            case ActionKind.Start:
                if (_nextAttempt.TryGetValue(action.Session!.Id, out var retryAt) && now < retryAt) return;
                await BeginSessionAsync(action.Session);
                break;
            case ActionKind.OfferStart:
                // Jamais averti (le PC dormait pendant le préavis) : pas de verrou surprise, juste une notification
                // cliquable — une seule fois tant qu'elle n'est pas cliquée. Pas de pré-construction possible ici
                // (on le découvre a posteriori), donc pas de repli sur du prêt : le clic construit normalement.
                if (_offered.Add(action.Session!.Id))
                {
                    var offered = action.Session;
                    _tray.NotifyActionable("Reprendre ta session de révision ?",
                        $"Le créneau a commencé sans que tu sois prévenu à temps. Clique pour verrouiller jusqu'à {offered.EndsAt.ToLocalTime():HH:mm}.",
                        () => { _offered.Remove(offered.Id); _ = BeginSessionAsync(offered); });
                }
                break;
        }
    }

    private async Task BeginSessionAsync(PlanSession session, string? resumeExerciseUrl = null)
    {
        _starting = true;
        try
        {
            // Priorité : reprise explicite (paramètre) > personnalisation (notif de pré-construction cliquée,
            // précisions ajoutées) > pré-construction silencieuse (prête ou encore en cours) > rien (construction
            // normale, verrou direct sur claude.ai — créneau jamais annoncé à temps, voir OfferStart).
            Func<Task<string?>>? pendingBuild = null;
            if (resumeExerciseUrl is null && _customizedForSession.Remove(session.Id, out var customUrl))
            {
                resumeExerciseUrl = customUrl;
            }
            else if (resumeExerciseUrl is null && _pendingBuildSession?.Id == session.Id && _pendingBuild is { } bg)
            {
                if (bg.IsCompletedSuccessfully && bg.Result is { } readyUrl) resumeExerciseUrl = readyUrl;
                else pendingBuild = () => bg;
            }
            _pendingBuildSession = null;
            _pendingBuild = null;

            var reserve = _state.LoadReserveExercise();
            var reserveUrl = reserve is not null && DateTimeOffset.Now - reserve.CachedAt < ReserveMaxAge ? reserve.ExerciseUrl : null;

            var lockSession = new LockSession(session, DateTimeOffset.Now, _lockMaxDuration);
            _tray.Notify("Session de révision", $"Le PC est verrouillé jusqu'à {lockSession.EndsAt.ToLocalTime():HH:mm}, ou dès que tu as fini.");
            var end = await _lock.RunAsync(lockSession, WaitForBuiltExerciseAsync, url => OnExerciseReady(session, url), _devEscape,
                resumeExerciseUrl, pendingBuild, $"{_config.ServerUrl}/static/clawd/waiting", reserveUrl);

            _state.MarkHandled(session.Id, DateTimeOffset.Now);
            _state.ClearResumable();
            _tray.Notify(
                end == LockEnd.Completed ? "Session terminée" : "PC déverrouillé",
                end switch
                {
                    LockEnd.Completed => "Bravo ! Prochaine session : " + NextSessionText().Replace("Prochaine session : ", ""),
                    LockEnd.Failed => "La page de révision était inaccessible.",
                    _ => "Fin du créneau."
                });
            // Session menée jusqu'au bout : on ouvre Claude (comme l'app Android, qui y ramène après un résultat) — c'est
            // là que Claude reçoit le résultat et débriefe. Jamais quand le créneau s'est simplement terminé ou que la page
            // était inaccessible : l'élève n'a alors rien à y retrouver.
            if (end == LockEnd.Completed) _ = OpenClaudeAfterSessionAsync(_lock.ClaudeConversationUrl);
            _ = RefreshPlanAsync();
        }
        catch (Exception ex)
        {
            var attempts = _attempts.GetValueOrDefault(session.Id) + 1;
            _attempts[session.Id] = attempts;
            _nextAttempt[session.Id] = DateTimeOffset.Now + RetryDelay;
            Log.Error($"Session {session.Id} : démarrage impossible (essai {attempts}/{MaxStartAttempts})", ex);
            if (attempts >= MaxStartAttempts)
            {
                _state.MarkHandled(session.Id, DateTimeOffset.Now);
                _tray.Notify("Session de révision annulée", "Impossible de préparer la session (serveur en panne). Le PC n'est pas verrouillé.");
            }
        }
        finally
        {
            _starting = false;
        }
    }

    /// <summary>Borne absolue d'une construction en arrière-plan (silencieuse) : sans ça, une conversation Claude
    /// qui ne répond jamais laisserait une tâche tourner indéfiniment en mémoire.</summary>
    private static readonly TimeSpan BackgroundBuildTimeout = TimeSpan.FromMinutes(20);

    /// <summary>Une réserve hors ligne plus vieille que ça n'est plus utilisée (cartes probablement plus dues
    /// telles quelles) : mieux vaut alors abandonner le verrou que montrer un contenu trop périmé.</summary>
    private static readonly TimeSpan ReserveMaxAge = TimeSpan.FromDays(7);

    /// <summary>
    /// Lance la construction de <paramref name="session"/> EN ARRIÈRE-PLAN, sans verrou ni fenêtre visible (voir
    /// <see cref="BackgroundBuilder"/>) : à l'heure du créneau, <see cref="BeginSessionAsync"/> la retrouve déjà
    /// prête la plupart du temps. Si une réserve du jour existe (construite en trop pour une autre session,
    /// voir <see cref="CustomizeUpcomingSessionAsync"/>), la consomme directement au lieu d'en refaire une.
    /// </summary>
    private void StartBackgroundPreWarm(PlanSession session)
    {
        if (_pendingBuildSession?.Id == session.Id) return; // déjà lancée pour cette session
        _pendingBuildCts?.Cancel();

        if (_state.LoadSpareExercise() is { } spare && spare.SavedAt.ToLocalTime().Date == DateTimeOffset.Now.ToLocalTime().Date)
        {
            _state.ClearSpareExercise();
            _pendingBuildSession = session;
            _pendingBuildCts = null;
            _pendingBuild = Task.FromResult<string?>(spare.ExerciseUrl);
            Log.Info($"Session {session.Id} : réserve du jour réutilisée au lieu d'une nouvelle construction.");
            return;
        }

        var cts = new CancellationTokenSource(BackgroundBuildTimeout);
        _pendingBuildCts = cts;
        _pendingBuildSession = session;
        _pendingBuild = new BackgroundBuilder().BuildAsync(BuildReason.Scheduled, session.Minutes, session.EndsAt, WaitForBuiltExerciseAsync, cts.Token);
    }

    /// <summary>
    /// Notification de pré-construction cliquée : ouvre Claude au premier plan (fenêtre ordinaire, pas de verrou)
    /// pour ajouter des précisions avant l'heure. La construction silencieuse déjà lancée pour CETTE session n'est
    /// PAS annulée : une fois finie, elle est gardée de côté comme réserve pour une AUTRE session du même jour
    /// (voir <see cref="StartBackgroundPreWarm"/>) plutôt que jetée.
    /// </summary>
    private async Task CustomizeUpcomingSessionAsync(PlanSession session)
    {
        if (_pendingBuildSession?.Id == session.Id && _pendingBuild is { } divergedBuild)
        {
            _pendingBuildSession = null;
            _pendingBuild = null;
            _ = divergedBuild.ContinueWith(t =>
            {
                if (t.Result is { } url) _state.SaveSpareExercise(new SpareExercise(url, DateTimeOffset.Now));
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.FromCurrentSynchronizationContext());
        }

        var window = new LockWindow(locked: false, "Nemo — session de révision") { AllowClose = true };
        var cts = new CancellationTokenSource();
        window.Closed += (_, _) => cts.Cancel();
        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync("claude.ai");
            window.Navigate("https://claude.ai/new");
            var prompt = ClaudeBuildPrompt.BuildPromptText(BuildReason.Scheduled, session.Minutes, session.EndsAt);
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(prompt));

            var url = await WaitForBuiltExerciseAsync(DateTimeOffset.Now, _ => { }, cts.Token);
            if (url is null) return;
            _customizedForSession[session.Id] = url;
            window.SetAllowedHost(new Uri(url).Host);
            window.Navigate(url);
            _tray.Notify("Nemo", "Session personnalisée prête — elle se lancera à l'heure prévue.");
        }
        catch (Exception ex)
        {
            Log.Error("Personnalisation de la session impossible", ex);
            _tray.Notify("Nemo", "Impossible de personnaliser la session : " + ex.Message);
        }
    }

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    /// <summary>Le temps mort à observer après la DERNIÈRE nouvelle publication vue avant de considérer que
    /// Claude a fini — pas le premier exercice trouvé directement : malgré la consigne (voir
    /// <see cref="ClaudeBuildPrompt"/>), Claude publie parfois plusieurs exercices coup sur coup (un par
    /// matière) au lieu d'un seul ; prendre le tout premier revient alors à montrer la mauvaise matière et
    /// perdre les suivantes. Reprend l'idée « attendre que Claude ait fini, prendre le dernier lien ».</summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(10);

    /// <summary>Poll le serveur jusqu'à ce qu'un exercice publié depuis <paramref name="since"/> se stabilise
    /// (Claude, via le MCP nemo, a fini de construire la session) — ou que le verrou se termine.
    /// <paramref name="onStatus"/> est appelé à chaque tentative : message d'erreur si le serveur ne répond pas,
    /// null dès qu'une tentative réussit (même sans rien trouver encore) — pour un indicateur visible (item 8)
    /// plutôt qu'un simple <see cref="Log.Warn"/>.</summary>
    private async Task<string?> WaitForBuiltExerciseAsync(DateTimeOffset since, Action<string?> onStatus, CancellationToken ct)
    {
        RecentExercise? latest = null;
        var quietUntil = DateTimeOffset.MaxValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var recent = await _api.GetRecentExercisesAsync(since, ct);
                onStatus(null);
                if (recent.Count > 0 && (latest is null || recent[0].CreatedAt > latest.CreatedAt))
                {
                    latest = recent[0]; // le plus recent depuis `since` (voir recentExercisesSince, trie desc)
                    quietUntil = DateTimeOffset.Now + SettleDelay; // repousse a chaque nouvelle publication vue
                }
            }
            catch (NemoApiException ex)
            {
                Log.Warn("Vérification de la session en construction impossible (nouvel essai) : " + ex.Message);
                onStatus(ex.Message);
            }
            if (latest is not null && DateTimeOffset.Now >= quietUntil) return latest.ExerciseUrl;
            try
            {
                await Task.Delay(PollInterval, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        return latest?.ExerciseUrl; // annule (fin de creneau/fermeture) : au moins remonter ce qu'on a deja trouve
    }

    /// <summary>Mémorise le dernier exercice affiché (construit ou repris), pour pouvoir reprendre dessus après
    /// une mise en veille/fermeture.</summary>
    private void OnExerciseReady(PlanSession session, string exerciseUrl) => _state.SaveResumable(new ResumableSession(session, exerciseUrl, DateTimeOffset.Now));

    /// <summary>
    /// « Réviser maintenant » : Claude construit une session (comme pour un créneau programmé, voir
    /// <see cref="ClaudeBuildPrompt"/>), mais dans une fenêtre ordinaire, sans aucun verrou — fermable à tout
    /// moment. <paramref name="reason"/> choisit le prompt (session complète / revoir aujourd'hui / approfondir).
    /// Si une session libre récente (&lt; 2 h) a été interrompue (fenêtre fermée par erreur, crash), propose de la
    /// reprendre plutôt que de repartir de zéro.
    /// </summary>
    public async Task StartFreeSessionAsync(BuildReason reason)
    {
        if (_state.LoadFreeResumable() is { } resumable && DateTimeOffset.Now - resumable.SavedAt < TimeSpan.FromHours(2))
        {
            var choice = new ResumeChoiceWindow("Ta session de révision libre en cours", freshLabel: "Nouvelle session");
            choice.ShowDialog();
            if (choice.Choice == ResumeChoice.None) return;
            if (choice.Choice == ResumeChoice.Resume)
            {
                await RunFreeWindowAsync(resumable.Reason, resumable.ExerciseUrl);
                return;
            }
            _state.ClearFreeResumable();
        }
        await RunFreeWindowAsync(reason, resumeUrl: null);
    }

    private async Task RunFreeWindowAsync(BuildReason reason, string? resumeUrl)
    {
        var window = new LockWindow(locked: false, "Nemo — révision") { AllowClose = true };
        var cts = new CancellationTokenSource();
        var hasExercise = resumeUrl is not null;
        var onRestart = () => { }; // réassigné selon la phase (item 3) : relancer la construction, ou Réitérer/Nouvelle série

        window.Closing += (_, e) =>
        {
            if (hasExercise) return; // l'exercice affiché est déjà mémorisé (resumable) : fermer est sans risque
            if (System.Windows.MessageBox.Show(window,
                    "La construction avec Claude est encore en cours : fermer maintenant l'abandonne (tu pourras reprendre au prochain « Réviser maintenant »).",
                    "Fermer Nemo ?", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
                e.Cancel = true;
        };
        window.Closed += (_, _) => cts.Cancel();

        async Task EnterBuildAsync(BuildReason r)
        {
            hasExercise = false;
            onRestart = () => _ = EnterBuildAsync(r); // "ça n'avance pas, relancer" pendant CETTE construction
            window.SetAllowedHost("claude.ai");
            window.ShowNotice("Ouverture de Claude pour préparer ta session…", "Relancer", false);
            window.Navigate("https://claude.ai/new");

            const int minutes = 30;
            var prompt = ClaudeBuildPrompt.BuildPromptText(r, minutes, DateTimeOffset.Now.AddMinutes(minutes));
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(prompt));

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(10));
            using var progress = new BuildProgressNotice(text => window.ShowNotice(text, "Relancer", false));
            string? url;
            try
            {
                url = await WaitForBuiltExerciseAsync(DateTimeOffset.Now, progress.ReportStatus, timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                if (cts.IsCancellationRequested) return; // fenêtre fermée : rien à faire
                window.ShowNotice("Claude met du temps à répondre (10 min passées) — réessaie plus tard.", "Relancer", false);
                return;
            }
            if (cts.IsCancellationRequested || url is null) return;

            // Arrete le minuteur AVANT d'effacer le bandeau (pas apres, via le `using` en fin de methode) —
            // meme course que LockController.EnterBuildPhaseAsync, ici a fenetre bien plus etroite (pas
            // d'await long juste apres) mais du meme ressort : une derniere estampille du minuteur ne doit
            // jamais pouvoir reecrire le bandeau une fois l'exercice pret.
            progress.Dispose();
            window.ShowNotice("", null, false);
            hasExercise = true;
            _state.SaveFreeResumable(new FreeResumable(r, url, DateTimeOffset.Now));
            window.SetAllowedHost(new Uri(url).Host);
            window.Navigate(url);
        }

        window.ResultPosted += completed =>
        {
            var restartReason = completed == false ? BuildReason.EarlyStopRestart : BuildReason.CompletionRestart;
            onRestart = () => _ = EnterBuildAsync(restartReason);
            window.ShowNotice(
                completed == false ? "Série arrêtée — Réitérer, ou terminer ?" : "Terminé — bravo ! Réitérer, ou terminer ?",
                "Réitérer", offerFinish: true);
        };
        window.RestartRequested += () => onRestart();
        window.FinishRequested += () => { _state.ClearFreeResumable(); window.Close(); };

        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync(resumeUrl is not null ? new Uri(resumeUrl).Host : "claude.ai");
            if (resumeUrl is not null)
            {
                _state.SaveFreeResumable(new FreeResumable(reason, resumeUrl, DateTimeOffset.Now));
                window.Navigate(resumeUrl);
            }
            else
            {
                await EnterBuildAsync(reason);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Session libre impossible", ex);
            _tray.Notify("Nemo", "Impossible de préparer une session : " + ex.Message);
        }
    }

    /// <summary>
    /// « Dernier exercice » (menu tray) : rouvre directement le dernier exercice affiché — verrouillé (programmé) ou
    /// libre, le plus récent des deux — dans une fenêtre ordinaire, sans verrou (ouvert à la main, pas question de
    /// reverrouiller le PC pour ça). Utile si la fenêtre s'est fermée par erreur après publication, avant d'avoir fini.
    /// </summary>
    private async Task OpenLastExerciseAsync()
    {
        var locked = _state.LoadResumable();
        var free = _state.LoadFreeResumable();
        var url = (locked, free) switch
        {
            (null, null) => null,
            (not null, null) => locked.ExerciseUrl,
            (null, not null) => free.ExerciseUrl,
            _ => locked.SavedAt >= free.SavedAt ? locked.ExerciseUrl : free.ExerciseUrl
        };
        if (url is null)
        {
            _tray.Notify("Nemo", "Aucun exercice récent à reprendre.");
            return;
        }
        try
        {
            var window = new LockWindow(locked: false, "Nemo — révision") { AllowClose = true };
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync(new Uri(url).Host);
            window.Navigate(url);
        }
        catch (Exception ex)
        {
            Log.Error("Ouverture du dernier exercice impossible", ex);
            _tray.Notify("Nemo", "Impossible d'ouvrir le dernier exercice : " + ex.Message);
        }
    }

    /// <summary>
    /// Connexion à claude.ai UNE SEULE FOIS, hors verrou : un login (souvent SSO Google/Microsoft) redirige vers un
    /// domaine tiers que le filtre d'hôte du verrou bloquerait sinon. Même profil WebView2 persistant que le
    /// verrou : une fois connecté ici, les phases de construction suivantes (dans le verrou) restent déjà
    /// authentifiées.
    /// </summary>
    private async Task ConnectClaudeAsync()
    {
        try
        {
            var window = new LockWindow(locked: false, "Nemo — connexion à Claude") { RestrictNavigation = false, AllowClose = true };
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync("claude.ai");
            window.Navigate("https://claude.ai");
        }
        catch (Exception ex)
        {
            Log.Error("Ouverture de la connexion Claude impossible", ex);
        }
    }

    /// <summary>
    /// Fin de session (l'élève est allé jusqu'au bout) : ouvre Claude. La conversation qui a construit la session si on la
    /// connaît (Claude y reçoit le résultat et débriefe : erreurs, explications), sinon une nouvelle conversation. Fenêtre
    /// ordinaire — même profil WebView2 que le verrou, donc déjà connectée à claude.ai (voir
    /// <see cref="ConnectClaudeAsync"/>) — jamais de verrou.
    /// </summary>
    private async Task OpenClaudeAfterSessionAsync(string? conversationUrl)
    {
        try
        {
            var url = conversationUrl ?? "https://claude.ai/new";
            var window = new LockWindow(locked: false, "Nemo — Claude") { RestrictNavigation = false, AllowClose = true };
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            window.Activate();
            NativeMethods.ForceForeground(window.Handle);
            await window.InitializeAsync("claude.ai");
            window.Navigate(url);
            Log.Info(conversationUrl is null
                ? "Session terminée : Claude ouvert (nouvelle conversation)."
                : "Session terminée : conversation Claude rouverte.");
        }
        catch (Exception ex)
        {
            Log.Error("Ouverture de Claude après la session impossible", ex);
            _tray.Notify("Nemo", "Impossible d'ouvrir Claude : " + ex.Message);
        }
    }

    private void OpenPlanning()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"{_config.ServerUrl}/planning?key={Uri.EscapeDataString(_config.Token)}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Ouverture du planning impossible", ex);
        }
    }

    private string NextSessionText()
    {
        var next = SessionScheduler.Next(_plan, DateTimeOffset.Now, _state.Handled);
        return next is null
            ? "Aucune session prévue"
            : $"Prochaine session : {next.StartsAt.ToLocalTime():ddd dd/MM HH:mm} ({next.Minutes} min)";
    }

    private string StatusText()
    {
        if (_lock.IsLocked) return "Verrouillé — session en cours";
        if (_plan is null) return _lastPlanError.Length > 0 ? "Hors ligne : " + _lastPlanError : "Planning en cours de chargement…";
        if (!_plan.Reliable) return "⚠ Planning non fiable : pas de verrou";
        return _lastPlanError.Length > 0 ? "Hors ligne (planning en cache)" : "Connecté";
    }
}
