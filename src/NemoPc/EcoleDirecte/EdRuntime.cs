using System.Windows.Threading;
using NemoPc.Core.Api;
using NemoPc.Core.EcoleDirecte;
using NemoPc.Core.Storage;

namespace NemoPc.EcoleDirecte;

/// <summary>
/// La lecture d'EcoleDirecte par ce PC, dans l'application : un seul service, réveillé 30 s après le démarrage puis toutes les 5 minutes (il ne lit que
/// toutes les 6 h, voir <see cref="EdSyncPolicy"/>). Un arrêt (mot de passe refusé, question de sécurité, compte bloqué) ou un refus est dit à l'élève
/// UNE fois, avec le chemin vers les réglages. Rien n'est lu tant que l'élève ne s'est pas connecté lui-même.
/// </summary>
internal static class EdRuntime
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private static DispatcherTimer? _timer;
    private static string? _lastNotice;

    public static EdService? Service { get; private set; }

    public static void Start(AppConfig config, TrayController tray, Action<string> openSection)
    {
        var api = new NemoApiClient(Http, config);
        Service = new EdService(() => new EdClient(), new EdAccountStore(AppPaths.EcoleDirecte, new DpapiProtector()),
            (json, ct) => api.PushEcoleDirecteAsync(json, ct), ct => api.ForgetEcoleDirecteAsync(ct));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromMinutes(5);
            try
            {
                if (!await Service.TickAsync(CancellationToken.None)) return;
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
        };
        _timer.Start();
    }

    public static void Stop() => _timer?.Stop();
}
