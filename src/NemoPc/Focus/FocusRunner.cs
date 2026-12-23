using System.Windows.Threading;
using NemoPc.Core.Api;
using NemoPc.Core.Focus;
using NemoPc.Core.Storage;

namespace NemoPc.Focus;

/// <summary>
/// Mode concentration : lit les créneaux/règles du serveur (voir /focus), applique le mode
/// inclusion actif (surveillant de processus, voir <see cref="ProcessWatchdog"/>), le mode
/// exclusion (blocage de sites via le fichier hosts, voir <see cref="HostsBlocker"/>) et gère les
/// 2 bypass/jour.
/// Ne fait RIEN pendant qu'un verrou de révision est actif (<paramref name="isLocked"/> dans le
/// constructeur) : jamais de conflit entre ce surveillant et le WebView2 du verrou.
/// </summary>
internal sealed class FocusRunner
{
    /// <summary>Relecture de sécurité (15 min) : un changement fait sur le site arrive plus tôt, par la révision du sync de présence
    /// (voir <see cref="RefreshSoon"/> et <c>ConfigRevisions</c>).</summary>
    private static readonly TimeSpan ConfigRefreshInterval = NemoPc.Core.Scheduling.ConfigRevisions.FocusRefresh;
    private static readonly TimeSpan ModeCheckInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan EnforceInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LimitCheckInterval = TimeSpan.FromSeconds(5);
    /// <summary>Sans aucune limite de temps, rien à compter : le passage ne sert plus qu'à rattraper le changement de jour et le fichier hosts.</summary>
    private static readonly TimeSpan LimitIdleInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LimitSaveInterval = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly NemoApiClient _api;
    /// <summary>Fichier dédié (AppPaths.FocusState), PAS celui de SessionRunner : deux StateStore sur le même
    /// fichier écraseraient silencieusement les changements l'un de l'autre.</summary>
    private readonly StateStore _state = new(AppPaths.FocusState);
    private readonly TrayController _tray;
    private readonly Func<bool> _isLocked;
    /// <summary>Identifiant de CE PC (celui de SessionRunner : le fichier d'état du mode concentration en aurait un autre).</summary>
    private readonly Func<string> _deviceId;
    /// <summary>Restant du compteur PAR PROFIL connu du serveur (le jour où il a été lu) ; absent = on affiche le compteur local.</summary>
    private (string Day, int Remaining)? _serverRemaining;
    private bool _bypassInFlight;
    private volatile bool _enforcing;
    private readonly ProcessWatchdog _watchdog = new();
    private readonly LocalBlocklistServer _blocklistServer = new();
    private readonly DispatcherTimer _configTimer = new() { Interval = ConfigRefreshInterval };
    private readonly DispatcherTimer _modeTimer = new() { Interval = ModeCheckInterval };
    private readonly DispatcherTimer _enforceTimer = new() { Interval = EnforceInterval };
    private readonly DispatcherTimer _limitTimer = new() { Interval = LimitCheckInterval };

    private FocusConfig _config = new();
    private string? _activeMode;
    private static readonly DateTimeOffset Started = DateTimeOffset.Now;
    private DateTimeOffset? _bypassUntil;
    /// <summary>Clé (domaines triés) de ce que le fichier hosts contient CONFIRMÉ ; "" = rien de bloqué, null =
    /// état REEL inconnu (juste démarré, ou dernière tentative pas confirmée réussie) — force un nouvel essai au
    /// prochain tick plutôt que de rester bloqué sur une croyance jamais vérifiée. Constaté en pratique : une
    /// élévation UAC refusée/ratée marquait quand même l'état comme « corrigé » (mise à jour optimiste, AVANT le
    /// résultat de HostsBlocker.RequestApply) — le fichier hosts restait bloqué pour de bon, sans que l'app ne
    /// retente jamais, même après un redémarrage.</summary>
    private string? _hostsAppliedKey;
    private bool _hostsSyncInFlight;

    private readonly LimitTracker _limits;
    /// <summary>Limites dont le temps du jour est écoulé (à bloquer) — remplacé d'un bloc, jamais modifié sur
    /// place : lu aussi depuis le thread du serveur local de l'extension Zen (voir CurrentBlockedDomains).</summary>
    private volatile IReadOnlySet<string> _exhaustedIds = new HashSet<string>();
    private DateTimeOffset _lastLimitSave = DateTimeOffset.MinValue;

    private readonly string _serverUrl;

    public FocusRunner(AppConfig config, TrayController tray, Func<bool> isLocked, Func<string>? deviceId = null)
    {
        _serverUrl = config.ServerUrl;
        _deviceId = deviceId ?? (() => _state.DeviceId);
        _api = new NemoApiClient(_http, config);
        _tray = tray;
        _isLocked = isLocked;
        _limits = new LimitTracker(_state.LoadLimitUsage(), DateTimeOffset.Now);
        _tray.OnBypass = UseBypass;
        _tray.FocusStatusText = FocusStatusText;
        _tray.LimitsStatusText = LimitsStatusText;
        _tray.BypassState = BypassState;
    }

    /// <summary>Lance ce que demande le site Nemo (exercice, planning, séance…) ; branché par l'application sur le SessionRunner.</summary>
    public Func<NemoPc.Core.Focus.OpenTarget, NemoPc.Core.Focus.OpenOutcome>? OpenHandler { get; set; }

    private NemoPc.Core.Focus.OpenOutcome OpenHome()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => _tray.OnOpenHome?.Invoke()));
        return new NemoPc.Core.Focus.OpenOutcome("window");
    }

    public void Start()
    {
        _configTimer.Tick += (_, _) => _ = RefreshConfigAsync();
        _modeTimer.Tick += (_, _) => Tick();
        _enforceTimer.Tick += (_, _) => Enforce();
        _limitTimer.Tick += (_, _) => LimitTick();
        _configTimer.Start();
        _modeTimer.Start();
        UpdatePaces(); // le minuteur d'application des règles (2 s) ne tourne que quand il y a quelque chose à appliquer
        _limitTimer.Start();
        // « Ouvrir l'app » depuis le site Nemo : ce que le lien demande (voir LocalOpenRequest pour la validation du chemin et
        // LocalOpenPolicy pour qui peut demander) est lancé par OpenHandler (SessionRunner), sinon la fenêtre principale s'ouvre.
        _blocklistServer.Start(
            CurrentBlockedDomains,
            target => OpenHandler?.Invoke(target) ?? OpenHome(),
            _serverUrl,
            int.TryParse(BuildFlags.DevEnvironment("NEMO_PC_PORT"), out var testPort) ? testPort : LocalBlocklistServer.DefaultPort);
        _ = RefreshConfigAsync();
        // Ancienne tâche de blocage (NemoPc.exe élevé depuis le dossier de l'élève) : remplacée par le surveillant protégé.
        _ = Task.Run(HostsBlocker.MigrateLegacyIfNeeded);
    }

    /// <summary>Le mode concentration a changé sur le site (révision rapportée par le sync de présence) : relu tout de suite, sur le fil des fenêtres.</summary>
    public void RefreshSoon()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) _ = RefreshConfigAsync();
        else dispatcher.BeginInvoke(new Action(() => _ = RefreshConfigAsync()));
    }

    public void Stop()
    {
        _configTimer.Stop();
        _modeTimer.Stop();
        _enforceTimer.Stop();
        _limitTimer.Stop();
        SaveLimits(DateTimeOffset.Now);
        _blocklistServer.Stop();
        // Jamais laisser un blocage de sites actif une fois le surveillant arrêté (l'app peut mettre du
        // temps à relever de Windows — jamais un vrai enfermement, même de ce côté-là) : synchrone, on
        // attend que ce soit vraiment levé avant de continuer à fermer l'app. != "" (pas juste « non vide ») :
        // un état encore inconnu (null) doit aussi déclencher la tentative, jamais juste l'ignorer.
        if (_hostsAppliedKey != "") HostsBlocker.RequestApply(Array.Empty<string>());
        _http.Dispose();
    }

    /// <summary>Les domaines à bloquer MAINTENANT, toutes causes confondues : sites du mode exclusion pendant un
    /// créneau maison, ET sites dont la limite de temps du jour est écoulée (quel que soit le créneau). Vide
    /// pendant un bypass ou un verrou de révision. Source unique du fichier hosts (voir <see cref="SyncHosts"/>)
    /// ET de l'extension Zen (<see cref="LocalBlocklistServer"/>, qui la lit à la demande à chaque requête HTTP).</summary>
    private List<string> DesiredBlockedDomains()
    {
        if (_bypassUntil is not null || _isLocked()) return new List<string>();
        var domains = new List<string>();
        if (AppliedMode == "exclusion") domains.AddRange(_config.Rules.Exclusion.Select(r => r.Value));
        var exhausted = _exhaustedIds;
        foreach (var limit in _config.Limits)
            if (limit.IsSite && exhausted.Contains(limit.Id)) domains.AddRange(LimitTargets.Domains(limit.Value));
        return domains.Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Le mode dont les règles s'appliquent maintenant (voir <see cref="FocusPlan.StillActive"/>) : entre la sortie d'un verrou
    /// et le <see cref="Tick"/> suivant, <see cref="_activeMode"/> peut être périmé.</summary>
    private string? AppliedMode => FocusPlan.StillActive(_activeMode, _config.Zones, DateTimeOffset.Now);

    private IReadOnlyList<string> CurrentBlockedDomains() => DesiredBlockedDomains();

    private async Task RefreshConfigAsync()
    {
        try
        {
            _config = await _api.GetFocusConfigAsync();
            UpdatePaces();
            await RefreshEmergencyAsync();
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Configuration du mode concentration non rafraîchie : " + ex.Message);
        }
    }

    /// <summary>Détecte les changements de mode (pour les notifications) — l'application effective se fait
    /// séparément dans <see cref="Enforce"/>, à un rythme plus soutenu.</summary>
    private void Tick()
    {
        if (_isLocked())
        {
            // Un verrou de révision prime toujours. _activeMode est gardé : à la sortie, le même mode n'est pas réannoncé.
            SyncHosts();
            return;
        }
        var mode = FocusPlan.ActiveMode(_config.Zones, DateTimeOffset.Now);
        if (mode != _activeMode)
        {
            var previous = _activeMode;
            _activeMode = mode;
            // Petit signe animé au début et à la fin d'un mode (école = inclusion, maison = exclusion) ; jamais pendant les heures calmes.
            // Pas dans les 20 premières secondes de l'app (l'animation de démarrage est encore là), et un changement de mode n'en montre qu'un : le nouveau.
            if (!PrefsState.QuietNow() && DateTimeOffset.Now - Started > TimeSpan.FromSeconds(20))
            {
                if (mode is not null) FocusToast.Show(school: mode == "inclusion", ending: false);
                else if (previous is not null) FocusToast.Show(school: previous == "inclusion", ending: true);
            }
            UpdatePaces();
            if (mode is not null) Log.Info($"Mode {mode} démarré.");
        }
        SyncHosts();
    }

    /// <summary>N'applique/ne retire le blocage hosts QUE si l'ensemble de domaines voulu (voir
    /// <see cref="DesiredBlockedDomains"/>) diffère de l'état CONFIRMÉ (jamais juste « demandé ») — évite de
    /// réécrire hosts (et de solliciter la tâche élevée) à chaque tick pour rien, tout en garantissant qu'un échec
    /// (élévation refusée, hosts verrouillé...) soit retenté au tick suivant plutôt que silencieusement oublié
    /// (voir _hostsAppliedKey). `_hostsSyncInFlight` évite d'empiler plusieurs tentatives (et donc plusieurs
    /// invites UAC) tant que la précédente n'a pas répondu.</summary>
    private void SyncHosts()
    {
        var domains = DesiredBlockedDomains();
        var key = string.Join("\n", domains.Select(d => d.ToLowerInvariant()).OrderBy(d => d, StringComparer.Ordinal));
        if (_hostsSyncInFlight || key == _hostsAppliedKey) return;
        _hostsSyncInFlight = true;
        _ = Task.Run(() => HostsBlocker.RequestApply(domains)).ContinueWith(t =>
        {
            _hostsSyncInFlight = false;
            _hostsAppliedKey = t.IsCompletedSuccessfully && t.Result ? key : null;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Règles à appliquer toutes les 2 s : mode inclusion, app dont la limite est écoulée, ou fin d'un bypass à guetter.
    /// Rien de tout cela (le cas courant) : le minuteur est arrêté. Limites : 5 s s'il y en a, 15 s sinon.</summary>
    private void UpdatePaces()
    {
        var enforce = _bypassUntil is not null || _activeMode == "inclusion" || _exhaustedIds.Count > 0;
        if (enforce != _enforceTimer.IsEnabled) _enforceTimer.IsEnabled = enforce;
        var limitInterval = _config.Limits.Count > 0 ? LimitCheckInterval : LimitIdleInterval;
        if (_limitTimer.Interval == limitInterval) return;
        // Une limite apparaît : le compte repart d'ici, le temps écoulé pendant le rythme lent n'est pas rattrapé.
        if (limitInterval == LimitCheckInterval) _limits.Update(_config.Limits, new HashSet<string>(), DateTimeOffset.Now, paused: true);
        _limitTimer.Interval = limitInterval;
    }

    private void Enforce()
    {
        if (_isLocked()) return;
        if (_bypassUntil is { } until)
        {
            if (DateTimeOffset.Now < until) return;
            _bypassUntil = null;
            _tray.Notify("Mode concentration", "Le bypass est terminé, les règles reprennent.");
            SyncHosts();
            UpdatePaces();
        }
        EnforceExhaustedApps();
        if (AppliedMode != "inclusion" || _enforcing) return;
        var allowed = _config.Rules.Inclusion.Select(r => r.Value).ToList();
        // Hors du fil d'interface : énumérer les processus et lire leurs chemins peut prendre un moment.
        _enforcing = true;
        _ = Task.Run(() =>
        {
            try { _watchdog.Enforce(allowed); }
            catch (Exception ex) { Log.Warn("Mode inclusion : " + ex.Message); }
            finally { _enforcing = false; }
        });
    }

    // ---- Limites de temps quotidiennes (voir LimitTracker) ----

    /// <summary>Compte le temps passé sur chaque site/app limité, prévient à 5 min restantes, puis bloque une fois
    /// le temps écoulé (hosts pour un site — via <see cref="SyncHosts"/> —, fermeture du processus pour une app —
    /// via <see cref="EnforceExhaustedApps"/>). Rien n'est compté ni bloqué pendant un verrou de révision ou un
    /// bypass : le temps écoulé pendant ces pauses n'est pas rattrapé.</summary>
    private void LimitTick()
    {
        var now = DateTimeOffset.Now;
        var limits = _config.Limits;
        var paused = _isLocked() || _bypassUntil is not null;
        var active = paused || limits.Count == 0 ? new HashSet<string>() : LimitProbe.ActiveIds(limits);
        var events = _limits.Update(limits, active, now, paused);
        _exhaustedIds = _limits.ExhaustedIds(limits);
        UpdatePaces();
        foreach (var e in events) Announce(e);
        if (events.Count > 0 || (active.Count > 0 && now - _lastLimitSave >= LimitSaveInterval)) SaveLimits(now);
        SyncHosts();
        if (events.Any(e => e.Kind == LimitEventKind.Exhausted)) EnforceExhaustedApps();
    }

    private void Announce(LimitEvent e)
    {
        var name = e.Limit.DisplayName;
        if (e.Kind == LimitEventKind.Warning)
        {
            Log.Info($"Limite de temps : plus que {e.RemainingMinutes} min sur {name}.");
            _tray.Notify("Limite de temps", $"Il te reste {e.RemainingMinutes} min sur {name} aujourd'hui.");
        }
        else
        {
            Log.Info($"Limite de temps atteinte sur {name} : bloqué jusqu'à demain.");
            _tray.Notify("Limite de temps atteinte", e.Limit.IsApp ? $"{name} est fermé jusqu'à demain." : $"{name} est bloqué jusqu'à demain.");
        }
    }

    private void SaveLimits(DateTimeOffset now)
    {
        _state.SaveLimitUsage(_limits.Snapshot());
        _lastLimitSave = now;
    }

    /// <summary>Ferme, à chaque passage (2 s), les apps dont la limite du jour est écoulée — sans fenêtre visible
    /// requise (voir <see cref="ProcessWatchdog.CloseByName"/>). Appelé depuis <see cref="Enforce"/>, donc déjà
    /// muet pendant un verrou ou un bypass.</summary>
    private void EnforceExhaustedApps()
    {
        var exhausted = _exhaustedIds;
        if (exhausted.Count == 0) return;
        var names = _config.Limits.Where(l => l.IsApp && exhausted.Contains(l.Id)).Select(l => LimitTargets.ProcessName(l.Value)).Where(n => n.Length > 0).ToList();
        if (names.Count > 0) _watchdog.CloseByName(names);
    }

    /// <summary>Temps restant aujourd'hui par cible limitée, pour le menu de la barre des tâches
    /// (« YouTube : 12 min · Ryujinx : bloqué ») ; vide s'il n'y a aucune limite.</summary>
    private string LimitsStatusText()
    {
        var limits = _config.Limits;
        if (limits.Count == 0) return "";
        var parts = limits.Take(4).Select(l =>
        {
            var seconds = _limits.RemainingSeconds(l);
            return seconds <= 0 ? $"{l.DisplayName} : bloqué" : $"{l.DisplayName} : {Math.Ceiling(seconds / 60):0} min";
        });
        return "Limites — " + string.Join(" · ", parts) + (limits.Count > 4 ? " …" : "");
    }

    /// <summary>Lit le restant des sorties d'urgence du PROFIL (tous appareils) pour l'affichage ; silencieux si le serveur ne répond pas.</summary>
    private async Task RefreshEmergencyAsync()
    {
        var now = DateTimeOffset.Now;
        try
        {
            using var cts = new CancellationTokenSource(LockLease.Timeout);
            var status = await _api.GetEmergencyAsync(cts.Token);
            _serverRemaining = (now.ToString("yyyy-MM-dd"), status.Remaining);
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException)
        {
            // route absente ou serveur injoignable : on garde le compteur local
        }
    }

    private async void UseBypass()
    {
        if (ShownMode is null || _bypassUntil is not null || _bypassInFlight) return; // double appui : une seule demande
        _bypassInFlight = true;
        try
        {
            var now = DateTimeOffset.Now;
            // sessionId stable à la minute : un double appui qui échapperait au garde ci-dessus ne consomme pas deux sorties.
            var outcome = await EmergencyExits.UseAsync(_api, _state, _deviceId(), $"focus-{now:yyyyMMddHHmm}", now);
            if (outcome.Remaining is { } remaining) _serverRemaining = (now.ToString("yyyy-MM-dd"), remaining);
            if (!outcome.Allowed)
            {
                Log.Info("Bypass refusé : " + outcome.Kind);
                _tray.Notify("Mode concentration", outcome.Kind == EmergencyKind.Denied
                    ? EmergencyOutcome.DeniedMessage + "."
                    : "Plus de bypass pour aujourd'hui — revient demain.");
                return;
            }
            if (outcome.Kind == EmergencyKind.GrantedLocal) Log.Warn("Bypass accordé d'après le compteur local (serveur indisponible).");
            _bypassUntil = DateTimeOffset.Now + TimeSpan.FromMinutes(outcome.Minutes);
            UpdatePaces();
            _tray.Notify("Mode concentration", $"Bypass activé pour {outcome.Minutes} min.");
            SyncHosts(); // bypass actif : DesiredBlockedDomains() est vide, tout est débloqué
        }
        catch (Exception ex)
        {
            Log.Error("Bypass : échec inattendu", ex);
        }
        finally
        {
            _bypassInFlight = false;
        }
    }

    /// <summary>Le mode visible : aucun pendant un verrou de révision, qui prime.</summary>
    private string? ShownMode => _isLocked() ? null : _activeMode;

    /// <summary>Un mode (école ou maison) est en cours.</summary>
    public bool ModeActive => ShownMode is not null;

    private string FocusStatusText()
    {
        if (ShownMode is null) return "";
        var label = _activeMode == "inclusion" ? "Mode inclusion (école)" : "Mode exclusion (maison)";
        return _bypassUntil is { } until ? $"{label} — bypass jusqu'à {until.ToLocalTime():HH:mm}" : $"{label} actif";
    }

    private (string Text, bool Enabled) BypassState()
    {
        if (ShownMode is null) return ("", false);
        if (_bypassUntil is not null || _bypassInFlight) return ("Bypass en cours…", false);
        var now = DateTimeOffset.Now;
        var remaining = _serverRemaining is { } known && known.Day == now.ToString("yyyy-MM-dd")
            ? known.Remaining
            : _state.FocusBypassRemaining(now);
        return remaining > 0 ? ($"Bypass 5 min ({remaining} restant{(remaining > 1 ? "s" : "")})", true) : ("Bypass épuisés — revient demain", false);
    }
}
