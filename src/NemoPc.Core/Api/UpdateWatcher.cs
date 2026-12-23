namespace NemoPc.Core.Api;

/// <summary>
/// La vérification périodique de mise à jour : au démarrage puis toutes les 6 h tant que l'app tourne (30 min après un échec), jamais pendant un verrou,
/// et une seule notification par version. Elle ne fait que prévenir : l'installation reste au clic.
/// </summary>
/// <param name="check">Interroge le serveur ; null = injoignable.</param>
/// <param name="notified">La dernière version déjà annoncée (gardée d'un lancement à l'autre).</param>
public sealed class UpdateWatcher(
    Func<Task<(UpdateStatus Status, string Version)?>> check,
    Func<bool> locked,
    Func<string?> notified,
    Action<string> remember,
    Action<UpdateStatus> notify,
    Func<DateTimeOffset> now)
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(6);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    private DateTimeOffset _next = DateTimeOffset.MinValue;
    private bool _busy;

    /// <summary>À appeler souvent (quelques minutes) : ne fait rien tant que ce n'est pas l'heure.</summary>
    public async Task TickAsync()
    {
        if (_busy || locked() || now() < _next) return;
        _busy = true;
        try
        {
            var result = await check();
            _next = now() + (result is null ? RetryAfter : Every);
            if (result is not var (status, version) || status == UpdateStatus.Ok || version == notified()) return;
            if (locked())
            {
                _next = DateTimeOffset.MinValue; // un verrou a démarré pendant la requête : redit après lui
                return;
            }
            remember(version);
            notify(status);
        }
        finally
        {
            _busy = false;
        }
    }
}
