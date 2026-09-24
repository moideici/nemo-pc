using System.Diagnostics;
using System.Windows.Threading;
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
        _tray.OnStartFree = () => _ = StartFreeSessionAsync();
        _tray.OnOpenPlanning = OpenPlanning;
    }

    public bool IsLocked => _lock.IsLocked;

    public void Start()
    {
        _schedulerTimer.Tick += (_, _) => _ = TickAsync();
        _refreshTimer.Tick += (_, _) => _ = RefreshPlanAsync();
        _schedulerTimer.Start();
        _refreshTimer.Start();
        _ = RefreshPlanAsync();
        Log.Info($"Démarré ({_config.ServerUrl}), planning en cache : {(_plan is null ? "aucun" : $"obtenu {_planObtainedAt.ToLocalTime():dd/MM HH:mm}")}.");
    }

    public void Stop()
    {
        _schedulerTimer.Stop();
        _refreshTimer.Stop();
        _http.Dispose();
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
        }
    }

    private async Task BeginSessionAsync(PlanSession session)
    {
        _starting = true;
        try
        {
            var minutes = RemainingMinutes(session.EndsAt);
            Log.Info($"Session {session.Id} : préparation ({minutes} min).");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var started = await _api.StartSessionAsync(minutes, cts.Token);

            var lockSession = new LockSession(session, DateTimeOffset.Now);
            _tray.Notify("Session de révision", $"Le PC est verrouillé jusqu'à {lockSession.EndsAt.ToLocalTime():HH:mm}, ou dès que tu as fini.");
            var end = await _lock.RunAsync(lockSession, started.ExerciseUrl, () => RestartSeriesAsync(lockSession), _devEscape);

            _state.MarkHandled(session.Id, DateTimeOffset.Now);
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
                _tray.Notify("Session de révision annulée", "Impossible de préparer la session (serveur ou génération en panne). Le PC n'est pas verrouillé.");
            }
        }
        finally
        {
            _starting = false;
        }
    }

    private async Task<string?> RestartSeriesAsync(LockSession lockSession)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var started = await _api.StartSessionAsync(RemainingMinutes(lockSession.EndsAt), cts.Token);
            return started.ExerciseUrl;
        }
        catch (Exception ex)
        {
            Log.Error("Nouvelle série impossible", ex);
            return null;
        }
    }

    /// <summary>« Réviser maintenant » : une session dans une fenêtre ordinaire, sans aucun verrou.</summary>
    public async Task StartFreeSessionAsync()
    {
        try
        {
            var started = await _api.StartSessionAsync(30);
            var window = new LockWindow(locked: false, "Nemo — révision");
            await window.InitializeAsync(new Uri(started.ExerciseUrl).Host);
            window.AllowClose = true;
            window.Show();
            window.Navigate(started.ExerciseUrl);
        }
        catch (Exception ex)
        {
            Log.Error("Session libre impossible", ex);
            _tray.Notify("Nemo", "Impossible de préparer une session : " + ex.Message);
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

    private static int RemainingMinutes(DateTimeOffset endsAt) => (int)Math.Clamp(Math.Ceiling((endsAt - DateTimeOffset.Now).TotalMinutes), 5, 90);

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
