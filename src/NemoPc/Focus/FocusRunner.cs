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
    private static readonly TimeSpan ConfigRefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ModeCheckInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan EnforceInterval = TimeSpan.FromSeconds(2);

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
    private readonly ProcessWatchdog _watchdog = new();
    private readonly LocalBlocklistServer _blocklistServer = new();
    private readonly DispatcherTimer _configTimer = new() { Interval = ConfigRefreshInterval };
    private readonly DispatcherTimer _modeTimer = new() { Interval = ModeCheckInterval };
    private readonly DispatcherTimer _enforceTimer = new() { Interval = EnforceInterval };

    private FocusConfig _config = new();
    private string? _activeMode;
    private DateTimeOffset? _bypassUntil;
    /// <summary>null = etat REEL du fichier hosts inconnu (juste demarre, ou derniere tentative pas confirmee
    /// reussie) — force un nouvel essai au prochain tick plutot que de rester bloque sur une croyance jamais
    /// verifiee. Constate en pratique : une elevation UAC refusee/ratee marquait quand meme l'etat comme
    /// "corrige" (mise a jour optimiste, AVANT le resultat de HostsBlocker.RequestApply) — le fichier hosts
    /// restait bloque pour de bon, sans que l'app ne retente jamais, meme apres un redemarrage (le defaut
    /// `false` matchait alors le "deja debloque" voulu, donc aucun nouvel essai n'etait declenche).</summary>
    private bool? _hostsBlockedActive;
    private bool _hostsSyncInFlight;

    public FocusRunner(AppConfig config, TrayController tray, Func<bool> isLocked, Func<string>? deviceId = null)
    {
        _deviceId = deviceId ?? (() => _state.DeviceId);
        _api = new NemoApiClient(_http, config);
        _tray = tray;
        _isLocked = isLocked;
        _tray.OnBypass = UseBypass;
        _tray.FocusStatusText = FocusStatusText;
        _tray.BypassState = BypassState;
    }

    public void Start()
    {
        _configTimer.Tick += (_, _) => _ = RefreshConfigAsync();
        _modeTimer.Tick += (_, _) => Tick();
        _enforceTimer.Tick += (_, _) => Enforce();
        _configTimer.Start();
        _modeTimer.Start();
        _enforceTimer.Start();
        _blocklistServer.Start(CurrentBlockedDomains);
        _ = RefreshConfigAsync();
    }

    public void Stop()
    {
        _configTimer.Stop();
        _modeTimer.Stop();
        _enforceTimer.Stop();
        _blocklistServer.Stop();
        // Jamais laisser un blocage de sites actif une fois le surveillant arrêté (l'app peut mettre du
        // temps à relever de Windows — jamais un vrai enfermement, même de ce côté-là) : synchrone, on
        // attend que ce soit vraiment levé avant de continuer à fermer l'app. != false (pas juste "true") :
        // un etat encore inconnu (null) doit aussi declencher la tentative, jamais juste l'ignorer.
        if (_hostsBlockedActive != false) HostsBlocker.RequestApply(Array.Empty<string>());
        _http.Dispose();
    }

    /// <summary>Même condition que <see cref="SyncHosts"/> (mode exclusion actif ET pas de bypass en cours),
    /// utilisée par <see cref="LocalBlocklistServer"/> pour l'extension Zen — lue à la demande à chaque
    /// requête HTTP, pas besoin d'être notifiée des transitions comme HostsBlocker.RequestApply.</summary>
    private IReadOnlyList<string> CurrentBlockedDomains() =>
        _activeMode == "exclusion" && _bypassUntil is null
            ? _config.Rules.Exclusion.Select(r => r.Value).ToList()
            : Array.Empty<string>();

    private async Task RefreshConfigAsync()
    {
        try
        {
            _config = await _api.GetFocusConfigAsync();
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
            _activeMode = null; // un verrou de révision prime toujours
            SyncHosts(false);
            return;
        }
        var mode = FocusPlan.ActiveMode(_config.Zones, DateTimeOffset.Now);
        if (mode != _activeMode)
        {
            var previous = _activeMode;
            _activeMode = mode;
            if (mode == "inclusion" && previous != "inclusion")
            {
                Log.Info("Mode inclusion démarré.");
                _tray.Notify("Mode concentration", "Mode inclusion (école) actif : seules les apps autorisées restent ouvertes.");
            }
            else if (mode == "exclusion" && previous != "exclusion")
            {
                Log.Info("Mode exclusion démarré.");
                _tray.Notify("Mode concentration", "Mode exclusion (maison) actif : sites bloqués fermés.");
            }
        }
        SyncHosts(mode == "exclusion" && _bypassUntil is null);
    }

    /// <summary>N'applique/ne retire le blocage hosts QUE si l'état voulu diffère de l'état CONFIRMÉ (jamais
    /// juste "demandé") — évite de réécrire hosts (et de solliciter la tâche élevée) à chaque tick de 15 s
    /// pour rien, tout en garantissant qu'un échec (élévation refusée, hosts verrouillé...) soit retenté au
    /// tick suivant plutôt que silencieusement oublié (voir _hostsBlockedActive). `_hostsSyncInFlight` évite
    /// d'empiler plusieurs tentatives (et donc plusieurs invites UAC) tant que la précédente n'a pas répondu.</summary>
    private void SyncHosts(bool shouldBlock)
    {
        if (_hostsSyncInFlight || shouldBlock == _hostsBlockedActive) return;
        _hostsSyncInFlight = true;
        var domains = shouldBlock ? _config.Rules.Exclusion.Select(r => r.Value).ToList() : new List<string>();
        _ = Task.Run(() => HostsBlocker.RequestApply(domains)).ContinueWith(t =>
        {
            _hostsSyncInFlight = false;
            _hostsBlockedActive = t.IsCompletedSuccessfully && t.Result ? shouldBlock : null;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Enforce()
    {
        if (_isLocked()) return;
        if (_bypassUntil is { } until)
        {
            if (DateTimeOffset.Now < until) return;
            _bypassUntil = null;
            _tray.Notify("Mode concentration", "Le bypass est terminé, les règles reprennent.");
            if (_activeMode == "exclusion") SyncHosts(true);
        }
        if (_activeMode != "inclusion") return;
        _watchdog.Enforce(_config.Rules.Inclusion.Select(r => r.Value).ToList());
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
        if (_activeMode is null || _bypassUntil is not null || _bypassInFlight) return; // double appui : une seule demande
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
            _tray.Notify("Mode concentration", $"Bypass activé pour {outcome.Minutes} min.");
            if (_activeMode == "exclusion") SyncHosts(false);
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

    private string FocusStatusText()
    {
        if (_activeMode is null) return "";
        var label = _activeMode == "inclusion" ? "Mode inclusion (école)" : "Mode exclusion (maison)";
        return _bypassUntil is { } until ? $"{label} — bypass jusqu'à {until.ToLocalTime():HH:mm}" : $"{label} actif";
    }

    private (string Text, bool Enabled) BypassState()
    {
        if (_activeMode is null) return ("", false);
        if (_bypassUntil is not null || _bypassInFlight) return ("Bypass en cours…", false);
        var now = DateTimeOffset.Now;
        var remaining = _serverRemaining is { } known && known.Day == now.ToString("yyyy-MM-dd")
            ? known.Remaining
            : _state.FocusBypassRemaining(now);
        return remaining > 0 ? ($"Bypass 5 min ({remaining} restant{(remaining > 1 ? "s" : "")})", true) : ("Bypass épuisés — revient demain", false);
    }
}
