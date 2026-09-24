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
    private readonly DispatcherTimer _schedulerTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private Plan? _plan;
    private DateTimeOffset _planObtainedAt;
    private string _lastPlanError = "";
    private bool _starting;

    public SessionRunner(AppConfig config, TrayController tray, bool devEscape)
    {
        _config = config;
        _tray = tray;
        _devEscape = devEscape;
        _api = new NemoApiClient(_http, config);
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
        switch (SessionScheduler.DecideResume(resumable, _plan, DateTimeOffset.Now))
        {
            case SessionScheduler.ResumeDecision.SameSlot:
                _tray.NotifyActionable("Reprendre ta session de révision ?", "Elle a été interrompue (PC en veille). Clique pour la reprendre.",
                    () => _ = BeginSessionAsync(resumable.Session, resumable.ExerciseUrl));
                break;
            case SessionScheduler.ResumeDecision.Neutral:
                var choice = new ResumeChoiceWindow(resumable);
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
    }

    private async Task TickAsync()
    {
        if (_lock.IsLocked || _starting) return;
        var now = DateTimeOffset.Now;
        var action = SessionScheduler.Decide(_plan, _planObtainedAt, now, _state.Handled, _state.Warned);
        switch (action.Kind)
        {
            case ActionKind.Warn:
                _state.MarkWarned(action.Session!.Id, now);
                _tray.Notify("Session de révision dans 2 minutes", $"À {action.Session.StartsAt.ToLocalTime():HH:mm}, le PC se verrouille jusqu'à {action.Session.EndsAt.ToLocalTime():HH:mm}. Enregistre ton travail.");
                break;
            case ActionKind.Start:
                if (_nextAttempt.TryGetValue(action.Session!.Id, out var retryAt) && now < retryAt) return;
                await BeginSessionAsync(action.Session);
                break;
            case ActionKind.OfferStart:
                // Jamais averti (le PC dormait pendant les 2 minutes de préavis) : pas de verrou surprise, juste
                // une notification cliquable — une seule fois tant qu'elle n'est pas cliquée.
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
            var lockSession = new LockSession(session, DateTimeOffset.Now);
            _tray.Notify("Session de révision", $"Le PC est verrouillé jusqu'à {lockSession.EndsAt.ToLocalTime():HH:mm}, ou dès que tu as fini.");
            var end = await _lock.RunAsync(lockSession, WaitForBuiltExerciseAsync, url => OnExerciseReady(session, url), _devEscape, resumeExerciseUrl);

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

    /// <summary>Poll le serveur jusqu'à ce qu'un exercice publié depuis <paramref name="since"/> apparaisse
    /// (Claude, via le MCP nemo, a fini de construire la session) — ou que le verrou se termine.</summary>
    private async Task<string?> WaitForBuiltExerciseAsync(DateTimeOffset since, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var recent = await _api.GetRecentExercisesAsync(since, ct);
                if (recent.Count > 0) return recent[0].ExerciseUrl;
            }
            catch (NemoApiException ex)
            {
                Log.Warn("Vérification de la session en construction impossible (nouvel essai) : " + ex.Message);
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        return null;
    }

    /// <summary>Mémorise le dernier exercice affiché (construit ou repris), pour pouvoir reprendre dessus après
    /// une mise en veille/fermeture.</summary>
    private void OnExerciseReady(PlanSession session, string exerciseUrl) => _state.SaveResumable(new ResumableSession(session, exerciseUrl, DateTimeOffset.Now));

    /// <summary>
    /// « Réviser maintenant » : Claude construit une session (comme pour un créneau programmé, voir
    /// <see cref="ClaudeBuildPrompt"/>), mais dans une fenêtre ordinaire, sans aucun verrou — fermable à tout
    /// moment. <paramref name="reason"/> choisit le prompt (session complète / revoir aujourd'hui / approfondir).
    /// </summary>
    public async Task StartFreeSessionAsync(BuildReason reason)
    {
        var window = new LockWindow(locked: false, "Nemo — révision") { AllowClose = true };
        var cts = new CancellationTokenSource();
        window.Closed += (_, _) => cts.Cancel(); // ferme la fenêtre pendant la construction -> arrête le poll, pas d'erreur
        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée
            await window.InitializeAsync("claude.ai");
            window.Navigate("https://claude.ai/new");

            const int minutes = 30;
            var prompt = ClaudeBuildPrompt.BuildPromptText(reason, minutes, DateTimeOffset.Now.AddMinutes(minutes));
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(prompt));

            var url = await WaitForBuiltExerciseAsync(DateTimeOffset.Now, cts.Token);
            if (url is null) return;
            window.SetAllowedHost(new Uri(url).Host);
            window.Navigate(url);
        }
        catch (OperationCanceledException)
        {
            // fenêtre fermée avant que Claude ait publié quelque chose : rien à faire
        }
        catch (Exception ex)
        {
            Log.Error("Session libre impossible", ex);
            _tray.Notify("Nemo", "Impossible de préparer une session : " + ex.Message);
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
