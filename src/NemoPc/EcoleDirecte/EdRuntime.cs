using System.Windows.Threading;
using NemoPc.Core.Api;
using NemoPc.Core.EcoleDirecte;
using NemoPc.Core.Storage;

namespace NemoPc.EcoleDirecte;

/// <summary>
/// La lecture d'EcoleDirecte par ce PC, dans l'application : un seul service, réveillé 30 s après le démarrage puis toutes les 5 minutes (il ne lit que
/// toutes les 6 h, voir <see cref="EdSyncPolicy"/>) ; au démarrage et 30 s après chaque sortie de veille il lit dès que la dernière lecture a plus de 3 h,
/// sauf pendant la pause qui suit un refus (403). Un arrêt (mot de passe refusé, question de sécurité, compte bloqué) ou un refus est dit à l'élève
/// UNE fois, avec le chemin vers les réglages. Rien n'est lu tant que l'élève ne s'est pas connecté lui-même.
/// </summary>
internal static class EdRuntime
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private static DispatcherTimer? _timer;
    private static string? _lastNotice;
    private static bool _startOrWake = true; // le premier tour suit le démarrage

    public static EdService? Service { get; private set; }

    public static void Start(AppConfig config, TrayController tray, Action<string> openSection)
    {
        var api = new NemoApiClient(Http, config);
        Service = new EdService(() => new EdClient(), new EdAccountStore(AppPaths.EcoleDirecte, new DpapiProtector()),
            (json, ct) => api.PushEcoleDirecteAsync(json, ct), ct => api.ForgetEcoleDirecteAsync(ct));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _timer.Tick += async (_, _) => await TickAsync(tray, openSection);
        _timer.Start();
    }

    /// <summary>Sortie de veille : un tour dans 30 s (le réseau n'est pas encore là), avec le seuil de 3 h.</summary>
    private static void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume || _timer is null) return;
        _timer.Dispatcher.BeginInvoke(() =>
        {
            _startOrWake = true;
            _timer.Interval = TimeSpan.FromSeconds(30);
            _timer.Stop();
            _timer.Start();
        });
    }

    private static async Task TickAsync(TrayController tray, Action<string> openSection)
    {
        _timer!.Interval = TimeSpan.FromMinutes(5);
        var startOrWake = _startOrWake;
        _startOrWake = false;
        try
        {
            if (!await Service!.TickAsync(CancellationToken.None, startOrWake)) return;
            var state = Service.View().State;
            Log.Info("EcoleDirecte (lu par ce PC) : " + state.Message);
            var blocked = state.Halt is not null || state.NextAllowed is not null;
            if (!blocked) { _lastNotice = null; return; }
            if (state.Message == _lastNotice) return;
            _lastNotice = state.Message;
            tray.NotifyActionable("Nemo : EcoleDirecte à vérifier", state.Message ?? "La lecture s'est arrêtée.", () => openSection("Réglages"));
        }
        catch (Exception ex)
        {
            Log.Warn("EcoleDirecte (lu par ce PC) : lecture en échec : " + ex.Message);
        }
    }

    public static void Stop()
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer?.Stop();
    }
}
