using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Win32;
using NemoPc.Core.Ai;
using NemoPc.Core.Assistants;
using NemoPc.Core.Focus;
using NemoPc.Core.Api;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using NemoPc.Core.Remote;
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
    /// <summary>Les générations lancées par l'app (pré-construction d'un créneau…) : si l'app se ferme en cours, le démarrage suivant les reprend (voir <see cref="ResumeInterruptedGenerations"/>).</summary>
    private readonly GenerationLedgerStore _ledger = AiRuntime.Ledger;
    private readonly TrayController _tray;
    private readonly LockController _lock = new();
    private readonly bool _devEscape;
    /// <summary>Sessions actives déjà proposées (notification affichée) en attente d'un clic — évite de spammer
    /// une notification à chaque tick de 15 s tant que ce n'est pas cliqué. Volontairement en mémoire seulement :
    /// au pire, un redémarrage de l'app la re-propose une fois, ce qui est très bien.</summary>
    private readonly HashSet<string> _offered = new();
    /// <summary>Sessions du planning qui ne démarrent JAMAIS toutes seules : actives pendant que le planificateur ne
    /// pouvait pas verrouiller (pause, verrouillage désactivé), ou recouvertes par une session à la demande. Si le
    /// verrouillage redevient possible en plein créneau, elles sont seulement proposées (voir TickAsync). En mémoire
    /// seulement, comme <see cref="_offered"/>.</summary>
    private readonly HashSet<string> _noAutoStart = new();
    /// <summary>Pré-construction en arrière-plan (~5 min avant un créneau, voir StartBackgroundPreWarm) : pour QUELLE
    /// session, et la tâche en cours (ou déjà terminée). En mémoire seulement — un redémarrage repart simplement
    /// sans pré-construction pour cette fois, sans conséquence (BeginSessionAsync retombe sur le chemin normal).</summary>
    private PlanSession? _pendingBuildSession;
    private Task<string?>? _pendingBuild;
    private CancellationTokenSource? _pendingBuildCts;

    /// <summary>Un créneau (ou une demande « Commencer ») dont la séance n'est pas encore prête : PC libre (voir <see cref="LockGate"/>).</summary>
    private sealed class Waiting(PlanSession session, string? subject, bool manual)
    {
        public PlanSession Session { get; } = session;
        public string? Subject { get; } = subject;
        public bool Manual { get; } = manual;
        public string? Url { get; set; }
        public DateTimeOffset? NoticeAt { get; set; }
    }

    private sealed class PreviewSubscription(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }

    private Waiting? _waiting;
    /// <summary>La dernière raison connue pour laquelle la séance d'un créneau n'est pas là (journal).</summary>
    private readonly Dictionary<string, string> _causes = new();
    /// <summary>Résultat d'une personnalisation (clic sur la notif de pré-construction, précisions ajoutées) :
    /// prioritaire sur la pré-construction silencieuse pour LA session concernée.</summary>
    private readonly Dictionary<string, string> _customizedForSession = new();
    /// <summary>Le créneau dont la fenêtre de précisions est ouverte : sa préparation de fond attend.</summary>
    private string? _customizing;
    private readonly DispatcherTimer _schedulerTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    /// <summary>Relecture de sécurité du planning (15 min) : un changement fait sur le site arrive plus tôt, par la révision du sync
    /// (voir <see cref="ConfigRevisions"/>).</summary>
    private readonly DispatcherTimer _refreshTimer = new() { Interval = ConfigRevisions.PlanRefresh };
    private readonly ConfigRevisions _revisions = new();
    /// <summary>Une relecture déclenchée par la révision est en cours : pas une seconde par-dessus.</summary>
    private bool _revisionRefreshing;
    /// <summary>Le mode concentration a changé sur le site (révision du sync) : branché par l'application sur <c>FocusRunner.RefreshSoon</c>.</summary>
    public event Action? FocusConfigChanged;
    /// <summary>« Sync » avec le serveur : témoin de présence, réglages du verrouillage à jour et demandes
    /// « Commencer sur le PC » (voir <see cref="PcSyncAsync"/>). Le PC ne peut pas être joint directement : il interroge.</summary>
    private readonly DispatcherTimer _syncTimer = new() { Interval = SyncSchedule.Fast };
    private static readonly string AppVersion = typeof(SessionRunner).Assembly.GetName().Version?.ToString(3) ?? "?";
    private bool _syncing;
    /// <summary>Suivi du travail de génération du serveur (contrat §3) : sans la route côté serveur, rien ne change (voir <see cref="GenerationJobTracker"/>).</summary>
    private GenerationJobTracker? _jobs;
    private DateTimeOffset _jobsNextPoll = DateTimeOffset.MinValue;
    private bool _jobsPolling;
    /// <summary>État des cours et des devoirs (GET /api/me/sources) : relu toutes les 10 minutes au plus ; null = rien à dire.</summary>
    private SourcesInfo? _sources;
    private DateTimeOffset _sourcesNextRead = DateTimeOffset.MinValue;
    private bool _sourcesReading;
    /// <summary>La ligne d'état des données pour l'accueil (« Devoirs lus il y a 2 h », « Reconnecte EcoleDirecte »), ou null quand tout va bien.</summary>
    public string? DataStateLine() => SourcesLine.For(_sources, DateTimeOffset.Now, EcoleDirecte.EdRuntime.Service?.View().HasAccount == true);
    /// <summary>Une panne de sync est déjà journalisée : pas une ligne toutes les 10 s, une seule par panne.</summary>
    private bool _syncFailing;
    /// <summary>Quand le dernier sync réussi a fixé LockEnabled/PausedUntil (voir RefreshPlanConfigAsync).</summary>
    private DateTimeOffset? _lockPrefsSyncedAt;
    /// <summary>Fenêtres de session libre ouvertes (état « free » du sync, et motif de refus « busy »).</summary>
    private int _freeWindows;
    /// <summary>Fenêtres de choix « reprendre ? » ouvertes (un démarrage se prépare : état « starting »).</summary>
    private int _choosing;
    /// <summary>Le <see cref="LockSession"/> du verrou COURANT, si c'en est un partageable avec d'autres PC (une
    /// vraie <see cref="PlanSession"/> du planning — pas une session à la demande, voir BeginSessionAsync). Permet
    /// à <see cref="PcSyncAsync"/> de le libérer depuis l'extérieur quand un AUTRE PC annonce la fin (voir
    /// <see cref="LockSession.ReleaseFromElsewhere"/>, idempotent : sans effet si déjà terminé localement).</summary>
    private LockSession? _activeSharedLockSession;
    /// <summary>Dernière vérification « faite sur un autre appareil ? » du créneau verrouillé (voir PcSyncAsync).</summary>
    private DateTimeOffset _slotDoneCheckedAt = DateTimeOffset.MinValue;
    private Plan? _plan;
    private DateTimeOffset _planObtainedAt;
    private string _lastPlanError = "";
    private string? _lastUnreliableNote;
    /// <summary>Plafonds internes (préavis, plafond de verrou, âges de confiance…) — corrigeables sur /planning
    /// (voir RefreshPlanConfigAsync). Repli sur les défauts codés en dur tant qu'aucun fetch n'a réussi.</summary>
    private SchedulerOptions _schedulerOptions = new();
    private TimeSpan _lockMaxDuration = LockSession.MaxDuration;
    private bool _starting;
    /// <summary>Un démarrage planifié est EN COURS de préparation (annonce, créneau, bail : plusieurs attentes réseau) : posé dès
    /// l'entrée, avant tout await, pour que le tour suivant du planificateur (15 s) n'en lance pas un second (critique tour 2, M1).</summary>
    private bool _launching;
    /// <summary>Écart avec l'heure du serveur (sync) : on planifie et on verrouille à l'heure du serveur quand le PC dérive de plus de
    /// 2 min (heure de Windows reculée = plus aucun verrou de la journée, avant ; critique tour 2, M3).</summary>
    private TimeSpan _serverOffset = TimeSpan.Zero;
    /// <summary>L'horloge (monotone) du verrou en cours, pour les décisions prises depuis le sync.</summary>
    private LockClock? _activeLockClock;
    private DateTimeOffset ServerNow() => DateTimeOffset.Now + _serverOffset;
    private DateTimeOffset LockNow() => _activeLockClock?.Now ?? ServerNow();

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
        _schedulerOptions = _schedulerOptions with { LocalLockOptIn = _state.SessionLockOptIn };
        // Dernière pause / interrupteur connus : un PC relancé hors ligne pendant une pause ne doit pas reprendre le
        // verrouillage normal en attendant le premier sync.
        if (_state.LoadLockPrefs() is { } prefs)
            _schedulerOptions = _schedulerOptions with { LockEnabled = prefs.LockEnabled, PausedUntil = prefs.PausedUntil };

        _tray.NextSessionText = NextSessionText;
        _tray.StatusText = StatusText;
        _tray.GenerationStatusText = GenerationStatusText;
        _tray.IsLocked = () => _lock.IsLocked;
        _tray.OnRefresh = () => _ = RefreshPlanAsync();
        _tray.OnStartFree = reason => _ = StartFreeSessionAsync(reason);
        _tray.OnOpenPlanning = OpenPlanning;
        _tray.OnOpenSite = OpenSitePage;
        _tray.OnConnectClaude = () => _ = ConnectClaudeAsync();
        _tray.OnOpenAssistant = () => _ = OpenAssistantAsync();
        _tray.OnAddToChatGpt = () => _ = AddNemoToChatGptAsync();
        _tray.OnLastExercise = () => _ = OpenLastExerciseAsync();
        // Prompts : commandes courtes /nemo-prompt-… par defaut, ancien texte complet en repli (menu du tray).
        ClaudeBuildPrompt.LongPrompts = _state.LongPrompts;
        ModelSettings.Load(_state.ModelPrefs);
        ModelSettings.Persist = prefs => _state.SetModelPrefs(prefs);
        AiRuntime.Config = config;
        AiRuntime.DeviceId = _state.DeviceId;
        AiRuntime.Load(_state.AiPrefs);
        AiRuntime.Persist = prefs => _state.SetAiPrefs(prefs);
        _tray.LongPromptsState = () => ClaudeBuildPrompt.LongPrompts;
        _tray.OnLongPrompts = value =>
        {
            ClaudeBuildPrompt.LongPrompts = value;
            _state.SetLongPrompts(value);
        };
    }

    public bool IsLocked => _lock.IsLocked;
    /// <summary>L'interrupteur « Bloquer le PC pendant mes séances » : la valeur du serveur, retenue ici pour un démarrage hors ligne.</summary>
    public bool SessionLockOptIn => _state.SessionLockOptIn;

    /// <summary>
    /// Allume ou éteint le blocage : on l'écrit sur le SERVEUR (une seule source, la même que sur le site) puis on le suit ici. Hors ligne ou refusé
    /// (séance bloquée en cours) : rien ne change, et la raison est rendue pour être dite.
    /// </summary>
    public async Task<(bool Ok, string? Error)> SetSessionLockAsync(bool value)
    {
        try
        {
            var settings = (await _api.SetLockEnabledAsync(value)).Settings;
            _lockPrefsSyncedAt = DateTimeOffset.Now;
            ApplyLockPreferences(settings.LockEnabled, settings.PausedUntil);
            return (true, null);
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Interrupteur du blocage non enregistré : " + ex.Message);
            return (false, ex.Status == 0 ? "Nemo ne répond pas : le réglage n'a pas changé." : ex.Message);
        }
    }

    /// <summary>Pour la page Diagnostic : quand le planning a été obtenu pour la dernière fois (null = jamais), et l'erreur de synchro en cours.</summary>
    public string? LastSyncText => _plan is null ? null : _planObtainedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    public string LastSyncError => _lastPlanError;

    /// <summary>Une séance libre (exercice, assistant) est ouverte : le réglage « quand une séance est ouverte » de la fenêtre de Phiby s'applique.</summary>
    public bool HasSessionWindow => _freeWindows > 0 || _starting;

    private bool _scanningExams;
    private static readonly TimeSpan ExamScanEvery = TimeSpan.FromHours(22);
    private static readonly TimeSpan ExamScanRetry = TimeSpan.FromHours(22);

    /// <summary>
    /// La détection des contrôles (voir <see cref="ExamScanner"/>), une fois par jour au plus et seulement quand rien d'autre ne se passe : pas pendant un
    /// verrou, une construction, une session libre ou les heures calmes. Un essai raté n'est retenté que le lendemain ; un scan fait par un autre appareil compte aussi.
    /// </summary>
    private async Task MaybeScanExamsAsync()
    {
        if (!ModelSettings.Current.ScanExams || _scanningExams || _lock.IsLocked || _starting || _freeWindows > 0 || _choosing > 0 || PrefsState.QuietNow()) return;
        var now = DateTimeOffset.Now;
        if (_state.LastExamScan is { } done && now - done < ExamScanEvery) return;
        if (_state.LastExamScanAttempt is { } tried && now - tried < ExamScanRetry) return;
        _scanningExams = true;
        try
        {
            try
            {
                if ((await _api.GetExamScanAsync()).At is { } elsewhere && now - elsewhere < ExamScanEvery)
                {
                    _state.SaveExamScanDone(elsewhere);
                    return;
                }
            }
            catch (NemoApiException ex) when (ex.Status == 0)
            {
                return; // serveur injoignable : la détection ne pourrait pas non plus y écrire
            }
            catch (NemoApiException ex)
            {
                Log.Warn("Dernière détection des contrôles illisible : " + ex.Message);
            }
            _state.SaveExamScanAttempt(now);
            Log.Info("Détection des contrôles : lancement en arrière-plan.");
            var outcome = await new ExamScanner().ScanAsync(_api, CancellationToken.None);
            if (!outcome.Done) return;
            _state.SaveExamScanDone(DateTimeOffset.Now);
            Log.Info($"Détection des contrôles : terminée, {outcome.Found} déclaré(s).");
            if (outcome.Found > 0)
                _tray.NotifyActionable("Nemo : contrôles détectés",
                    outcome.Found == 1 ? "1 contrôle annoncé dans tes devoirs a été ajouté. Clique pour voir ton plan." : $"{outcome.Found} contrôles annoncés dans tes devoirs ont été ajoutés. Clique pour voir ton plan.",
                    () => OpenSitePage("controles"));
        }
        finally
        {
            _scanningExams = false;
        }
    }

    /// <summary>Le cahier de texte des derniers jours (GET /api/me/taught) : pré-remplit « Ce qu'on a vu aujourd'hui ». Vide si EcoleDirecte n'est pas actif.</summary>
    public Task<IReadOnlyList<TaughtItem>> GetTaughtAsync() => _api.GetTaughtAsync();

    /// <summary>Les chiffres de l'accueil (GET /api/me/overview) ; lève NemoApiException si le serveur ne répond pas ou ne connaît pas encore cette route.</summary>
    public Task<Overview> GetOverviewAsync() => _api.GetOverviewAsync();

    /// <summary>La progression des décors de fête (préférences du profil), pour la carte du décor sur l'accueil.</summary>
    public Task<Dictionary<string, Core.Startup.DecorProgress>> GetDecorProgressAsync() => _api.GetDecorProgressAsync();
    public string DeviceId => _state.DeviceId;

    /// <summary>Voir <see cref="StateStore.UpdateNotified"/>.</summary>
    public string? UpdateNotified => _state.UpdateNotified;
    public void SaveUpdateNotified(string version) => _state.SaveUpdateNotified(version);

    /// <summary>Voir <see cref="StateStore.AutostartOptOut"/> (un seul propriétaire du fichier d'état : ce runner).</summary>
    public bool AutostartOptOut => _state.AutostartOptOut;
    public void SetAutostartOptOut(bool value) => _state.SetAutostartOptOut(value);

    public void Start()
    {
        _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _schedulerTimer.Tick += (_, _) => _ = Guarded(TickAsync, "Tour du planificateur");
        _refreshTimer.Tick += (_, _) => { _ = Guarded(RefreshPlanAsync, "Rafraîchissement du planning"); _ = Guarded(MaybeScanExamsAsync, "Détection des contrôles"); MaybeAdviseAiSetup(); };
        _schedulerTimer.Start();
        _refreshTimer.Start();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _ = Guarded(RefreshPlanAsync, "Rafraîchissement du planning");
        ReconcileAfterWake();
        // APRÈS ReconcileAfterWake (qui peut annoncer une fenêtre de choix, voir _choosing) : pas de demande à distance en même temps.
        _syncTimer.Tick += (_, _) => { _syncTimer.Interval = NextSyncInterval(); _ = Guarded(PcSyncAsync, "Synchronisation"); };
        _syncTimer.Start();
        _ = Guarded(PcSyncAsync, "Synchronisation");
        GenerationStatusHub.Shared.Changed += OnGenerationStatusChanged;
        // Un peu après le démarrage (le planning est lu, les notifications de lancement sont passées) : reprendre ce qu'une fermeture a interrompu, et dire si aucune IA n'est connectée.
        _ = Guarded(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            ResumeInterruptedGenerations();
            MaybeAdviseAiSetup();
        }, "Reprise des générations");
        Log.Info($"Démarré ({_config.ServerUrl}), planning en cache : {(_plan is null ? "aucun" : $"obtenu {_planObtainedAt.ToLocalTime():dd/MM HH:mm}")}.");
    }

    private System.Windows.Threading.Dispatcher? _dispatcher;
    /// <summary>Une fenêtre « Session interrompue » est annoncée ou ouverte : un réveil du PC pendant ce temps n'en ouvre pas une seconde.</summary>
    private bool _resumeChoicePending;

    /// <summary>
    /// Une tâche lancée sans attente (minuteur, démarrage) : une exception imprévue (disque plein, réponse illisible…) est écrite au journal au lieu
    /// de disparaître sans trace dans une tâche jamais observée.
    /// </summary>
    private static async Task Guarded(Func<Task> work, string what)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Log.Error($"{what} : échec inattendu", ex);
        }
    }

    public void Stop()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _schedulerTimer.Stop();
        _refreshTimer.Stop();
        _syncTimer.Stop();
        _http.Dispose();
        _reserveHttp.Dispose();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        // SystemEvents peut lever l'événement sur son propre fil : la fenêtre de choix doit s'ouvrir sur le fil des fenêtres.
        if (e.Mode == PowerModes.Resume) _dispatcher?.BeginInvoke(ReconcileAfterWake);
    }

    /// <summary>
    /// Au démarrage de l'app et à chaque réveil du PC : que faire d'une éventuelle session interrompue (mise en
    /// veille/fermeture pendant un verrou) — la reprendre verrouillée (même créneau ; simple proposition si le
    /// verrouillage est coupé), un vrai choix (heure neutre), ou l'abandonner silencieusement (un autre créneau est
    /// actif / jour différent). Le cas « créneau jamais démarré faute d'avoir été averti à temps » est géré par
    /// <see cref="TickAsync"/> (il verrouille aussi), pas ici.
    /// </summary>
    private void ReconcileAfterWake()
    {
        // Un réveil pendant que la fenêtre de choix est ouverte (sa boucle de messages tourne) en ouvrait une seconde par-dessus.
        if (_resumeChoicePending || _lock.IsLocked || _state.LoadResumable() is not { } resumable) return;
        switch (SessionScheduler.DecideResume(resumable, _plan, DateTimeOffset.Now, _schedulerOptions))
        {
            case SessionScheduler.ResumeDecision.SameSlot:
                // PC rallumé / réveillé dans le créneau de la session interrompue : elle reprend, verrouillée, là où elle en
                // était. Verrouillage coupé ou suspendu entre-temps : simple proposition (sans verrou), comme avant.
                if (_schedulerOptions.CanLock(DateTimeOffset.Now) && !_starting)
                {
                    Log.Info($"Session {resumable.Session.Id} : PC rallumé en plein créneau — reprise du verrou sur la session interrompue.");
                    _ = BeginSessionAsync(resumable.Session, resumable.ExerciseUrl);
                }
                else if (!_starting)
                    _tray.NotifyActionable("Reprendre ta séance de révision ?", "Elle a été interrompue (PC en veille). Clique pour la reprendre.",
                        () => _ = BeginOrFreeAsync(resumable.Session, resumable.ExerciseUrl));
                break;
            case SessionScheduler.ResumeDecision.Neutral:
                // La fenêtre de choix est MODALE : ouverte ici, elle bloquait la suite du démarrage de l'app (protections, Phiby, accueil) jusqu'à la
                // réponse de l'élève. Elle s'ouvre juste après, sur le même fil ; « occupé » est annoncé dès maintenant aux demandes à distance.
                _resumeChoicePending = true;
                _choosing++; // un démarrage se prépare : une demande à distance recevrait « busy »
                (_dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher).BeginInvoke(() =>
                {
                    try
                    {
                        AskResumeChoice(resumable);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Fenêtre « session interrompue » : échec", ex);
                    }
                    finally
                    {
                        _resumeChoicePending = false;
                    }
                });
                break;
            case SessionScheduler.ResumeDecision.Stale:
                _state.ClearResumable();
                break;
        }
    }

    /// <summary>Le choix proposé en heure neutre pour une session interrompue (voir <see cref="ReconcileAfterWake"/>) : reprendre, recommencer ou plus tard.</summary>
    private void AskResumeChoice(ResumableSession resumable)
    {
        var description = string.IsNullOrEmpty(resumable.Session.Start) ? "Ta séance de révision" : $"Ta séance de révision ({resumable.Session.Start})";
        ResumeChoice picked;
        try
        {
            if (_lock.IsLocked) return; // un verrou a démarré entre-temps : la question n'a plus lieu d'être
            var choice = new ResumeChoiceWindow(description, canResume: SessionScheduler.ResumeMinutes(resumable, ServerNow()) > 0);
            choice.ShowDialog();
            picked = choice.Choice;
        }
        finally
        {
            _choosing--;
        }
        if (picked == ResumeChoice.Resume)
        {
            // Seulement le temps qu'il restait (voir SessionScheduler.ResumeMinutes), pas toute la durée du créneau.
            var minutes = SessionScheduler.ResumeMinutes(resumable, ServerNow());
            if (minutes == 0)
            {
                _tray.Notify("Séance terminée", "La durée maximale de cette séance est écoulée. Tu peux commencer une nouvelle séance.");
                return;
            }
            Log.Info($"Session {resumable.Session.Id} reprise : {minutes} min restantes (sur {resumable.Session.Minutes}).");
            var resumedAt = ServerNow();
            var resumed = resumable.Session with { StartsAt = resumedAt, EndsAt = resumedAt.AddMinutes(minutes), Minutes = minutes };
            _ = BeginOrFreeAsync(resumed, resumable.ExerciseUrl);
        }
        else if (picked == ResumeChoice.Fresh)
        {
            _state.ClearResumable();
            var fresh = resumable.Session with { Id = "fresh-" + Guid.NewGuid().ToString("N")[..8], StartsAt = DateTimeOffset.Now, EndsAt = DateTimeOffset.Now.AddMinutes(30) };
            _ = BeginOrFreeAsync(fresh, null);
        }
    }

    public async Task RefreshPlanAsync()
    {
        try
        {
            var plan = await _api.GetPlanAsync(14); // 14 jours : les vacances (sessions de la journée entière) se voient à l'avance
            _plan = plan;
            _planObtainedAt = DateTimeOffset.Now;
            _lastPlanError = "";
            _cache.Save(plan, _planObtainedAt);
            Log.Info($"Planning reçu : fiable={plan.Reliable}, {plan.AllSessions.Count()} session(s) sur 14 jours.");
            // Dire POURQUOI (une fois par changement de raison), pour que l'élève et le journal sachent qu'aucun verrou ne viendra.
            var unreliable = PlanReliability.Message(plan);
            if (unreliable != _lastUnreliableNote)
            {
                _lastUnreliableNote = unreliable;
                if (unreliable is not null) Log.Warn($"Planning NON FIABLE ({plan.ReliableReason ?? "raison inconnue"}) : {unreliable}");
            }
        }
        catch (NemoApiException ex)
        {
            _lastPlanError = ex.Message;
            Log.Warn("Planning non rafraîchi : " + ex.Message);
            ScheduleQuickPlanRetry();
        }
        await RefreshPrefsAsync();
        await RefreshReserveExerciseAsync();
        await RefreshPlanConfigAsync();
        CheckLockSetup();
        await CheckDailyReviewAsync();
    }

    /// <summary>Confort et heures calmes, réglés une fois sur le site (GET /api/me/prefs). Jamais bloquant : sans réponse, on garde la dernière copie.</summary>
    private async Task RefreshPrefsAsync()
    {
        try
        {
            PrefsState.Save(await _api.GetPrefsAsync());
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Préférences communes non rafraîchies : " + ex.Message);
        }
    }

    /// <summary>
    /// Annoncer un préavis ? Pas pendant les heures calmes ; et le téléphone lit le même planning : le premier appareil qui réclame notifie, l'autre se tait
    /// (panne réseau ou ancien serveur : on notifie quand même). La pré-construction de la session, elle, a lieu dans tous les cas.
    /// </summary>
    private async Task<bool> ShouldAnnounceWarnAsync(string sessionId)
    {
        // Un verrou VA tomber : le préavis part toujours, heures calmes comprises (critique « Léa », M7 : verrou surprise).
        if (PrefsState.QuietNow() && !_schedulerOptions.CanLock(ServerNow()))
        {
            Log.Info($"Session {sessionId} : préavis non annoncé (heures calmes).");
            return false;
        }
        try
        {
            if (await _api.ClaimWarnNoticeAsync(_state.DeviceId, sessionId)) return true;
            Log.Info($"Session {sessionId} : préavis déjà annoncé par un autre appareil.");
            return false;
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Préavis : réclamation impossible (" + ex.Message + "), annonce quand même.");
            return true;
        }
    }

    /// <summary>Nouvel essai rapproché du planning (30 s) tant qu'il échoue et que celui en mémoire est absent ou trop vieux pour
    /// verrouiller : au démarrage du PC le réseau n'est souvent pas prêt (« Hôte inconnu »), et attendre les 5 min du
    /// rafraîchissement laissait un créneau en cours sans verrou.</summary>
    private DispatcherTimer? _quickRetry;

    private void ScheduleQuickPlanRetry()
    {
        var usable = _plan is not null && DateTimeOffset.Now - _planObtainedAt <= _schedulerOptions.MaxPlanAge;
        if (usable || _quickRetry is not null) return;
        _quickRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _quickRetry.Tick += (_, _) =>
        {
            _quickRetry!.Stop();
            _quickRetry = null;
            _ = RefreshPlanAsync();
        };
        _quickRetry.Start();
    }

    /// <summary>
    /// « Blocage inactif » : si rien ne verrouillera jamais ce PC (verrouillage désactivé, planning non fiable ou illisible, aucun
    /// créneau, pas de démarrage avec Windows…), une notification courte le dit — au plus une fois par jour et par problème. Cliquée, elle ouvre l'endroit où corriger. Règles dans <see cref="LockSetupCheck"/>.
    /// </summary>
    private void CheckLockSetup()
    {
        if (_lock.IsLocked) return;
        var now = DateTimeOffset.Now;
        bool autostartOff;
        try { autostartOff = !_devEscape && !Autostart.IsEnabled(); } catch { autostartOff = false; }
        if (!_state.SessionLockOptIn) return; // le choix facultatif ne doit pas être présenté comme une erreur
        var problem = LockSetupCheck.Problem(_plan, _planObtainedAt, now, _schedulerOptions, _lastPlanError.Length > 0, autostartOff);
        if (problem is null || !LockSetupCheck.ShouldNotify(problem, _state.SetupNoticeAt(problem.Key), now)) return;
        _state.MarkSetupNotice(problem.Key, now);
        Log.Warn($"{LockSetupCheck.Title} : {problem.Message}");
        Action fix = problem.Fix switch
        {
            LockSetupFix.Settings => () => _tray.OnSettings?.Invoke(),
            LockSetupFix.Autostart => ReenableAutostart,
            _ => OpenPlanning
        };
        _tray.NotifyActionable(LockSetupCheck.Title, problem.Message, fix);
    }

    /// <summary>Clic sur « Nemo ne démarre pas avec Windows » : on le réactive (et on oublie le refus de l'élève, qui vient de dire oui).</summary>
    private void ReenableAutostart()
    {
        try
        {
            Autostart.Set(true);
            _state.SetAutostartOptOut(false);
            _tray.Notify("Nemo", "Démarrage avec Windows réactivé.");
        }
        catch (Exception ex)
        {
            Log.Error("Réactivation du démarrage automatique impossible", ex);
            _tray.Notify("Nemo", UserMessage.Sentence("Impossible de réactiver le démarrage avec Windows", ex));
        }
    }

    /// <summary>
    /// Révision espacée : une fois par jour, quand l'élève est libre (après ses cours, voir
    /// <see cref="ReviewNotificationPolicy"/>), une notification dit combien de notions sont à revoir ; cliquée, elle
    /// prépare la série et l'ouvre dans une fenêtre ordinaire (jamais de verrou : c'est une proposition). Jamais
    /// bloquant : une panne du serveur n'affiche rien.
    /// </summary>
    private async Task CheckDailyReviewAsync()
    {
        try
        {
            var now = DateTimeOffset.Now;
            if (_lock.IsLocked) return;
            if (PrefsState.QuietNow()) return; // heures calmes : la révision du jour sera annoncée à la fin de la plage (elle reste valable jusqu'au soir)
            var summary = await _api.GetReviewTodayAsync();
            if (!ReviewNotificationPolicy.ShouldNotify(summary, _plan, now, _state.LastReviewNotified, busy: _lock.IsLocked)) return;
            // Le téléphone notifie la même révision : le premier appareil qui réclame le fait, l'autre se tait. Panne réseau :
            // on notifie quand même (jamais zéro notification).
            try
            {
                if (!await _api.ClaimReviewNoticeAsync(_state.DeviceId))
                {
                    Log.Info("Révision du jour : déjà annoncée par un autre appareil, pas de seconde notification.");
                    _state.SaveLastReviewNotified(now.ToString("yyyy-MM-dd"));
                    return;
                }
            }
            catch (NemoApiException ex)
            {
                Log.Warn("Révision du jour : réclamation impossible (" + ex.Message + "), notification quand même.");
            }
            _state.SaveLastReviewNotified(now.ToString("yyyy-MM-dd"));
            var top = summary.Lists[0];
            var questions = Math.Min(summary.Due, 20);
            _tray.NotifyActionable(
                $"{summary.Due} notion{(summary.Due > 1 ? "s" : "")} à revoir aujourd'hui",
                $"{top.Title}{(summary.Lists.Count > 1 ? $" et {summary.Lists.Count - 1} autre(s) liste(s)" : "")} — environ {Math.Max(3, questions / 2)} min. Clique : {AssistantSite.Current.Label} construit ta révision.",
                () => _ = StartFreeSessionAsync(BuildReason.ReviewToday)); // Claude construit « Revoir aujourd'hui » (jamais 3 questions sèches)
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Révision du jour non lue : " + ex.Message);
        }
    }

    /// <summary>Prépare la série de révision d'une liste et l'ouvre dans une fenêtre ordinaire (sans verrou).</summary>
    private async Task StartReviewAsync(string listId)
    {
        try
        {
            var review = await _api.StartReviewAsync(listId);
            var window = new LockWindow(locked: false, "Nemo — révision du jour") { AllowClose = true };
            EnableAssistantExerciseLinks(window);
            FreeDualScreen.Attach(window, _config.ServerUrl);
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync(new Uri(review.ExerciseUrl).Host);
            window.Navigate(review.ExerciseUrl);
        }
        catch (Exception ex)
        {
            Log.Error("Révision du jour impossible", ex);
            _tray.Notify("Nemo", UserMessage.Sentence("Impossible de préparer la révision", ex));
        }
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
            var requestedAt = DateTimeOffset.Now;
            var config = await _api.GetPlanConfigAsync();
            var s = config.Settings;
            _schedulerOptions = _schedulerOptions with
            {
                WarnLead = TimeSpan.FromMinutes(s.WarnLeadMinutes),
                MinRemainingToStart = TimeSpan.FromMinutes(s.MinRemainingToStartMinutes),
                MaxPlanAge = TimeSpan.FromHours(s.PlanTrustMaxAgeHours)
            };
            _lockMaxDuration = TimeSpan.FromMinutes(s.LockMaxDurationMinutes);
            // L'interrupteur et la pause viennent aussi de cette réponse, mais le sync (10 s) est plus frais : on ne
            // les écrase pas si un sync réussi a eu lieu depuis le début de CETTE requête (une réponse « périmée » de
            // quelques secondes ne doit pas défaire une pause qui vient d'être posée).
            if (_lockPrefsSyncedAt is not { } syncedAt || syncedAt < requestedAt) ApplyLockPreferences(s.LockEnabled, s.PausedUntil);
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Réglages du planning non rafraîchis, plafonds par défaut conservés : " + ex.Message);
        }
    }

    /// <summary>Applique tout de suite l'interrupteur et la pause du verrouillage (le reste des plafonds n'est relu que
    /// toutes les 15 min ou quand sa révision change) et les retient pour un redémarrage hors ligne. N'a AUCUN effet sur un verrou déjà en cours.</summary>
    private void ApplyLockPreferences(bool lockEnabled, DateTimeOffset? pausedUntil)
    {
        // Une seule source : le choix local suit le serveur (avant, deux interrupteurs pouvaient se contredire sans que l'élève le voie).
        var optInChanged = _state.SessionLockOptIn != lockEnabled;
        if (!LockSwitch.Differs(_schedulerOptions, _state.SessionLockOptIn, lockEnabled, pausedUntil)) return;
        _schedulerOptions = LockSwitch.Follow(_schedulerOptions, lockEnabled, pausedUntil);
        Log.Info($"Verrouillage : {(lockEnabled ? "activé" : "désactivé")}, " +
                 (pausedUntil is { } until ? $"suspendu jusqu'à {until.ToLocalTime():dd/MM HH:mm}." : "pas de pause."));
        try
        {
            if (optInChanged) _state.SetSessionLockOptIn(lockEnabled);
            _state.SaveLockPrefs(new LockPrefs(lockEnabled, pausedUntil));
        }
        catch (Exception ex)
        {
            // Jamais d'exception d'ici : un sync qui vient de réclamer une demande doit toujours pouvoir la traiter.
            Log.Warn("Réglages du verrouillage non enregistrés : " + ex.Message);
        }
        if (optInChanged && !lockEnabled) NoteNoAutoStart(ServerNow(), ServerNow());
    }

    private PcState CurrentPcState() => RemoteStartPolicy.StateOf(_lock.IsLocked, _starting || _choosing > 0, _freeWindows > 0);

    /// <summary>
    /// « Sync » toutes les 10 s : dit au serveur que ce PC est là et dans quel état (la page /planning affiche « PC
    /// connecté / vu il y a… »), applique tout de suite l'interrupteur et la pause du verrouillage, et démarre la
    /// session demandée depuis la page s'il y en a une (remise UNE seule fois par le serveur).
    /// SILENCIEUX : aucune notification en cas d'erreur, une seule ligne de journal par panne ; et il ne touche
    /// jamais à un verrou en cours ni à la logique hors ligne (grâces de <see cref="LockSession"/>, planning en cache).
    /// </summary>
    /// <summary>Suivi des générations en arrière-plan et de l'état des sources : jamais bloquant, jamais bruyant (une panne ou une route absente ne dit rien).</summary>
    private async Task FollowServerAsync()
    {
        var now = DateTimeOffset.Now;
        _jobs ??= new GenerationJobTracker(_api, GenerationStatusHub.Shared);
        if (!_jobsPolling && now >= _jobsNextPoll && _jobs.ShouldPoll)
        {
            _jobsPolling = true;
            try
            {
                var next = await _jobs.PollAsync();
                if (_jobs.UseLegacyPath) Log.Info("Génération en arrière-plan : le serveur n'a pas cette route, l'ancien chemin reste.");
                _jobsNextPoll = DateTimeOffset.Now + (next ?? TimeSpan.FromMinutes(2));
            }
            catch (Exception ex)
            {
                Log.Warn("Suivi de la génération : " + ex.Message);
                _jobsNextPoll = DateTimeOffset.Now + TimeSpan.FromMinutes(2);
            }
            finally { _jobsPolling = false; }
        }
        if (!_sourcesReading && now >= _sourcesNextRead)
        {
            _sourcesReading = true;
            try { _sources = await _api.GetSourcesAsync(); }
            catch (Exception ex) { Log.Warn("État des sources non lu : " + ex.Message); }
            finally { _sourcesNextRead = DateTimeOffset.Now + TimeSpan.FromMinutes(10); _sourcesReading = false; }
        }
    }

    private async Task PcSyncAsync()
    {
        if (_syncing) return; // un seul appel à la fois : un réseau lent ne doit pas les empiler
        _syncing = true;
        PcSyncResponse response;
        try
        {
            response = await _api.SyncAsync(CurrentPcState().ToWire(), AppVersion, _state.DeviceId, active: UserPresence.ActiveWithin(UserPresence.ActiveWindow));
        }
        catch (Exception ex)
        {
            if (!_syncFailing)
            {
                _syncFailing = true;
                Log.Warn("Synchronisation avec le serveur impossible (silencieux jusqu'au retour) : " + ex.Message);
            }
            return;
        }
        finally
        {
            _syncing = false;
        }

        if (_syncFailing)
        {
            _syncFailing = false;
            Log.Info("Synchronisation avec le serveur rétablie.");
        }
        if (ServerClock.Offset(response.ServerTime == default ? null : response.ServerTime, DateTimeOffset.Now) is { } offset)
        {
            if ((offset - _serverOffset).Duration() >= ServerClock.Threshold)
                Log.Warn($"Heure du PC décalée de {offset.TotalMinutes:0} min par rapport au serveur : planning et verrou suivent l'heure du serveur.");
            if (offset == TimeSpan.Zero || (offset - _serverOffset).Duration() >= ServerClock.Threshold) _serverOffset = offset;
        }
        ApplyLockPreferences(response.LockEnabled, response.PausedUntil);
        _lockPrefsSyncedAt = DateTimeOffset.Now;
        _ = FollowServerAsync();
        // Planning ou concentration modifiés sur le site : relus maintenant, au lieu d'attendre la relecture de sécurité (15 min).
        var (planChanged, focusChanged) = _revisions.Observe(response.PlanRev, response.FocusRev);
        if (planChanged && !_revisionRefreshing)
        {
            Log.Info($"Planning modifié sur le site (révision {response.PlanRev}) : relecture.");
            _revisionRefreshing = true;
            _ = Guarded(async () => { try { await RefreshPlanAsync(); } finally { _revisionRefreshing = false; } }, "Rafraîchissement du planning");
        }
        if (focusChanged) FocusConfigChanged?.Invoke();
        // La demande est déjà réclamée côté serveur : elle est traitée (et acquittée) quoi qu'il arrive au-dessus.
        if (response.Request is { } request) _ = HandleRemoteStartAsync(request);

        // Créneau partagé (téléphone compris) : la session que NOUS verrouillons a-t-elle été faite sur un autre appareil ? On se libère.
        if (_activeSharedLockSession is { } locked && DateTimeOffset.Now - _slotDoneCheckedAt >= SlotPolicy.DoneCheck)
        {
            _slotDoneCheckedAt = DateTimeOffset.Now;
            // Seule une fin CONFIRMÉE par le serveur (séance rattachée, vraies réponses) libère : un simple « fait » annoncé ne suffit plus.
            if (await Slots.GetAsync(_api, locked.Session.Id, _state.DeviceId) is { } doneSlot && Slots.ConfirmedDone(doneSlot) && doneSlot.DoneBy != _state.DeviceId
                && ReferenceEquals(_activeSharedLockSession, locked))
            {
                var now = LockNow();
                locked.ReleaseFromElsewhere(SessionStatusPolicy.FinishedAt(now, doneSlot.SinceConfirmedMs), now);
                Log.Info($"Session {locked.Session.Id} : faite (et confirmée) sur un autre appareil — PC libéré à {locked.ReleaseAt.ToLocalTime():HH:mm:ss}.");
            }
        }

        // Verrou PARTAGE entre plusieurs PC (voir ActiveLockInfo) : deux usages de ce même champ, indépendants de
        // ce que CE sync a envoyé (un simple sync de présence peut très bien révéler un verrou démarré ailleurs).
        if (response.ActiveLock is { } activeLock)
        {
            // 1) Un AUTRE PC vient d'annoncer la fin de la session que NOUS verrouillons localement : on se libère
            // (idempotent — sans effet si déjà terminé ici, par ex. c'est NOUS qui venons de la terminer).
            // (la confirmation vient du créneau partagé : on avance seulement sa prochaine vérification, voir plus haut)
            if (_activeSharedLockSession is { } current && activeLock.SessionId == current.Session.Id && activeLock.CompletedAt is not null)
                _slotDoneCheckedAt = DateTimeOffset.MinValue;

            // 2) Cette session est active ailleurs mais PAS ENCORE ici (PC réveillé en plein créneau, horloge
            // légèrement en retard...) : la rejoindre tout de suite plutôt que d'attendre que NOTRE PROPRE
            // planificateur en décide indépendamment — plus robuste à un léger décalage d'horloge entre PC.
            if (!_lock.IsLocked && !_starting && !_launching && activeLock.CompletedAt is null && _waiting?.Session.Id != activeLock.SessionId
                && _plan?.AllSessions.FirstOrDefault(s => s.Id == activeLock.SessionId) is { } matched
                && !_state.Handled.Contains(activeLock.SessionId) && _schedulerOptions.CanLock(DateTimeOffset.Now))
            {
                _ = JoinOrLeadSharedSessionAsync(matched, activeLock);
            }
        }
    }

    /// <summary>
    /// Verrou PARTAGE entre plusieurs PC pour <paramref name="session"/> (planning commun) : annonce ce PC au
    /// serveur (leader si personne d'autre ne verrouille déjà cette session, follower sinon), puis verrouille en
    /// conséquence — <see cref="JoinOrLeadSharedSessionAsync"/> fait le reste. Une panne réseau à l'annonce ne
    /// bloque jamais le démarrage : ce PC procède alors comme s'il était seul (comportement d'avant ce chantier).
    /// </summary>
    private async Task BeginSharedSessionAsync(PlanSession session)
    {
        ActiveLockInfo? activeLock = null;
        try
        {
            var response = await _api.SyncAsync(CurrentPcState().ToWire(), AppVersion, _state.DeviceId, announceSessionId: session.Id);
            activeLock = response.ActiveLock;
        }
        catch (Exception ex)
        {
            Log.Warn($"Verrou partagé : annonce de la session {session.Id} impossible (on démarre quand même, en solo) : {ex.Message}");
        }
        await JoinOrLeadSharedSessionAsync(session, activeLock);
    }

    /// <summary>Déjà faite sur un appareil : rien. Sinon on ouvre le lien commun (créneau ou autre PC) s'il existe ; la suite est dans <see cref="BeginSessionAsync"/>.</summary>
    private async Task JoinOrLeadSharedSessionAsync(PlanSession session, ActiveLockInfo? activeLock)
    {
        var slot = SlotPolicy.Decide(await Slots.GetAsync(_api, session.Id, _state.DeviceId));
        if (slot.Kind == SlotActionKind.Skip)
        {
            Log.Info($"Session {session.Id} : déjà faite (et confirmée par le serveur) sur un appareil — pas de verrou sur ce PC.");
            _state.MarkHandled(session.Id, DateTimeOffset.Now);
            return;
        }
        // Un AUTRE PC annonce la fin : seule une fin CONFIRMÉE par le serveur dispense du verrou (revue sécurité tour 3, C1).
        if (activeLock is { CompletedAt: not null } done && done.SessionId == session.Id)
            Log.Warn($"Session {session.Id} : annoncée terminée sur un autre PC, sans confirmation du serveur — le créneau reste dû.");
        var shared = activeLock is { IsLeader: false, CompletedAt: null } ? activeLock.ExerciseUrl : null;
        await BeginSessionAsync(session, resumeExerciseUrl: slot.Url ?? shared);
    }

    /// <summary>Publie au serveur l'URL d'un exercice qui vient de devenir l'exercice affiché (voir
    /// <see cref="OnExerciseReady"/>) : sans effet si aucun verrou partagé n'est actif pour cette session (jamais
    /// bloquant, jamais bruyant — un follower republierait de toute façon la même URL sans dégât).</summary>
    private async Task PublishSharedLockUrlAsync(string sessionId, string exerciseUrl)
    {
        try { await _api.SyncAsync(CurrentPcState().ToWire(), AppVersion, _state.DeviceId, publishSessionId: sessionId, publishExerciseUrl: exerciseUrl); }
        catch (Exception ex) { Log.Warn($"Verrou partagé : publication de l'URL pour {sessionId} impossible : {ex.Message}"); }
    }

    /// <summary>Annonce au serveur que la session est terminée (n'importe quel PC peut le faire) : les autres PC
    /// encore verrouillés dessus se libèrent à leur prochain sync (10 s au pire). Best-effort : un échec réseau
    /// laisse simplement les autres PC verrouillés jusqu'à la fin normale du créneau (garde-fou déjà existant,
    /// aucune régression par rapport à avant ce chantier).</summary>
    private async Task CompleteSharedLockAsync(string sessionId)
    {
        try { await _api.SyncAsync(CurrentPcState().ToWire(), AppVersion, _state.DeviceId, completeSessionId: sessionId); }
        catch (Exception ex) { Log.Warn($"Verrou partagé : annonce de fin pour {sessionId} impossible : {ex.Message}"); }
    }

    /// <summary>
    /// Une demande « Commencer sur le PC » vient d'être réclamée au serveur (elle ne sera pas remise une seconde fois) :
    /// on y répond TOUJOURS, par un accusé de réception (<see cref="AckAsync"/>). La règle (occupé ? avec/sans verrou ?
    /// bornes) est dans <see cref="RemoteStartPolicy"/> ; ici, la colle. Ne touche pas aux réglages automatiques :
    /// l'élève a choisi « avec » ou « sans » verrou, la pause et l'interrupteur ne s'appliquent pas à sa demande.
    /// </summary>
    private async Task HandleRemoteStartAsync(RemoteStartRequest request)
    {
        try
        {
            var state = CurrentPcState();
            var decision = RemoteStartPolicy.Decide(state, request, _state.SessionLockOptIn);
            Log.Info($"Demande de démarrage {request.Id} (envoyée {request.RequestedAt.ToLocalTime():HH:mm:ss}) : {request.Minutes} min, " +
                     $"{(request.Lock ? "avec" : "sans")} verrou, matière « {request.Subject ?? "au choix"} » ; PC {state.ToWire()} → {decision.Kind}{(decision.Reason is null ? "" : " (" + decision.Reason + ")")}.");
            if (decision.Kind == RemoteStartKind.Refuse)
            {
                await AckAsync(request.Id, RemoteAck.Refused, decision.Reason, null);
                return;
            }

            void Failed(Exception ex)
            {
                _tray.Notify("Nemo", UserMessage.Sentence("Impossible de lancer la séance demandée", ex));
                _ = AckAsync(request.Id, RemoteAck.Refused, RemoteAck.Error, ex.Message.Length > 200 ? ex.Message[..200] : ex.Message);
            }

            if (decision.Kind == RemoteStartKind.StartLocked)
            {
                var session = RemoteStartPolicy.BuildSession(request, DateTimeOffset.Now);
                // Un créneau du planning que cette session recouvre (même déjà averti) ne se déclenchera pas tout seul juste
                // après elle : proposé seulement — jamais deux verrous à la suite dont le second est une surprise.
                NoteNoAutoStart(session.StartsAt, session.EndsAt);
                // Le rappel part JUSTE AVANT le verrou et n'attend pas le réseau ; jamais un accusé après la fin du verrou.
                await BeginSessionAsync(session,
                    onStarted: lockSession =>
                    {
                        _tray.Notify("Séance lancée depuis ton planning", $"PC bloqué jusqu'à {lockSession.EndsAt.ToLocalTime():HH:mm}.");
                        _ = AckAsync(request.Id, RemoteAck.Started, null, null);
                    },
                    onFailed: Failed,
                    subject: decision.Subject,
                    manual: true,
                    onWaiting: () => _ = AckAsync(request.Id, RemoteAck.Started, null, null),
                    onFree: () =>
                    {
                        _tray.Notify("Séance lancée depuis ton planning", "Sans verrou cette fois.");
                        _ = AckAsync(request.Id, RemoteAck.Started, null, null);
                    });
            }
            else
            {
                // Session libre, toujours neuve (pas de question « reprendre l'ancienne ? » : la demande est explicite).
                await RunFreeWindowAsync(BuildReason.FreeNormal, resumeUrl: null, decision.Subject, decision.Minutes,
                    onShown: () =>
                    {
                        _tray.Notify("Séance lancée depuis ton planning", $"{AssistantSite.Current.Label} prépare ta séance, dans une fenêtre ordinaire (sans verrou).");
                        _ = AckAsync(request.Id, RemoteAck.Started, null, null);
                    },
                    onFailed: Failed);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Demande de démarrage {request.Id} : échec", ex);
            _ = AckAsync(request.Id, RemoteAck.Refused, RemoteAck.Error, ex.Message.Length > 200 ? ex.Message[..200] : ex.Message);
        }
    }

    /// <summary>Accusé de réception d'une demande : trois essais (un réseau qui bégaie ne doit pas laisser la page sans
    /// réponse), sauf refus définitif du serveur (4xx). Jamais bloquant ni bruyant : un échec final n'est que journalisé.</summary>
    private async Task AckAsync(string id, string state, string? reason, string? detail)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _api.AckAsync(id, state, reason, detail);
                return;
            }
            catch (Exception ex)
            {
                var definitive = ex is NemoApiException { Status: >= 400 and < 500 };
                Log.Warn($"Accusé « {state} » de la demande {id} non envoyé (essai {attempt}/3) : {ex.Message}");
                if (definitive || attempt >= 3) return;
                await Task.Delay(TimeSpan.FromSeconds(3 * attempt));
            }
        }
    }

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
        // Une réserve déjà jouée ne secourt plus : le serveur le dit (sans IA), et elle est remplacée.
        var playedId = SessionStatusPolicy.ExerciseIdOf(existing?.ExerciseUrl);
        var played = playedId is not null && (await SessionStatuses.GetAsync(_reserveApi, playedId))?.SinceCompletedMs is not null;
        var step = ReservePolicy.Next(existing, played, DateTimeOffset.Now);
        if (step == ReserveStep.Keep) return;

        ReserveExercise reserve;
        if (step == ReserveStep.Recache) reserve = existing!;
        else
        {
            var usable = played ? null : existing;
            try
            {
                // D'abord sans IA (notions dues). Si rien n'est dû, l'IA seulement quand la réserve manque, a été jouée ou va périmer, et la tentative
                // est notée AVANT l'appel : une réponse vide ou perdue ne le refait plus à chaque relecture du planning (voir ReservePolicy).
                var started = await _reserveApi.StartSessionAsync(20, noAi: true);
                if (started.Kind == "none" && ReservePolicy.MayUseAi(usable?.CachedAt, _state.LastReserveAiAttempt, DateTimeOffset.Now))
                {
                    _state.SaveReserveAiAttempt(DateTimeOffset.Now);
                    started = await _reserveApi.StartSessionAsync(20);
                }
                if (started.Kind == "none" || string.IsNullOrEmpty(started.ExerciseUrl))
                {
                    if (usable is not { Cached: false }) return;
                    reserve = usable;
                }
                else
                {
                    reserve = new ReserveExercise(started.ExerciseUrl, DateTimeOffset.Now, Cached: false);
                    // Gardée dès réception : si la mise en cache échoue ensuite, la séance écrite n'est ni perdue ni redemandée.
                    _state.SaveReserveExercise(reserve);
                }
            }
            catch (NemoApiException ex)
            {
                Log.Warn("Réserve hors ligne non rafraîchie : " + ex.Message);
                return;
            }
        }
        if (await CacheOfflineAsync(reserve.ExerciseUrl))
        {
            _state.SaveReserveExercise(reserve with { Cached = true });
            Log.Info("Réserve hors ligne rafraîchie.");
        }
        else Log.Warn("Réserve hors ligne pas encore en cache : nouvel essai à la prochaine relecture du planning.");
    }

    /// <summary>Charge la page une fois, hors écran, pour que le service worker de nemo-https la garde hors ligne.</summary>
    private async Task<bool> CacheOfflineAsync(string url)
    {
        var window = new LockWindow(locked: false, "Nemo — mise en cache")
        {
            AllowClose = true,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée (même hors écran)
            await window.InitializeAsync(new Uri(url).Host);
            var loaded = new TaskCompletionSource();
            window.PageLoaded += () => loaded.TrySetResult();
            window.Navigate(url);
            await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            return loaded.Task.IsCompleted;
        }
        catch (Exception ex)
        {
            Log.Warn("Mise en cache hors ligne impossible : " + ex.Message);
            return false;
        }
        finally
        {
            window.AllowClose = true;
            window.Close();
        }
    }

    private async Task TickAsync()
    {
        var now = ServerNow();
        // Pendant un verrou, la session à reprendre garde la trace du temps déjà fait (voir SessionScheduler.ResumeMinutes).
        if (_lock.IsLocked && _state.LoadResumable() is { } active && LockNow() - active.SavedAt >= TimeSpan.FromMinutes(1))
            _state.SaveResumable(active with { SavedAt = LockNow() });
        if (_lock.IsLocked || _starting || _launching) return;
        if (_waiting is not null) await GateTickAsync();
        if (_lock.IsLocked || _starting || _launching) return;
        if (!_schedulerOptions.CanLock(now)) NoteNoAutoStart(now, now);
        var action = SessionScheduler.Decide(_plan, _planObtainedAt, now, _state.Handled, _state.Warned, _schedulerOptions);
        LogSchedulerDiagnostic(now);
        // Une session active pendant une pause / verrou désactivé ne démarre jamais toute seule ensuite (fin de pause,
        // interrupteur rallumé en plein créneau) : proposée seulement, comme au réveil du PC — pas de verrou surprise.
        if (action is { Kind: ActionKind.Start } && _noAutoStart.Contains(action.Session!.Id))
            action = action with { Kind = ActionKind.OfferStart };
        if (action.Session is { } pendingSlot && pendingSlot.Id == _waiting?.Session.Id && action.Kind != ActionKind.Warn)
            action = SchedulerAction.Nothing; // en attente de sa séance : GateTickAsync décide
        switch (action.Kind)
        {
            case ActionKind.Warn:
                Log.Info($"Session {action.Session!.Id} : préavis ({action.Session.StartsAt.ToLocalTime():HH:mm}), pré-construction lancée.");
                _state.MarkWarned(action.Session!.Id, now);
                StartBackgroundPreWarm(action.Session);
                if (await ShouldAnnounceWarnAsync(action.Session.Id))
                {
                    _warnShown[action.Session.Id] = DateTimeOffset.Now;
                    _tray.NotifyActionable("Séance bientôt",
                        !_schedulerOptions.CanLock(now) ? $"À {action.Session.StartsAt.ToLocalTime():HH:mm}, sans blocage."
                        : LockGate.Playable(null, null, PreparePolicy.ReadyUrl(_state.LoadPrepared(), action.Session.Id), null, _state.LoadReserveExercise(), false, DateTimeOffset.Now, ReserveMaxAge) is null
                            ? $"À {action.Session.StartsAt.ToLocalTime():HH:mm}, dès qu'elle est prête."
                            : $"À {action.Session.StartsAt.ToLocalTime():HH:mm}, PC bloqué jusqu'à {action.Session.EndsAt.ToLocalTime():HH:mm}.",
                        () =>
                        {
                            if (PreparePolicy.ReadyUrl(_state.LoadPrepared(), action.Session.Id) is null) _ = CustomizeUpcomingSessionAsync(action.Session);
                            else _tray.OnOpenHome?.Invoke();
                        });
                }
                break;
            case ActionKind.Start:
                Log.Info($"Session {action.Session!.Id} : démarrage du verrou (créneau {action.Session.StartsAt.ToLocalTime():HH:mm}–{action.Session.EndsAt.ToLocalTime():HH:mm}).");
                _launching = true; // AVANT les attentes réseau de l'annonce et du créneau : jamais deux démarrages du même créneau
                try { await BeginSharedSessionAsync(action.Session); }
                finally { _launching = false; }
                break;
            case ActionKind.OfferStart:
                // Verrouillage désactivé (interrupteur de /planning), ou créneau actif pendant une pause / couvert par une
                // session à la demande (voir _noAutoStart) : pas de verrou de lui-même, juste une notification cliquable —
                // une seule fois tant qu'elle n'est pas cliquée. Un créneau simplement jamais averti (PC éteint ou en veille
                // pendant le préavis) n'arrive plus ici : il verrouille (Start).
                if (_offered.Add(action.Session!.Id))
                {
                    var offered = action.Session;
                    var lockable = _schedulerOptions.CanLock(now);
                    Log.Info($"Session {offered.Id} : créneau en cours, PAS de verrou automatique, simple proposition{(lockable ? " (pause finie ou session à la demande pendant le créneau)" : " sans verrou (verrouillage désactivé ou suspendu)")}.");
                    _tray.NotifyActionable(lockable ? "Reprendre ta séance de révision ?" : "C'est l'heure de ta séance de révision",
                        lockable
                            ? $"Clique pour bloquer jusqu'à {offered.EndsAt.ToLocalTime():HH:mm}."
                            : "Clique pour la lancer sans blocage.",
                        () => { _offered.Remove(offered.Id); _ = AcceptOfferAsync(offered, lockable); });
                }
                break;
        }
        PrepareNextSession(now);
    }

    /// <summary>Préavis réellement affichés par ce PC : « verrouillé » et « prête » ne les répètent pas juste après.</summary>
    private readonly Dictionary<string, DateTimeOffset> _warnShown = new();

    private bool WarnedJustNow(string sessionId) =>
        _warnShown.TryGetValue(sessionId, out var at) && DateTimeOffset.Now - at < TimeSpan.FromMinutes(15);

    /// <summary>Dernière explication « pas de verrou » journalisée (pour n'écrire qu'un changement, pas une ligne par tick).</summary>
    private string? _lastDiagnostic;

    /// <summary>
    /// Journalise POURQUOI un créneau actif ne verrouille pas (planning non fiable, trop vieux, pause, verrou désactivé…),
    /// une seule fois par changement : avant, le journal restait muet et « pourquoi mon PC n'était pas bloqué ? » n'avait
    /// aucune réponse.
    /// </summary>
    private void LogSchedulerDiagnostic(DateTimeOffset now)
    {
        var why = SessionScheduler.ExplainNoLock(_plan, _planObtainedAt, now, _state.Handled, _schedulerOptions);
        if (why == _lastDiagnostic) return;
        _lastDiagnostic = why;
        if (why is not null) Log.Warn("Pas de verrouillage automatique : " + why);
    }

    /// <summary>Retient les sessions du planning qui chevauchent [<paramref name="from"/>, <paramref name="to"/>] (voir
    /// <see cref="_noAutoStart"/>) : les créneaux actifs pendant une pause, ou couverts par une session à la demande.</summary>
    private void NoteNoAutoStart(DateTimeOffset from, DateTimeOffset to)
    {
        if (_plan is null) return;
        foreach (var s in _plan.AllSessions)
            if (s.StartsAt <= to && s.EndsAt > from) _noAutoStart.Add(s.Id);
    }

    /// <summary>
    /// Clic sur une offre de session : avec verrou si l'offre le disait ET que le planificateur peut toujours
    /// verrouiller maintenant (interrupteur coupé ou pause posée entre-temps : jamais de verrou contre le réglage) ;
    /// sinon session libre. La session est alors marquée traitée tout de suite — sans quoi l'offre reviendrait à
    /// chaque tick — et, si Claude l'a déjà construite (personnalisée ou pré-construite), on l'ouvre au lieu d'en
    /// refaire une.
    /// </summary>
    private async Task AcceptOfferAsync(PlanSession session, bool lockRequested)
    {
        if (lockRequested && _schedulerOptions.CanLock(DateTimeOffset.Now))
        {
            await BeginSessionAsync(session);
            return;
        }
        _state.MarkHandled(session.Id, DateTimeOffset.Now);
        if (TakeReadyBuild(session) is { } readyUrl) await RunFreeWindowAsync(BuildReason.FreeNormal, readyUrl);
        else await StartFreeSessionAsync(BuildReason.FreeNormal);
    }

    /// <summary>L'exercice déjà construit pour <paramref name="session"/> (personnalisé, ou pré-construction terminée),
    /// s'il y en a un ; retire le suivi de la session. Une pré-construction encore en cours est annulée : la session
    /// libre fait sa propre construction, visible.</summary>
    private string? TakeReadyBuild(PlanSession session)
    {
        string? url = null;
        if (_customizedForSession.Remove(session.Id, out var customUrl)) url = customUrl;
        if (_pendingBuildSession?.Id == session.Id)
        {
            if (url is null && _pendingBuild is { IsCompletedSuccessfully: true } done) url = done.Result;
            else if (url is null) _pendingBuildCts?.Cancel();
            _pendingBuildSession = null;
            _pendingBuild = null;
        }
        return url ?? PreparePolicy.ReadyUrl(_state.LoadPrepared(), session.Id);
    }

    /// <summary>Reprend une session interrompue : avec verrou si le planificateur peut verrouiller maintenant, sinon
    /// (interrupteur coupé ou pause) en session libre — reprendre un ancien verrou ne doit jamais contredire le réglage.</summary>
    private Task BeginOrFreeAsync(PlanSession session, string? exerciseUrl)
    {
        if (_schedulerOptions.CanLock(DateTimeOffset.Now)) return BeginSessionAsync(session, exerciseUrl);
        _state.MarkHandled(session.Id, DateTimeOffset.Now);
        _state.ClearResumable();
        return RunFreeWindowAsync(BuildReason.FreeNormal, exerciseUrl);
    }

    /// <param name="onStarted">Session lancée à la demande (voir <see cref="HandleRemoteStartAsync"/>) : appelé
    /// JUSTE AVANT le verrou, avec sa fenêtre de temps — l'appelant annonce alors lui-même le démarrage (notification,
    /// accusé de réception au serveur, sans jamais attendre : le verrou ne patiente pas sur le réseau). Sans lui,
    /// la notification habituelle « Le PC est verrouillé jusqu'à… » est affichée.</param>
    /// <param name="onFailed">Échec du démarrage. Fourni : aucun nouvel essai automatique (rien ne relancerait une
    /// session absente du planning), l'appelant prévient le serveur et l'élève. Le PC n'est de toute façon jamais
    /// laissé verrouillé (garde-fous de <see cref="LockController"/>).</param>
    /// <param name="subject">Matière demandée, ajoutée aux prompts de construction de CE verrou.</param>
    /// <param name="manual">Demande explicite de l'élève : l'attente éventuelle ne dépend pas des réglages automatiques.</param>
    /// <param name="onWaiting">Aucune séance prête : le PC reste libre, la demande est prise en compte.</param>
    private async Task BeginSessionAsync(PlanSession session, string? resumeExerciseUrl = null,
        Action<LockSession>? onStarted = null, Action<Exception>? onFailed = null, string? subject = null,
        Action? onFree = null, bool manual = false, Action? onWaiting = null)
    {
        // Déjà verrouillé ou un démarrage en cours : un second appel ne doit RIEN toucher (ni bail, ni état) — avant, son échec rendait
        // dans son finally le bail du verrou en cours (même sessionId, même appareil : critique tour 2, M1).
        if (_lock.IsLocked || _starting)
        {
            Log.Warn($"Session {session.Id} : démarrage ignoré, un verrou est déjà actif ou en préparation.");
            return;
        }
        session = SessionDuration.Bounded(session);
        // Verrou facultatif : éteint, en panne ou perdu, la séance s'ouvre quand même, sans verrou et sans clic de plus.
        // Jamais plus de 30 minutes depuis le début de la séance, reprise comprise (le plafond vient de la séance bornée).
        var hardEnd = session.EndsAt; // fin d'origine, raccourcie par le bail : la séance libre ne la dépasse jamais
        var announced = false; // le démarrage à distance a déjà été annoncé (accusé « started » parti)
        var fallbackDone = false; // une seule séance libre de repli : jamais deux fenêtres
        Task FreeInsteadAsync(string why, string? exerciseUrl)
        {
            Log.Info($"Session {session.Id} : {why} — séance sans verrou.");
            _state.MarkHandled(session.Id, DateTimeOffset.Now);
            var left = (hardEnd - ServerNow()).TotalMinutes;
            var minutes = SessionDuration.Clamp((int)Math.Ceiling(Math.Max(left, 0)));
            if (onFree is null) _tray.Notify("Nemo", "Séance sans verrou.");
            return RunFreeWindowAsync(BuildReason.FreeNormal, exerciseUrl, subject, minutes, onShown: announced ? null : onFree, onFailed: onFailed,
                notAfter: ServerNow() + TimeSpan.FromMinutes(minutes));
        }
        // Le verrou a échoué (page inaccessible, exception) : la séance s'ouvre tout de suite sans verrou, avec le contenu déjà connu, sinon la réserve hors ligne ;
        // sans contenu, on le dit honnêtement avec « Réessayer ». N'avertit l'appelant (démarrage à distance) que si même la séance libre est impossible.
        async Task OpenFallbackAsync(string why, Exception? error)
        {
            if (fallbackDone) return;
            fallbackDone = true;
            _state.MarkHandled(session.Id, DateTimeOffset.Now);
            var known = _state.LoadResumable() is { } r && r.Session.Id == session.Id ? r.ExerciseUrl : resumeExerciseUrl;
            var plan = SessionFallback.Decide(known, _state.LoadReserveExercise(), DateTimeOffset.Now, hardEnd - ServerNow(), ReserveMaxAge);
            _state.ClearResumable();
            switch (plan.Kind)
            {
                case FallbackKind.OpenKnown or FallbackKind.OpenReserve:
                    await FreeInsteadAsync(why, plan.Url);
                    break;
                case FallbackKind.Ended:
                    Log.Info($"Session {session.Id} : {why} — le temps est écoulé.");
                    break;
                default:
                    Log.Warn($"Session {session.Id} : {why} — aucun contenu, proposition de réessayer.");
                    if (onFailed is not null) onFailed(error ?? new InvalidOperationException("Nemo ne répond pas."));
                    else _tray.NotifyActionable("Nemo", "Nemo ne répond pas. Clique pour réessayer.", () => _ = RunFreeWindowAsync(BuildReason.FreeNormal, null, subject));
                    break;
            }
        }
        if (!_state.SessionLockOptIn)
        {
            await FreeInsteadAsync("verrou facultatif éteint", resumeExerciseUrl);
            return;
        }
        _starting = true;
        var leaseHeld = false; // bail du verrou unique (téléphone + PC) obtenu : à rendre à la fin
        CancellationTokenSource? heartbeat = null; // signe de vie au serveur pendant le verrou (revue sécurité tour 3, M5)
        var lockRan = false; // le verrou a-t-il DÉJÀ tourné jusqu'au bout ? Une exception après ne veut pas dire « démarrage impossible »
        try
        {
            var planned = _plan?.AllSessions.Any(s => s.Id == session.Id) == true;
            // « Bloqué = travail » : sans séance jouable, pas de verrou (voir LockGate).
            var found = await FindPlayableAsync(session, resumeExerciseUrl, planned, subject);
            if (found.Done)
            {
                _state.MarkHandled(session.Id, DateTimeOffset.Now);
                return;
            }
            // La séance du créneau déjà finie (faite avant l'heure) : ni verrou, ni bilan rouvert.
            if (onStarted is null && onFailed is null && await AlreadyDoneAsync(session, found.Url)) return;
            if (LockGate.AtSlot(found.Url is not null, session.EndsAt - ServerNow()) != GateStep.Lock)
            {
                if (WaitForSession(session, subject, manual)) onWaiting?.Invoke();
                else if (manual) onFailed?.Invoke(new InvalidOperationException("Aucune séance prête."));
                return;
            }
            resumeExerciseUrl = found.Url!;
            _waiting = null;
            _customizedForSession.Remove(session.Id);
            // La préparation d'un autre créneau continue ; celle de celui-ci n'a plus d'objet.
            if (_pendingBuildSession?.Id == session.Id)
            {
                _pendingBuildSession = null;
                _pendingBuild = null;
                _pendingBuildCts?.Cancel();
            }

            var reserve = _state.LoadReserveExercise();
            var reserveUrl = reserve is not null && DateTimeOffset.Now - reserve.CachedAt < ReserveMaxAge ? reserve.ExerciseUrl : null;

            var lockClock = new LockClock(ServerNow());
            var lockSession = new LockSession(session, lockClock.Now, _lockMaxDuration);
            // Aucun verrou sans bail explicite et échéance utilisable. La réponse peut raccourcir la fin demandée.
            var lease = await LockLease.AcquireAsync(_api, session.Id, _state.DeviceId, lockSession.EndsAt);
            leaseHeld = lease.Acquired;
            if (!lease.ShouldLock || !lockSession.ApplyLease(lease.Until, lockClock.Now))
            {
                fallbackDone = true;
                await FreeInsteadAsync((lease.ShouldLock ? "bail déjà échu" : lease.DeniedMessage) + (lease.Detail is { } detail ? $" ({detail})" : ""), resumeExerciseUrl);
                return;
            }
            if (!_state.SessionLockOptIn || !await LockHeartbeat.SendAsync(_api, session.Id, _state.DeviceId)
                || !_state.SessionLockOptIn || lockClock.Now >= lockSession.EndsAt)
            {
                fallbackDone = true;
                await FreeInsteadAsync("verrou indisponible ou désactivé", resumeExerciseUrl);
                return;
            }
            hardEnd = lockSession.EndsAt;
            _activeSharedLockSession = lockSession; // voir PcSyncAsync : permet à un AUTRE PC de nous libérer depuis l'extérieur
            _activeLockClock = lockClock;
            heartbeat = new CancellationTokenSource();
            var authorityLost = false;
            async Task WatchHeartbeatAsync(CancellationToken token)
            {
                if (!await LockHeartbeat.RunAsync(_api, session.Id, _state.DeviceId, token) && !token.IsCancellationRequested)
                    authorityLost = true;
            }
            _ = WatchHeartbeatAsync(heartbeat.Token);
            announced = onStarted is not null;
            if (onStarted is not null) onStarted(lockSession);
            else if (!WarnedJustNow(session.Id)) _tray.Notify("Séance de révision", $"PC bloqué jusqu'à {lockSession.EndsAt.ToLocalTime():HH:mm}.");
            var end = await _lock.RunAsync(lockSession, resumeExerciseUrl,
                url => OnExerciseReady(session with { EndsAt = lockSession.EndsAt }, url), _devEscape,
                reserveUrl,
                exerciseServerUrl: _config.ServerUrl,
                // Séance jouée connectée : le serveur ne confirme la fin d'une séance de créneau que dans ce cas (nemo-https, tour 3, C2).
                exerciseSignInToken: _config.Token,
                onExerciseLink: OpenLinkedExercise,
                onHomeRequested: () => _tray.OnOpenHome?.Invoke(),
                // Pause d'urgence = sortie d'urgence du profil (comme sur Android) ; même clé que le mode concentration n'est pas
                // nécessaire : le serveur rend idempotent un double appel (appareil, session) dans les 10 s.
                requestPause: now => EmergencyExits.UseAsync(_api, _state, _state.DeviceId, $"{session.Id}@{now:yyyyMMddHHmm}", now),
                pausesRemaining: () => EmergencyExits.RemainingAsync(_api, _state, DateTimeOffset.Now),
                checkStatus: id => SessionStatuses.GetAsync(_api, id),
                clock: lockClock,
                lockAuthorized: () => !authorityLost && _state.SessionLockOptIn,
                onReleased: () => heartbeat.Cancel(), subject: subject);
            lockRan = true;

            // Page impossible à afficher (WebView2) : plus de nouvel essai sous verrou, la séance s'ouvre sans verrou tout de suite.
            if (end == LockEnd.Failed)
            {
                await OpenFallbackAsync("page inaccessible sous verrou", null);
                return;
            }
            _state.MarkHandled(session.Id, DateTimeOffset.Now);
            _state.ClearResumable();
            if (end == LockEnd.AuthorityLost && !_lock.ResultsShown)
            {
                // Verrou tombé avant que l'exercice ne s'affiche : la séance continue, libre, sur le temps qui reste.
                var left = lockSession.EndsAt - lockClock.Now;
                if (left > TimeSpan.FromMinutes(1))
                {
                    _tray.Notify("Nemo", "Verrou levé : ta séance continue.");
                    await RunFreeWindowAsync(BuildReason.FreeNormal, resumeExerciseUrl, subject, SessionDuration.Clamp((int)Math.Ceiling(left.TotalMinutes)), onFailed: onFailed,
                        notAfter: ServerNow() + left);
                }
            }
            else _tray.Notify(
                end == LockEnd.Completed ? "Séance terminée" : "PC déverrouillé",
                end switch
                {
                    LockEnd.Completed => NextSessionText(),
                    LockEnd.Failed => "La page de révision était inaccessible.",
                    LockEnd.AuthorityLost => "Verrou levé : ta séance continue.",
                    _ => "Fin du créneau."
                });
            // Séance menée jusqu'au bout : la page de fin reste affichée, rien ne s'ouvre tout seul (ni Claude ni ChatGPT) ;
            // « Retour à… » reste un clic de l'élève.
            if (end == LockEnd.Completed)
            {
                // Verrou partagé (voir pcLink.js) : les AUTRES PC encore verrouillés sur cette même session se
                // libèrent à leur prochain sync — sans effet si aucun verrou partagé n'existait pour elle.
                _ = CompleteSharedLockAsync(session.Id);
                // Créneau partagé (téléphone compris) : faite ici = faite partout, les autres appareils ne la génèrent plus et se débloquent.
                _ = Slots.DoneAsync(_api, session.Id, _state.DeviceId, _lock.CompletedExerciseId);
            }
            _ = RefreshPlanAsync();
        }
        catch (Exception ex)
        {
            Log.Error($"Session {session.Id} : démarrage sous verrou impossible", ex);
            // Après un verrou déjà passé, rien à rouvrir ; avant ou pendant la pose, la séance s'ouvre sans verrou.
            if (!lockRan && fallbackDone)
                _tray.Notify("Nemo", UserMessage.Sentence("Impossible d'ouvrir la séance", ex)); // la séance libre elle-même a échoué : seul cas où l'on prévient
            else if (!lockRan)
            {
                try { await OpenFallbackAsync("exception avant ou pendant la pose du verrou", ex); }
                catch (Exception inner) { Log.Error($"Session {session.Id} : même la séance libre est impossible", inner); onFailed?.Invoke(inner); }
            }
        }
        finally
        {
            _starting = false;
            _activeSharedLockSession = null;
            _activeLockClock = null;
            heartbeat?.Cancel();
            heartbeat?.Dispose();
            if (leaseHeld) _ = LockLease.ReleaseAsync(_api, session.Id, _state.DeviceId); // fin, sortie ou abandon : on rend le bail
        }
    }

    /// <summary>Cette séance est finie et le serveur la compte pour ce créneau (sa règle de durée comprise) : le créneau est fait partout.</summary>
    private async Task<bool> AlreadyDoneAsync(PlanSession session, string? exerciseUrl)
    {
        if (SessionStatusPolicy.ExerciseIdOf(exerciseUrl) is not { } id) return false;
        if ((await SessionStatuses.GetAsync(_api, id))?.Confirmed != true) return false;
        if (!Slots.ConfirmedDone(await Slots.DoneAsync(_api, session.Id, _state.DeviceId, id))) return false;
        Log.Info($"Session {session.Id} : sa séance est déjà finie — pas de verrou.");
        _state.MarkHandled(session.Id, DateTimeOffset.Now);
        _state.ClearResumable();
        return true;
    }

    /// <summary>Borne absolue d'une construction en arrière-plan (silencieuse) : sans ça, une conversation Claude
    /// qui ne répond jamais laisserait une tâche tourner indéfiniment en mémoire.</summary>
    private static readonly TimeSpan BackgroundBuildTimeout = TimeSpan.FromMinutes(20);

    /// <summary>Une réserve hors ligne plus vieille que ça n'est plus utilisée (cartes probablement plus dues
    /// telles quelles) : mieux vaut alors abandonner le verrou que montrer un contenu trop périmé.</summary>
    private static readonly TimeSpan ReserveMaxAge = TimeSpan.FromDays(7);

    /// <summary>La séance jouable de ce créneau, maintenant (voir <see cref="LockGate.Playable"/>). <c>Done</c> : déjà faite ailleurs.</summary>
    private async Task<(string? Url, bool Done)> FindPlayableAsync(PlanSession session, string? resume, bool planned, string? subject)
    {
        string? slot = null;
        if (resume is null && planned)
        {
            var state = await Slots.GetAsync(_api, session.Id, _state.DeviceId);
            if (state is null) _causes[session.Id] = "serveur Nemo injoignable";
            var action = SlotPolicy.Decide(state);
            if (action.Kind == SlotActionKind.Skip) return (null, true);
            slot = action.Url;
        }
        var prepared = _customizedForSession.GetValueOrDefault(session.Id) ?? PreparePolicy.ReadyUrl(_state.LoadPrepared(), session.Id);
        // Une matière demandée ou « Recommencer » : seulement une séance faite pour elle.
        var fresh = subject is not null || session.Id.StartsWith("fresh-", StringComparison.Ordinal);
        var unfinished = fresh || resume is not null || slot is not null || prepared is not null ? null : await UnfinishedSessionUrlAsync(CancellationToken.None);
        var reserve = fresh ? null : _state.LoadReserveExercise();
        var played = false;
        if (resume is null && slot is null && prepared is null && unfinished is null && SessionStatusPolicy.ExerciseIdOf(reserve?.ExerciseUrl) is { } id)
            played = (await SessionStatuses.GetAsync(_api, id))?.SinceCompletedMs is not null;
        return (LockGate.Playable(resume, slot, prepared, unfinished, reserve, played, DateTimeOffset.Now, ReserveMaxAge), false);
    }

    private string Cause(string sessionId) =>
        _pendingBuildSession?.Id == sessionId && _pendingBuild is { IsCompleted: false } ? "génération en cours"
        : _causes.GetValueOrDefault(sessionId) ?? "aucune séance côté serveur";

    /// <summary>Pas de séance à l'heure : PC libre, la préparation continue, on redemande à chaque tour.</summary>
    private bool WaitForSession(PlanSession session, string? subject, bool manual)
    {
        if (_waiting?.Session.Id == session.Id) return true;
        var slot = $"Créneau {session.Id} ({session.StartsAt.ToLocalTime():HH:mm}–{session.EndsAt.ToLocalTime():HH:mm})";
        if (LockGate.AtSlot(false, session.EndsAt - ServerNow()) == GateStep.GiveUp)
        {
            Log.Warn($"{slot} : passé sans séance, trop peu de temps restant — cause : {Cause(session.Id)}.");
            _state.MarkHandled(session.Id, DateTimeOffset.Now);
            return false;
        }
        _waiting = new Waiting(session, subject, manual);
        Log.Warn($"{slot} : séance pas prête à l'heure, PC libre — cause : {Cause(session.Id)}.");
        _tray.Notify("Séance en préparation", "PC libre en attendant.");
        StartBackgroundPreWarm(session, subject);
        return true;
    }

    private async Task GateTickAsync()
    {
        if (_waiting is not { } waiting || _lock.IsLocked || _starting || _launching) return;
        var session = waiting.Session;
        // Verrou éteint ou suspendu, créneau traité ou retiré du planning : on n'attend plus.
        var removed = !session.Id.StartsWith("fresh-", StringComparison.Ordinal) && _plan is { Reliable: true } && !_plan.AllSessions.Any(s => s.Id == session.Id);
        if (!waiting.Manual && (removed || _state.Handled.Contains(session.Id) || !_schedulerOptions.CanLock(ServerNow())))
        {
            _waiting = null;
            return;
        }
        _launching = true;
        try
        {
            var planned = _plan?.AllSessions.Any(s => s.Id == session.Id) == true;
            if (waiting.Url is null && session.EndsAt > ServerNow())
            {
                var found = await FindPlayableAsync(session, null, planned, waiting.Subject);
                if (!ReferenceEquals(_waiting, waiting)) return;
                if (found.Done)
                {
                    _waiting = null;
                    _state.MarkHandled(session.Id, DateTimeOffset.Now);
                    return;
                }
                waiting.Url = found.Url;
            }
            switch (LockGate.Waiting(waiting.Url is not null, waiting.NoticeAt, ServerNow(), session.EndsAt))
            {
                case GateStep.Announce:
                    waiting.NoticeAt = ServerNow();
                    _warnShown[session.Id] = DateTimeOffset.Now;
                    Log.Warn($"Créneau {session.Id} : séance arrivée à {DateTime.Now:HH:mm}, blocage dans une minute.");
                    _tray.Notify("Séance prête", "Blocage dans 1 minute.");
                    var notice = new DispatcherTimer { Interval = LockGate.Notice };
                    notice.Tick += (_, _) => { notice.Stop(); _ = Guarded(GateTickAsync, "Fin du préavis"); };
                    notice.Start();
                    break;
                case GateStep.GiveUp:
                    _waiting = null;
                    _state.MarkHandled(session.Id, DateTimeOffset.Now);
                    Log.Warn($"Créneau {session.Id} : passé sans séance — cause : {(waiting.Url is null ? Cause(session.Id) : "séance arrivée trop tard")}.");
                    if (_pendingBuildSession?.Id == session.Id)
                    {
                        _pendingBuildSession = null;
                        _pendingBuild = null;
                        _pendingBuildCts?.Cancel();
                    }
                    break;
                case GateStep.Lock:
                    _launching = false;
                    _waiting = null; // avant l'appel : jamais relancé en boucle, quoi qu'il arrive ensuite
                    await BeginSessionAsync(session, resumeExerciseUrl: waiting.Url, subject: waiting.Subject, manual: waiting.Manual);
                    break;
                default:
                    if (waiting.Url is null && (_pendingBuild is null or { IsCompleted: true })
                        && PreparePolicy.ShouldPrepare(session, _state.LoadPrepared(), DateTimeOffset.Now))
                        StartBackgroundPreWarm(session, waiting.Subject);
                    break;
            }
        }
        finally
        {
            _launching = false;
        }
    }

    /// <summary>La séance du prochain créneau, préparée dès que possible et sans rien montrer (voir <see cref="PreparePolicy"/>).</summary>
    private void PrepareNextSession(DateTimeOffset now)
    {
        if (_lock.IsLocked || _starting || _launching || _waiting is not null || _pendingBuild is { IsCompleted: false }) return;
        if (PreparePolicy.Target(_plan, _planObtainedAt, now, _state.Handled, _schedulerOptions) is { } target
            && target.Id != _customizing && !_customizedForSession.ContainsKey(target.Id) // l'élève la précise lui-même : pas une seconde
            && PreparePolicy.ShouldPrepare(target, _state.LoadPrepared(), DateTimeOffset.Now))
            StartBackgroundPreWarm(target);
    }

    private void StartBackgroundPreWarm(PlanSession session, string? subject = null)
    {
        if (_pendingBuildSession?.Id == session.Id && _pendingBuild is { } running && (!running.IsCompleted || running is { IsCompletedSuccessfully: true, Result: not null })) return;
        if (PreparePolicy.ReadyUrl(_state.LoadPrepared(), session.Id) is not null) return; // déjà prête (même après un redémarrage)
        _pendingBuildCts?.Cancel();

        _ledger.Upsert(new LedgerEntry(LedgerId(session), "scheduled", session.Id, session.Minutes, DateTimeOffset.Now, LedgerState.Running), DateTimeOffset.Now);
        var cts = new CancellationTokenSource(BackgroundBuildTimeout);
        _pendingBuildCts = cts;
        _pendingBuildSession = session;
        var build = PreWarmForSlotAsync(session, subject, cts.Token);
        _pendingBuild = build;
        // Toute fin (lien repris d'un autre appareil, créneau déjà fait, annulation, panne) referme la ligne du journal : aucune génération « en cours » ne reste d'une génération finie.
        _ = build.ContinueWith(t =>
        {
            // Une exception imprévue compte comme un échec : sinon elle relançait une préparation à chaque tick (15 s).
            if (t.IsFaulted)
            {
                Log.Warn($"Session {session.Id} : préparation interrompue : {t.Exception!.GetBaseException().Message}");
                _state.SavePrepared(PreparePolicy.Failed(session.Id, _state.LoadPrepared(), DateTimeOffset.Now));
            }
            CloseLedgerEntry(session, t.IsCompletedSuccessfully ? t.Result : null);
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// La préparation d'un créneau, coordonnée avec les AUTRES appareils (téléphone compris, voir <see cref="SlotPolicy"/>) : ce PC
    /// réclame le créneau ; « builder » = il reprend une séance pas finie, sinon il en génère une (signe de vie toutes les 45 s, puis lien
    /// publié ou main rendue) ; lien prêt = il le prend ; déjà faite = rien (créneau traité). Longtemps d'avance, un autre appareil qui
    /// génère ou un serveur muet = on repasse plus tard, jamais une seconde génération.
    /// </summary>
    private async Task<string?> PreWarmForSlotAsync(PlanSession session, string? subject, CancellationToken ct)
    {
        var waitStart = DateTimeOffset.Now;
        var waiting = false;
        var waitingServer = false;
        var planned = _plan?.AllSessions.Any(s => s.Id == session.Id) == true;
        string? Ready(string url)
        {
            _causes.Remove(session.Id);
            // Gardée hors ligne tout de suite (pas sous verrou : le verrou la charge lui-même).
            if (!_lock.IsLocked && !_starting) _ = Guarded(async () => { await CacheOfflineAsync(url); }, "Mise en cache de la séance");
            _state.SavePrepared(new PreparedSession(session.Id, url));
            _ledger.Upsert(new LedgerEntry(LedgerId(session), "scheduled", session.Id, session.Minutes, DateTimeOffset.Now, LedgerState.Published, url), DateTimeOffset.Now);
            return url;
        }
        while (!ct.IsCancellationRequested)
        {
            // D'abord lire : le serveur prépare les séances à l'avance. Réclamer le créneau l'empêcherait d'écrire la sienne.
            var state = planned ? await Slots.GetAsync(_api, session.Id, _state.DeviceId) : null;
            var action = SlotPolicy.Decide(state);
            if (planned && action.Kind is not (SlotActionKind.Open or SlotActionKind.Skip))
            {
                // Le serveur écrit la séance quand il le peut : on le lui demande, et ce PC n'en écrit une que s'il ne le peut pas.
                var server = await Slots.PrepareAsync(_api, session.Id);
                if (ct.IsCancellationRequested) return null;
                if (server is { Ready: true, ExerciseUrl: { Length: > 0 } serverUrl })
                {
                    Log.Info($"Session {session.Id} : préparée par le serveur, pas de génération ici.");
                    return Ready(serverUrl);
                }
                if (SlotPolicy.ServerWrites(server, ServerNow() >= session.StartsAt) && !SlotPolicy.WaitedTooLong(waitStart, DateTimeOffset.Now))
                {
                    _causes[session.Id] = "le serveur la prépare encore";
                    if (!waitingServer) Log.Info($"Session {session.Id} : le serveur la prépare, pas de génération ici.");
                    waitingServer = true;
                    if (LockGate.Preparation(false, session.StartsAt, ServerNow()) == PrepStep.Defer)
                    {
                        _state.SavePrepared(PreparePolicy.Deferred(session.Id, _state.LoadPrepared(), DateTimeOffset.Now));
                        return null;
                    }
                    try { await Task.Delay(SlotPolicy.PreparePoll, ct); } catch (OperationCanceledException) { return null; }
                    continue;
                }
                if (LockGate.Preparation(false, session.StartsAt, ServerNow()) == PrepStep.Defer)
                {
                    _causes[session.Id] = state is null ? "serveur Nemo injoignable" : "aucune séance côté serveur";
                    _state.SavePrepared(PreparePolicy.Deferred(session.Id, _state.LoadPrepared(), DateTimeOffset.Now));
                    return null;
                }
                state = await Slots.ClaimAsync(_api, session.Id, _state.DeviceId, session.EndsAt);
                action = SlotPolicy.Decide(state);
            }
            if (action.Kind == SlotActionKind.Open)
            {
                Log.Info($"Session {session.Id} : déjà préparée (serveur ou autre appareil) — reprise ici, pas de nouvelle génération.");
                return Ready(action.Url!);
            }
            if (action.Kind == SlotActionKind.Skip)
            {
                Log.Info($"Session {session.Id} : déjà faite sur un appareil — rien à préparer, pas de verrou.");
                _state.MarkHandled(session.Id, DateTimeOffset.Now);
                return null;
            }
            var early = session.StartsAt - ServerNow() > _schedulerOptions.WarnLead;
            if (early && planned && (state is null || action.Kind == SlotActionKind.Wait))
            {
                _causes[session.Id] = state is null ? "serveur Nemo injoignable" : "un autre appareil la prépare";
                _state.SavePrepared(PreparePolicy.Deferred(session.Id, _state.LoadPrepared(), DateTimeOffset.Now));
                return null;
            }
            if (action.Kind == SlotActionKind.Wait && !SlotPolicy.WaitedTooLong(waitStart, DateTimeOffset.Now))
            {
                if (!waiting) Log.Info($"Session {session.Id} : {SlotPolicy.DeviceLabel(action.Device)} la prépare déjà — on attend son lien.");
                waiting = true;
                _causes[session.Id] = $"{SlotPolicy.DeviceLabel(action.Device)} la prépare encore";
                try { await Task.Delay(SlotPolicy.WaitPoll, ct); } catch (OperationCanceledException) { return null; }
                continue;
            }
            if (waiting) Log.Info($"Session {session.Id} : plus de nouvelles de l'autre appareil — la session se prépare ici.");
            var builder = state?.Role == "builder";
            var url = subject is null && !session.Id.StartsWith("fresh-", StringComparison.Ordinal) ? await UnfinishedSessionUrlAsync(ct) : null;
            var background = new BackgroundBuilder();
            if (url is not null) Log.Info($"Session {session.Id} : séance pas finie reprise, pas de nouvelle génération.");
            else
            {
                using var beat = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (builder) _ = SlotHeartbeatAsync(session.Id, beat.Token);
                url = await background.BuildAsync(BuildReason.Scheduled, session.Minutes, session.EndsAt,
                    planned ? (since, onStatus, token) => WaitForSlotOrBuiltAsync(session.Id, since, onStatus, token) : WaitForBuiltExerciseAsync,
                    ct, subject, slot: planned ? session.Id : null, title: $"Séance de {session.StartsAt.ToLocalTime():HH:mm}");
                beat.Cancel();
            }
            if (url is not null) Ready(url);
            else
            {
                // Annulée parce qu'autre chose a pris la main : pas un échec. Sinon (panne, ou trop longue) : nouvel essai plus tard.
                var dropped = ct.IsCancellationRequested && _pendingBuildSession?.Id != session.Id;
                if (!dropped) _causes[session.Id] = "génération en échec : " + Clip(background.LastFailure?.Detail ?? "aucune séance publiée", 200);
                if (!dropped) _state.SavePrepared(PreparePolicy.Failed(session.Id, _state.LoadPrepared(), DateTimeOffset.Now));
                if (!dropped) Log.Warn($"Session {session.Id} : préparation sans résultat ({background.LastFailure?.Detail ?? "aucune séance publiée"}).");
                _ledger.Upsert(new LedgerEntry(LedgerId(session), "scheduled", session.Id, session.Minutes, DateTimeOffset.Now,
                    dropped ? LedgerState.Abandoned : LedgerState.Failed, Error: background.LastFailure?.Detail), DateTimeOffset.Now);
            }
            if (builder)
            {
                if (url is not null) await Slots.PublishAsync(_api, session.Id, _state.DeviceId, url);
                else await Slots.ReleaseAsync(_api, session.Id, _state.DeviceId);
            }
            return url;
        }
        return null;
    }

    private async Task<string?> UnfinishedSessionUrlAsync(CancellationToken ct)
    {
        try
        {
            var url = await _api.GetUnfinishedSessionUrlAsync(ct);
            // La réserve hors ligne (notions dues, sans IA) n'est pas une séance à reprendre.
            return ExerciseLink.IsTrusted(url, _config.ServerUrl) && url != _state.LoadReserveExercise()?.ExerciseUrl ? url : null;
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException)
        {
            return null;
        }
    }

    private static string LedgerId(PlanSession session) => "pw-" + session.Id;

    private void CloseLedgerEntry(PlanSession session, string? url)
    {
        try
        {
            if (_ledger.Entries.FirstOrDefault(e => e.Id == LedgerId(session)) is not { State: LedgerState.Running } entry) return;
            _ledger.Upsert(entry with { State = url is null ? LedgerState.Abandoned : LedgerState.Published, Url = url }, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            Log.Warn("Journal des générations : " + ex.Message);
        }
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    /// <summary>Ouvre une séance déjà préparée (lien lu dans la réponse du serveur) dans une fenêtre ordinaire, sans verrou : le bouton « Ouvrir ma séance » de l'accueil et le clic sur la notification « prête ».</summary>
    public void OpenReadySession(string url)
    {
        if (_lock.IsLocked) { _tray.Notify("Nemo", "Termine la révision en cours avant d'ouvrir une autre séance."); return; }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.Equals(uri.Host, new Uri(_config.ServerUrl).Host, StringComparison.OrdinalIgnoreCase))
        {
            Log.Warn("Séance prête ignorée : lien hors du serveur Nemo.");
            return;
        }
        _ = RunFreeWindowAsync(BuildReason.FreeNormal, url);
    }

    /// <summary>
    /// Après une fermeture de l'app en pleine pré-construction : relance celle d'un créneau encore à venir (elle réclame d'abord le créneau, le serveur dit si la séance
    /// a eu le temps d'être publiée : jamais de doublon) ; classe le reste « abandonné » (voir <see cref="GenerationResume"/>).
    /// </summary>
    private void ResumeInterruptedGenerations()
    {
        if (_plan is null || _lock.IsLocked || _starting) return;
        var now = DateTimeOffset.Now;
        var plan = GenerationResume.Decide(_ledger.Entries, _plan.AllSessions, _state.Handled, now);
        foreach (var entry in plan.Expire) _ledger.Upsert(entry with { State = LedgerState.Abandoned }, now);
        foreach (var session in plan.Resume)
        {
            Log.Info($"Session {session.Id} : pré-construction interrompue par la fermeture de l'app, reprise.");
            _ledger.Upsert(new LedgerEntry(LedgerId(session), "scheduled", session.Id, session.Minutes, now, LedgerState.Running), now);
            StartBackgroundPreWarm(session);
        }
    }

    /// <summary>Aucune IA connectée (les séances passent par le site, qui peut échouer sans bruit) ou le fournisseur choisi n'est plus connecté : une notification par jour, qui mène aux réglages.</summary>
    private void MaybeAdviseAiSetup()
    {
        if (_lock.IsLocked || _starting || PrefsState.QuietNow()) return;
        if (AiRuntime.Advice() is not { } advice) return;
        var now = DateTimeOffset.Now;
        if (!NativePolicy.ShouldAdviseToday(_ledger.LastAdvice, now)) return;
        _ledger.SaveAdvice(now.ToString("yyyy-MM-dd"));
        Log.Warn($"IA : {advice.Title} — {advice.Text}");
        _tray.NotifyActionable(advice.Title, Clip(advice.Text, 250), () => _tray.OnOpenSection?.Invoke("Réglages:ia"));
    }

    /// <summary>La ligne d'état de la génération pour l'icône de la barre des tâches (vide = rien à dire).</summary>
    public string GenerationStatusText()
    {
        if (GenerationStatusHub.Shared.Current is not { } run) return "";
        return run.IsRunning || run.Stage == GenerationStage.Ready ? GenerationStatusHub.Line(run, DateTimeOffset.Now) : "⚠ " + (run.Failure?.Brief is { Length: > 0 } brief ? $"La séance n'a pas pu être préparée : {brief}" : "La séance n'a pas pu être préparée");
    }

    private void OnGenerationStatusChanged() => _dispatcher?.BeginInvoke(() => _tray.RefreshGenerationTooltip(GenerationStatusText()));

    /// <summary>Le signe de vie du builder : re-réclame le créneau toutes les 45 s (le serveur donne la main à un autre après 150 s de silence).</summary>
    private async Task SlotHeartbeatAsync(string sessionId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(SlotPolicy.BeatInterval, ct); } catch (OperationCanceledException) { return; }
            await Slots.ClaimAsync(_api, sessionId, _state.DeviceId);
        }
    }

    /// <summary>
    /// Attend la session construite POUR CE CRÉNEAU : le lien du créneau partagé dès qu'il existe (le serveur le rattache tout seul quand
    /// Claude publie avec slot), sinon le dernier exercice publié comme avant (<see cref="WaitForBuiltExerciseAsync"/>). Évite de prendre
    /// la session qu'un autre appareil vient de publier pour autre chose.
    /// </summary>
    private async Task<string?> WaitForSlotOrBuiltAsync(string sessionId, DateTimeOffset since, Action<string?> onStatus, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var recent = WaitForBuiltExerciseAsync(since, onStatus, linked.Token);
        while (!ct.IsCancellationRequested && !recent.IsCompleted)
        {
            if ((await Slots.GetAsync(_api, sessionId, _state.DeviceId))?.ExerciseUrl is { Length: > 0 } url)
            {
                linked.Cancel();
                return url;
            }
            await Task.WhenAny(recent, Task.Delay(PollInterval, ct).ContinueWith(_ => { }, TaskScheduler.Default));
        }
        return await recent;
    }

    /// <summary>
    /// Notification de pré-construction cliquée : ouvre Claude au premier plan (fenêtre ordinaire, pas de verrou)
    /// pour ajouter des précisions avant l'heure. Une construction silencieuse encore en cours pour CETTE session est
    /// arrêtée (la nouvelle la remplace) ; déjà finie, sa séance est gardée en réserve pour une autre session du jour.
    /// </summary>
    private async Task CustomizeUpcomingSessionAsync(PlanSession session)
    {
        var assistant = AssistantSite.Current;
        var replaced = false;
        if (_pendingBuildSession?.Id == session.Id && _pendingBuild is { IsCompleted: false })
        {
            // Encore en cours : elle s'arrête, la séance avec précisions la remplace (avant : deux séances écrites pour un créneau).
            _pendingBuildCts?.Cancel();
            _pendingBuildSession = null;
            _pendingBuild = null;
            replaced = true;
        }
        else if (_pendingBuildSession?.Id == session.Id)
        {
            _pendingBuildSession = null;
            _pendingBuild = null;
        }

        _customizing = session.Id;
        var window = new LockWindow(locked: false, "Nemo — séance de révision") { AllowClose = true };
        EnableAssistantExerciseLinks(window);
        var cts = new CancellationTokenSource();
        window.Closed += (_, _) => { cts.Cancel(); if (_customizing == session.Id) _customizing = null; };
        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync(assistant.Host);
            var since = DateTimeOffset.Now;
            window.Navigate(assistant.NewChatUrl);
            var prompt = ClaudeBuildPrompt.BuildPromptText(BuildReason.Scheduled, session.Minutes, session.EndsAt, slot: replaced ? session.Id : null);
            var pick = ModelSettings.PickFor(assistant, background: false);
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(assistant.Adapt(prompt), pick));
            ModelSettings.ReportLater(window, pick, "personnalisation");

            var url = await window.WaitForExerciseAsync(_config.ServerUrl, since, _ => { }, WaitForBuiltExerciseAsync, cts.Token);
            if (cts.IsCancellationRequested || url is null) return;
            _customizedForSession[session.Id] = url;
            window.SetAllowedHost(new Uri(url).Host);
            window.Navigate(url);
            _tray.Notify("Nemo", "Séance personnalisée prête — elle se lancera à l'heure prévue.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error("Personnalisation de la session impossible", ex);
            _tray.Notify("Nemo", UserMessage.Sentence("Impossible de personnaliser la séance", ex));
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
        // `since` vient de l'horloge de ce PC, mais le serveur date ses publications avec la sienne : sans ce décalage, un PC en avance ne
        // voyait jamais la session, et un PC en retard prenait une session plus ancienne (celle d'un autre créneau ou appareil).
        var serverSince = RecentExercisePolicy.ToServerTime(since, _serverOffset);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var recent = RecentExercisePolicy.PublishedSince(await _api.GetRecentExercisesAsync(serverSince, ct), serverSince);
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
                onStatus(UserMessage.From(ex));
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
    private void OnExerciseReady(PlanSession session, string exerciseUrl)
    {
        GenerationStatusHub.Shared.ClearFailed(); // la séance est là (par un autre chemin que l'échec affiché) : plus de ligne d'échec à l'accueil
        _state.SaveResumable(new ResumableSession(session, exerciseUrl, LockNow(), _config.ServerUrl));
        // Verrou partagé (voir pcLink.js) : que CE PC en soit le leader (construction normale) ou qu'il vienne
        // d'être promu (le précédent a disparu sans publier), les follower éventuels doivent connaître cette URL.
        // Sans effet si aucun verrou partagé n'est actif pour cette session (session libre, reprise locale...).
        _ = PublishSharedLockUrlAsync(session.Id, exerciseUrl);
        // Créneau partagé (téléphone compris) : le premier lien publié gagne, les autres appareils ouvrent celui-ci au lieu de générer.
        _ = Slots.PublishAsync(_api, session.Id, _state.DeviceId, exerciseUrl);
    }

    /// <summary>
    /// « Réviser maintenant » : Claude construit une session (comme pour un créneau programmé, voir
    /// <see cref="ClaudeBuildPrompt"/>), mais dans une fenêtre ordinaire, sans aucun verrou — fermable à tout
    /// moment. <paramref name="reason"/> choisit le prompt (session complète / revoir aujourd'hui / approfondir).
    /// Si une session libre récente (&lt; 2 h) a été interrompue (fenêtre fermée par erreur, crash), propose de la
    /// reprendre plutôt que de repartir de zéro.
    /// </summary>
    public async Task StartFreeSessionAsync(BuildReason reason, int minutes = 30, string? subject = null, string? seen = null)
    {
        if (_lock.IsLocked) { _tray.Notify("Nemo", "Termine la révision en cours avant d'ouvrir une autre séance."); return; }
        if (_state.LoadFreeResumable() is { } resumable && resumable.IsFresh(DateTimeOffset.Now))
        {
            // Construite mais pas commencée (aucune réponse) : « en stock », on la propose avant d'en reconstruire une autre.
            var choice = new ResumeChoiceWindow(resumable.Unstarted ? "Une séance déjà préparée t'attend (tu ne l'as pas encore commencée)" : "Ta séance de révision libre en cours", freshLabel: "Nouvelle séance", canResume: resumable.Remaining(DateTimeOffset.Now, minutes) > TimeSpan.Zero);
            _choosing++; // un démarrage se prépare : une demande à distance recevrait « busy »
            try
            {
                choice.ShowDialog();
            }
            finally
            {
                _choosing--;
            }
            if (choice.Choice == ResumeChoice.None) return;
            if (choice.Choice == ResumeChoice.Resume)
            {
                await RunFreeWindowAsync(resumable.Reason, resumable.ExerciseUrl);
                return;
            }
            _state.ClearFreeResumable();
        }
        await RunFreeWindowAsync(reason, resumeUrl: null, subject: subject, minutes: SessionDuration.Clamp(minutes), seen: seen);
    }

    public Task OpenAssistantAsync()
    {
        if (_lock.IsLocked) { _tray.Notify("Nemo", "Termine la révision en cours avant d'ouvrir ton assistant."); return Task.CompletedTask; }
        return RunFreeWindowAsync(BuildReason.FreeNormal, resumeUrl: null, openAssistantOnly: true);
    }

    /// <summary>Cadence du prochain sync : 10 s pendant ou juste avant une séance, 30 s sinon (voir <see cref="SyncSchedule"/>).</summary>
    private TimeSpan NextSyncInterval() => SyncSchedule.Next(DateTimeOffset.Now, _lock.IsLocked || _freeWindows > 0 || _starting, _plan?.AllSessions ?? []);

    public IReadOnlyList<PlanSession> UpcomingSessions => _plan?.AllSessions.Where(s => s.EndsAt > DateTimeOffset.Now).Take(12).ToList() ?? [];

    /// <param name="subject">Matière demandée (session lancée depuis /planning), ajoutée aux prompts de construction.</param>
    /// <param name="minutes">Durée annoncée à Claude dans le prompt.</param>
    /// <param name="onShown">Session lancée à la demande : appelé dès que la fenêtre est affichée et prête (le
    /// serveur en est alors prévenu, voir <see cref="HandleRemoteStartAsync"/>) ; la fenêtre est aussi amenée au
    /// premier plan — l'élève vient de cliquer sur un autre appareil, pas sur ce PC.</param>
    /// <param name="onFailed">Échec de l'ouverture (WebView2…) : l'appelant prévient le serveur.</param>
    private async Task RunFreeWindowAsync(BuildReason reason, string? resumeUrl, string? subject = null, int minutes = 30,
        Action? onShown = null, Action<Exception>? onFailed = null,
        AssistantSite? assistantOverride = null, string? initialConversationUrl = null, bool openAssistantOnly = false, string? seen = null,
        DateTimeOffset? notAfter = null)
    {
        minutes = SessionDuration.Clamp(minutes);
        var assistant = assistantOverride ?? AssistantSite.Current;
        Log.Info($"Session libre ({reason}) : assistant {assistant.Label}.");
        var window = new LockWindow(locked: false, "Nemo — révision", assistant: assistant)
        {
            AllowClose = true, ExerciseServerUrl = _config.ServerUrl
        };
        window.ShowBar();
        window.HomeRequested += () => _tray.OnOpenHome?.Invoke();
        FreeDualScreen.Attach(window, _config.ServerUrl); // double écran hors verrou : au choix de l'élève (bouton « 2 écrans »)
        var cts = new CancellationTokenSource();
        var hasExercise = resumeUrl is not null;
        CancellationTokenSource? currentBuild = null;
        // État « free » du sync : la fenêtre compte tant qu'elle est ouverte. Libérée une seule fois, à la fermeture OU
        // à l'échec de l'ouverture (une fenêtre jamais affichée ne se fermerait jamais : le PC resterait « occupé »).
        _freeWindows++;
        var released = false;
        void Release()
        {
            if (released) return;
            released = true;
            _freeWindows--;
        }
        var timeExpired = false;
        var sessionFinished = false; // résultat final reçu : la fenêtre ne se ferme plus d'elle-même
        var exerciseClock = new System.Diagnostics.Stopwatch();
        var exerciseBudget = TimeSpan.FromMinutes(minutes);
        DateTimeOffset? exerciseDeadline = null;
        var exerciseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        exerciseTimer.Tick += (_, _) =>
        {
            if (exerciseClock.Elapsed < exerciseBudget && DateTimeOffset.Now < exerciseDeadline) return;
            exerciseTimer.Stop();
            timeExpired = true;
            // Séance déjà finie : le bilan reste à l'écran jusqu'à ce que l'élève ferme la fenêtre.
            if (!EndOfSessionPolicy.CloseFreeWindowOnExpiry(sessionFinished)) return;
            _tray.Notify("Séance terminée", "Temps écoulé. Tes réponses sont gardées.");
            window.Close();
        };
        window.Closed += (_, _) => exerciseTimer.Stop();
        var onRestart = () => { }; // réassigné selon la phase (item 3) : relancer la construction, ou Réitérer/Nouvelle série
        string? pendingSitePrompt = null;
        ModelPick? pendingSitePick = null;
        var promptInjected = false;
        void InjectSitePromptWhenReady()
        {
            if (promptInjected || pendingSitePrompt is null || !Uri.TryCreate(window.CurrentUrl, UriKind.Absolute, out var page) || !assistant.Owns(page) || assistant.IsLoginPage(page)) return;
            promptInjected = true;
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(pendingSitePrompt, pendingSitePick));
            if (pendingSitePick is { } pick) ModelSettings.ReportLater(window, pick, "session");
        }
        window.PageLoaded += InjectSitePromptWhenReady;
        window.DocumentStarted += url =>
        {
            // Si la connexion traverse auth.openai.com (ou un fournisseur SSO), le premier document est remplacé.
            // Réarmer le remplissage pour la page ChatGPT à laquelle le login revient.
            if (assistant.IsAuthenticationUrl(url)) promptInjected = false;
        };
        // La conversation Claude qui a construit la session (voir LockController.RememberConversation) : on y revient à la
        // fin, comme le fait déjà le flux verrouillé — jusqu'ici seule la session libre ("Réviser maintenant") ne le faisait
        // pas, l'élève restait sur la page d'exercice terminée sans repasser par Claude.
        string? claudeConversationUrl = initialConversationUrl;
        var currentReason = reason;
        var answered = false;
        var watchingWithoutPrompt = openAssistantOnly;

        void OpenExercise(string url)
        {
            if (cts.IsCancellationRequested) return;
            currentBuild?.Cancel();
            var previous = _state.LoadFreeResumable();
            var sameExercise = previous?.ExerciseUrl == url;
            if (!exerciseClock.IsRunning)
            {
                var now = DateTimeOffset.Now;
                exerciseDeadline = sameExercise && previous!.Deadline is { } savedDeadline ? savedDeadline : now.AddMinutes(minutes);
                exerciseBudget = sameExercise ? previous!.Remaining(now, minutes) : TimeSpan.FromMinutes(minutes);
                // Séance qui continue sans verrou : jamais au-delà de sa fin d'origine (30 minutes au plus, reprise comprise).
                if (notAfter is { } cap)
                {
                    if (exerciseDeadline > cap) exerciseDeadline = cap;
                    if (exerciseBudget > cap - now) exerciseBudget = cap - now;
                }
                if (exerciseBudget <= TimeSpan.Zero)
                {
                    timeExpired = true;
                    _tray.Notify("Séance terminée", "Temps écoulé. Tes réponses sont gardées. Commence une nouvelle séance pour continuer.");
                    window.Close();
                    return;
                }
                if (exerciseBudget > TimeSpan.FromMinutes(minutes)) exerciseBudget = TimeSpan.FromMinutes(minutes);
                exerciseClock.Start();
                exerciseTimer.Start();
            }
            hasExercise = true;
            if (assistant.ConversationUrl(window.CurrentUrl) is { } conversation) claudeConversationUrl = conversation;
            GenerationStatusHub.Shared.ClearFailed();
            _state.SaveFreeResumable(new FreeResumable(currentReason, url, DateTimeOffset.Now, Unstarted: sameExercise ? previous!.Unstarted : true, Deadline: exerciseDeadline));
            answered = false;
            onRestart = () => _ = EnterBuildAsync(currentReason);
            window.PrepareExercise(url);
        }
        window.ExerciseOpenRequested += OpenExercise;
        // La première réponse donnée : la session n'est plus « en stock » (elle se reprend comme une session commencée, 2 h).
        window.AnswerReceived += (_, _) =>
        {
            if (answered || !hasExercise || _state.LoadFreeResumable() is not { } current) return;
            answered = true;
            _state.SaveFreeResumable(current with { SavedAt = DateTimeOffset.Now, Unstarted = false });
        };

        window.Closing += (_, e) =>
        {
            if (timeExpired || hasExercise || watchingWithoutPrompt) return; // exercice mémorisé ou conversation conservée par l'assistant
            if (!ConfirmDialog.Ask(window, "Fermer Nemo ?",
                    $"La construction avec {assistant.Label} est encore en cours : fermer maintenant l'abandonne (tu pourras reprendre au prochain « Réviser maintenant »).",
                    "Fermer", "Rester", destructive: true))
                e.Cancel = true;
        };
        window.Closed += (_, _) =>
        {
            cts.Cancel();
            Release();
        };

        async Task EnterBuildAsync(BuildReason r, bool fillComposer = true, string? conversationUrl = null, string? prefer = null, AssistantSite? forceSite = null)
        {
            currentBuild?.Cancel(); // relancer abandonne uniquement l'attente de la construction précédente
            using var buildCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            currentBuild = buildCts;
            currentReason = r;
            watchingWithoutPrompt = !fillComposer;
            var since = DateTimeOffset.Now;
            hasExercise = false;
            pendingSitePrompt = null;
            pendingSitePick = null;
            promptInjected = false;
            onRestart = () => _ = EnterBuildAsync(r); // "ça n'avance pas, relancer" pendant CETTE construction
            window.SetAllowedHost(assistant.Host);
            var prompt = ClaudeBuildPrompt.BuildPromptText(r, minutes, DateTimeOffset.Now.AddMinutes(minutes), subject, seen);
            if (r is BuildReason.ReviewToday or BuildReason.DeepDive) prompt += $"\n\nDurée visée pour cette séance : environ {minutes} minutes.";

            // Fournisseur natif choisi et prêt : le modèle construit la session sans ouvrir le site de l'assistant. En cas d'échec, repli sur le site.
            using var native = fillComposer && forceSite is null ? NativeBuildRun.TryStart(prompt, background: false, prefer: prefer) : null;
            string? nativeUrl = null;
            if (forceSite is not null && assistant.Id != forceSite.Id) { assistant = forceSite; window.UseAssistant(assistant); }

            // « Changer de fournisseur » : arrête proprement la construction en cours (rien de publié à moitié, pas de doublon), puis relance la même séance avec l'autre.
            var switching = false;
            Action<string> onSwitch = id =>
            {
                if (switching || AiProviders.Find(id) is not { } target) return;
                switching = true;
                _ = SwitchAsync(target);
            };
            async Task SwitchAsync(ProviderInfo target)
            {
                var sinceSwitch = since;
                if (native is not null && await ProviderSwitch.StopAsync(native, () => NativeBuildRun.ProbeAsync(WaitForBuiltExerciseAsync, sinceSwitch)) is { Kind: SwitchKind.AlreadyPublished })
                {
                    switching = false; // la séance existe : le suivi en cours l'ouvre, rien à relancer
                    return;
                }
                if (target.IsNative) await EnterBuildAsync(r, fillComposer, conversationUrl, prefer: target.Id);
                else await EnterBuildAsync(r, fillComposer, conversationUrl, forceSite: target.Id == AiProviders.ChatGptWeb ? AssistantSite.ChatGpt : AssistantSite.Claude);
            }
            window.ProviderSwitchRequested += onSwitch;
            using var switchHook = new PreviewSubscription(() => window.ProviderSwitchRequested -= onSwitch);
            if (native is null) window.SetGenerationSource(() => (assistant.Id == AssistantSite.ChatGpt.Id ? AiProviders.ChatGptWeb : AiProviders.ClaudeWeb, assistant.Label));
            if (native is not null)
            {
                window.RestrictNavigation = true;
                var ticket = window.ShowGenerationWaiting();
                window.SetGenerationSource(() => (native.ProviderId, native.ShortLabel));
                native.PreviewChanged += text => window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => window.PreviewGeneration(ticket, text));
                Action connectAccount = () => AiSettingsUi.ConnectAnotherAccount(window);
                window.ConnectAccountRequested += connectAccount;
                using var nativeProgress = new BuildProgressNotice((text, retry) => window.ShowNotice(text, retry, false), label: native.ProviderLabel);
                using var linked = native.LinkTo(buildCts.Token);
                try
                {
                    nativeUrl = await window.WaitForExerciseAsync(_config.ServerUrl, since, nativeProgress.ReportStatus, native.OrPublished(WaitForBuiltExerciseAsync), linked.Token);
                }
                catch (OperationCanceledException)
                {
                    if (buildCts.IsCancellationRequested) return;
                }
                finally
                {
                    window.ConnectAccountRequested -= connectAccount;
                    if (ReferenceEquals(currentBuild, buildCts) && nativeUrl is not null) currentBuild = null;
                }
                if (buildCts.IsCancellationRequested) return;
                if (nativeUrl is null)
                {
                    Log.Warn("Construction native sans résultat : repli sur le site de l'assistant.");
                    window.HideGenerationWaiting();
                    // Repli par le site : toujours Claude (le connecteur Nemo y marche, y compris en offre gratuite).
                    if (assistant.Id != AssistantSite.Claude.Id) { assistant = AssistantSite.Claude; window.UseAssistant(assistant); }
                    window.SetGenerationSource(() => (AiProviders.ClaudeWeb, assistant.Label));
                }
                else
                {
                    nativeProgress.Dispose();
                    OpenExercise(nativeUrl);
                    Log.Info($"Session libre ({r}) prête — publiée par {native.ProviderLabel}.");
                    if (!window.IsActive) _tray.NotifyActionable("Séance prête", "Clique pour la retrouver.", () =>
                    {
                        if (cts.IsCancellationRequested) { _ = RunFreeWindowAsync(r, nativeUrl, assistantOverride: assistant, initialConversationUrl: claudeConversationUrl); return; }
                        if (window.WindowState == System.Windows.WindowState.Minimized) window.WindowState = System.Windows.WindowState.Normal;
                        window.Activate();
                        NativeMethods.ForceForeground(window.Handle);
                    });
                    return;
                }
                since = DateTimeOffset.Now;
            }

            if (fillComposer)
            {
                window.RestrictNavigation = true;
                window.ShowGenerationWaiting();
                window.ShowNotice($"{(native?.Failure is { } nativeFailure ? $"{native.ProviderLabel} : {nativeFailure.Brief}. " : "")}Ouverture de {assistant.Label} pour préparer ta séance…", null, false);
                pendingSitePrompt = assistant.Adapt(prompt);
                pendingSitePick = ModelSettings.PickFor(assistant, background: false);
                window.Navigate(assistant.NewChatUrl);
            }
            else
            {
                window.GoToClaude(conversationUrl ?? assistant.NewChatUrl);
                window.ShowNotice("Décris ta séance à l'assistant. Nemo ouvrira le test dès sa publication.", null, false);
            }

            using var progress = fillComposer ? new BuildProgressNotice((text, retry) => window.ShowNotice(text, retry, false), assistant) : null;
            string? url;
            try
            {
                // Pas de coupure à dix minutes : ChatGPT peut publier plus tard, ou après un « réessaie ».
                url = await window.WaitForExerciseAsync(_config.ServerUrl, since,
                    error =>
                    {
                        if (progress is not null) progress.ReportStatus(error);
                        else window.ShowNotice(error is null ? "Décris ta séance à l'assistant. Nemo ouvrira le test dès sa publication." : "Détection momentanément indisponible : " + error, null, false);
                    },
                    WaitForBuiltExerciseAsync, buildCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(currentBuild, buildCts)) currentBuild = null;
            }
            if (buildCts.IsCancellationRequested || url is null) return;

            // Arrete le minuteur AVANT d'effacer le bandeau (pas apres, via le `using` en fin de methode) —
            // meme course que LockController.EnterBuildPhaseAsync, ici a fenetre bien plus etroite (pas
            // d'await long juste apres) mais du meme ressort : une derniere estampille du minuteur ne doit
            // jamais pouvoir reecrire le bandeau une fois l'exercice pret.
            progress?.Dispose();
            // Juste avant de quitter claude.ai pour l'exercice : c'est le seul moment où la fenêtre montre encore
            // l'URL de LA conversation qui vient de construire cette session (même logique que LockController).
            OpenExercise(url);
            Log.Info($"Session libre ({r}) prête — publication détectée avec {assistant.Label}.");
            if (!window.IsActive) _tray.NotifyActionable("Séance prête", "Clique pour la retrouver.", () =>
            {
                if (cts.IsCancellationRequested) { _ = RunFreeWindowAsync(r, url, assistantOverride: assistant, initialConversationUrl: claudeConversationUrl); return; }
                if (window.WindowState == System.Windows.WindowState.Minimized) window.WindowState = System.Windows.WindowState.Normal;
                window.Activate();
                NativeMethods.ForceForeground(window.Handle);
            });
        }

        window.ResultPosted += result =>
        {
            if (result.Completed != false) sessionFinished = true;
            var restartReason = result.Completed == false ? BuildReason.EarlyStopRestart : BuildReason.CompletionRestart;
            onRestart = () => _ = EnterBuildAsync(restartReason);
            window.ShowNotice(
                result.Completed == false ? $"Série arrêtée — lis ton bilan, puis retourne voir {assistant.Label} (ou recommence plus facile)." : $"Terminé — bravo ! Lis ton bilan, puis « Retour à {assistant.Label} » pour le débrief.",
                result.Completed == false ? "Recommencer plus facile" : "Continuer plus loin", offerFinish: true, finishLabel: $"Retour à {assistant.Label}");
        };
        window.RestartRequested += () => onRestart();
        // « Retour à Claude » (bandeau ou bouton de la page de résultats) : la page de résultats est restée affichée
        // jusque-là ; CETTE fenêtre bascule sur la conversation qui a construit la session (Claude reçoit le résultat et
        // débriefe), sinon une nouvelle.
        void BackToClaude()
        {
            _state.ClearFreeResumable();
            _ = EnterBuildAsync(currentReason, fillComposer: false, conversationUrl: claudeConversationUrl ?? assistant.NewChatUrl);
        }
        window.FinishRequested += BackToClaude;
        window.BackToClaudeRequested += BackToClaude;

        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            if (onShown is not null)
            {
                window.Activate();
                NativeMethods.ForceForeground(window.Handle);
            }
            await window.InitializeAsync(resumeUrl is not null ? new Uri(resumeUrl).Host : assistant.Host);
            // Une vraie session qui démarre (pas une simple conversation ouverte, pas une reprise) : petit signe de départ.
            if (!openAssistantOnly && resumeUrl is null)
                SessionIntroWindow.Play(locked: false, "C'est parti !", string.IsNullOrWhiteSpace(subject) ? $"{minutes} min de révision" : $"{subject.Trim()} · {minutes} min");
            onShown?.Invoke();
            if (resumeUrl is not null)
            {
                OpenExercise(resumeUrl);
            }
            else
            {
                await EnterBuildAsync(reason, fillComposer: !openAssistantOnly);
            }
        }
        catch (Exception ex)
        {
            Release();
            Log.Error("Session libre impossible", ex);
            _tray.Notify("Nemo", UserMessage.Sentence("Impossible de préparer une séance", ex));
            onFailed?.Invoke(ex);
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
        await RunFreeWindowAsync(BuildReason.FreeNormal, url);
    }

    private void OpenLinkedExercise(LockWindow origin, string url) =>
        _ = RunFreeWindowAsync(BuildReason.FreeNormal, url, assistantOverride: origin.Assistant,
            initialConversationUrl: origin.Assistant.ConversationUrl(origin.CurrentUrl));

    /// <summary>Les fenêtres de conversation gardent leurs liens Nemo actifs sans dépendre d'une génération.</summary>
    private void EnableAssistantExerciseLinks(LockWindow window)
    {
        window.HomeRequested += () => _tray.OnOpenHome?.Invoke();
        window.ExerciseServerUrl = _config.ServerUrl;
        window.ExerciseOpenRequested += url => OpenLinkedExercise(window, url);
        string? conversation = null;
        window.PageLoaded += () => conversation = window.Assistant.ConversationUrl(window.CurrentUrl) ?? conversation;
        void Back() => window.GoToClaude(conversation ?? window.Assistant.NewChatUrl);
        window.BackToClaudeRequested += Back;
        window.FinishRequested += Back;
        window.ResultPosted += result => window.ShowNotice(
            result.Completed == false ? "Série arrêtée — lis ton bilan." : "Terminé — lis ton bilan, puis retourne à ton assistant.",
            null, offerFinish: true, finishLabel: $"Retour à {window.Assistant.Label}");
    }

    /// <summary>
    /// Connexion à claude.ai UNE SEULE FOIS, hors verrou : un login (souvent SSO Google/Microsoft) redirige vers un
    /// domaine tiers que le filtre d'hôte du verrou bloquerait sinon. Même profil WebView2 persistant que le
    /// verrou : une fois connecté ici, les phases de construction suivantes (dans le verrou) restent déjà
    /// authentifiées.
    /// </summary>
    private async Task ConnectClaudeAsync()
    {
        var assistant = AssistantSite.Current;
        try
        {
            var window = new LockWindow(locked: false, $"Nemo — connexion à {assistant.Label}") { RestrictNavigation = false, AllowClose = true };
            EnableAssistantExerciseLinks(window);
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync(assistant.Host);
            window.Navigate(assistant.HomeUrl);
        }
        catch (Exception ex)
        {
            Log.Error("Ouverture de la connexion Claude impossible", ex);
        }
    }

    private LockWindow? _gptSetupWindow;

    /// <summary>
    /// « Ajouter Nemo à ChatGPT » : ouvre chatgpt.com/plugins dans le profil WebView2 de l'app (celui où l'élève est
    /// connecté) et y exécute le script du serveur qui remplit seul le formulaire « serveur MCP personnalisé » avec
    /// l'adresse de CE profil (voir ChatGptConnector). Pas connecté : la fenêtre reste sur la connexion, puis revient
    /// d'elle-même aux plugins. Le script bloque à une étape : la fenêtre reste ouverte sur le formulaire, avec ce
    /// qu'il reste à faire à la main.
    /// </summary>
    private async Task AddNemoToChatGptAsync()
    {
        if (_gptSetupWindow is { } open)
        {
            open.Activate();
            return;
        }
        try
        {
            var script = await _http.GetStringAsync(ChatGptConnector.ScriptUrl(_config));
            var window = new LockWindow(locked: false, "Nemo — ajout à ChatGPT", assistant: AssistantSite.ChatGpt) { RestrictNavigation = false, AllowClose = true };
            EnableAssistantExerciseLinks(window);
            _gptSetupWindow = window;
            window.Closed += (_, _) => _gptSetupWindow = null;
            var redirects = 0;
            var finished = false;
            window.PageLoaded += () =>
            {
                if (finished) return;
                switch (ChatGptConnector.OnPageLoaded(window.CurrentUrl, redirects))
                {
                    case ChatGptConnector.PageAction.RunScript:
                        window.ShowNotice("Nemo remplit le formulaire de ChatGPT, ne touche à rien…", null, offerFinish: false);
                        _ = window.RunScriptAsync(ChatGptConnector.Prelude(_config) + script);
                        break;
                    case ChatGptConnector.PageAction.GoToPlugins:
                        redirects++;
                        window.Navigate(ChatGptConnector.PluginsUrl);
                        break;
                    default:
                        window.ShowNotice("Connecte-toi à ChatGPT : Nemo reprendra tout seul ensuite.", null, offerFinish: false);
                        break;
                }
            };
            window.GptSetupReported += json =>
            {
                if (ChatGptConnector.ParseReport(json) is not { } report) return;
                Log.Info($"Ajout à ChatGPT : {report.State} — {report.Message}");
                window.ShowNotice(report.Message, null, offerFinish: false);
                if (report.State is "done" or "already")
                {
                    finished = true;
                    _tray.Notify("Nemo", report.Message + " Choisis-le dans une conversation ChatGPT (bouton +).");
                    var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    close.Tick += (_, _) =>
                    {
                        close.Stop();
                        window.Close();
                    };
                    close.Start();
                }
            };
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync(AssistantSite.ChatGpt.Host);
            window.ShowBar();
            window.Navigate(ChatGptConnector.PluginsUrl);
        }
        catch (Exception ex)
        {
            _gptSetupWindow?.Close();
            Log.Error("Ajout de Nemo à ChatGPT impossible", ex);
            _tray.Notify("Nemo", UserMessage.Sentence("Impossible d'ajouter Nemo à ChatGPT", ex));
        }
    }

    /// <summary>
    /// Le site (bouton « Ouvrir l'app », lien d'un exercice ou de la séance) demande à l'app de faire ce que le lien dit. La décision
    /// est pure (<see cref="LocalOpenPlanner"/>), l'action part sur le thread de l'interface ; un verrou en cours refuse tout nouvel exercice
    /// ou séance (la fenêtre principale, elle, s'ouvre comme avant). Appelé depuis le thread du petit serveur local.
    /// </summary>
    /// <summary>Un lien d'exercice Nemo cliqué dans l'app (chat de Phiby…) : ouvert dans le lecteur, sauf pendant un verrou.</summary>
    public void OpenNemoLink(string url)
    {
        if (_lock.IsLocked || _starting) { _tray.Notify("Nemo", "Termine la révision en cours avant d'ouvrir un autre exercice."); return; }
        _ = RunFreeWindowAsync(BuildReason.FreeNormal, url);
    }

    public OpenOutcome HandleSiteOpen(OpenTarget target)
    {
        var now = DateTimeOffset.Now;
        var next = SessionScheduler.Next(_plan, now, _state.Handled, _schedulerOptions);
        var outcome = LocalOpenPlanner.Decide(target, _lock.IsLocked || _starting, next, now, out var session);
        if (!outcome.Ok) return outcome;
        var exerciseUrl = target.ExerciseUrl(_config.ServerUrl);
        if (target.Kind == OpenKind.Exercise && exerciseUrl is null) return OpenOutcome.Refused("bad-path");
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            Log.Info($"Ouverture demandée par le site : {outcome.Launched}.");
            switch (outcome.Launched)
            {
                case "exercise": _ = RunFreeWindowAsync(BuildReason.FreeNormal, exerciseUrl); break;
                case "planning": _tray.OnOpenSection?.Invoke("Planning"); break;
                case "session": _ = AcceptOfferAsync(session!, lockRequested: false); break; // à l'avance : jamais un verrou déclenché par un clic de lien
                default:
                    if (target.Kind == OpenKind.Jalons) OpenSitePage("jalons");
                    else _tray.OnOpenHome?.Invoke();
                    break;
            }
        }));
        return outcome;
    }

    private void OpenPlanning() => _ = OpenServerPageAsync("planning", "Nemo — planning");

    /// <summary>Une page du site Nemo (« controles », « bilan »…) dans la fenêtre intégrée, déjà connectée au profil.</summary>
    private void OpenSitePage(string route) => _ = OpenServerPageAsync(route.Trim('/'), route.Trim('/') switch { "controles" => "Nemo — mes contrôles", "bilan" => "Nemo — bilan de la semaine", _ => "Nemo" });
    public void OpenFocus() => _ = OpenServerPageAsync("focus", "Nemo — concentration et limites");

    private async Task OpenServerPageAsync(string route, string title)
    {
        try
        {
            var window = new LockWindow(locked: false, title) { AllowClose = true };
            EnableAssistantExerciseLinks(window);
            window.ShowBar();
            window.Show();
            await window.InitializeAsync(new Uri(_config.ServerUrl).Host);
            window.Navigate($"{_config.ServerUrl}/{route}?key={Uri.EscapeDataString(_config.Token)}");
        }
        catch (Exception ex)
        {
            Log.Error("Ouverture du planning impossible", ex);
        }
    }

    private string NextSessionText()
    {
        var next = SessionScheduler.Next(_plan, DateTimeOffset.Now, _state.Handled, _schedulerOptions);
        return next is null
            ? "Aucune séance prévue"
            : $"Prochaine séance : {next.StartsAt.ToLocalTime():ddd dd/MM HH:mm} ({next.Minutes} min)";
    }

    private string StatusText()
    {
        if (_lock.IsLocked) return "Verrouillé — séance en cours";
        // Suspendu / désactivé : c'est l'information utile — plus aucun verrou ne viendra, fiabilité du planning ou non.
        if (SessionScheduler.DescribeLockStatus(_schedulerOptions, DateTimeOffset.Now) is { } lockNote) return lockNote;
        if (_plan is null) return _lastPlanError.Length > 0 ? "Hors ligne : " + _lastPlanError : "Planning en cours de chargement…";
        if (PlanReliability.Message(_plan) is { } unreliable) return "⚠ " + unreliable;
        return _lastPlanError.Length > 0 ? "Hors ligne (planning en cache)" : "Connecté";
    }
}
