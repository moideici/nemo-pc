using System.Runtime.CompilerServices;
using NemoPc.Core.Api;

namespace NemoPc.Core.Ai;

/// <summary>
/// Sérialise les appels au modèle entre les appareils d'un profil grâce au bail durable de Nemo. Si le serveur de coordination
/// ne répond pas, l'appel échoue sans contacter le fournisseur ; si le bail est perdu pendant le flux, celui-ci est annulé.
/// </summary>
public sealed class SharedGenerationClient : ILlmClient, IModelLister
{
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);
    private const int MaxRetryDelayMs = 15_000;

    private readonly ILlmClient _inner;
    private readonly IGenerationLeaseClient _leases;
    private readonly string _deviceId;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _heartbeatInterval;

    public SharedGenerationClient(ILlmClient inner, IGenerationLeaseClient leases, string deviceId,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? heartbeatInterval = null)
    {
        _inner = inner;
        _leases = leases;
        _deviceId = deviceId;
        _delay = delay ?? ((span, ct) => Task.Delay(span, ct));
        _heartbeatInterval = heartbeatInterval ?? HeartbeatInterval;
    }

    /// <summary>Lire la liste des modèles n'est pas une génération : pas de bail, on passe au client enveloppé (s'il sait la lire).</summary>
    public Task<IReadOnlyList<CatalogModel>> ListModelsAsync(CancellationToken ct = default) =>
        _inner is IModelLister lister ? lister.ListModelsAsync(ct) : throw new LlmException("Ce fournisseur ne donne pas sa liste de modèles.");

    public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var leaseId = Guid.NewGuid().ToString("N");
        await WaitForLeaseAsync(leaseId, ct).ConfigureAwait(false);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? heartbeatFailure = null;
        var heartbeat = MaintainLeaseAsync(leaseId, linked, error => heartbeatFailure = error);
        try
        {
            await using var stream = _inner.StreamAsync(request, linked.Token).GetAsyncEnumerator(linked.Token);
            while (true)
            {
                bool hasNext;
                LlmEvent? evt = null;
                try
                {
                    hasNext = await stream.MoveNextAsync().ConfigureAwait(false);
                    if (hasNext) evt = stream.Current;
                }
                catch (OperationCanceledException) when (heartbeatFailure is not null && !ct.IsCancellationRequested)
                {
                    hasNext = false;
                }
                if (!hasNext) break;
                yield return evt!;
            }
        }
        finally
        {
            linked.Cancel();
            try { await heartbeat.ConfigureAwait(false); }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            try { await _leases.ReleaseGenerationLeaseAsync(_deviceId, leaseId, CancellationToken.None).ConfigureAwait(false); }
            catch { /* Le bail expire tout seul si le serveur ne répond plus. */ }
        }

        if (heartbeatFailure is not null && !ct.IsCancellationRequested)
            throw new LlmException("Le verrou partagé de génération a été perdu. Réessaie quand la connexion au serveur Nemo sera rétablie.", authProblem: true);
    }

    private async Task WaitForLeaseAsync(string leaseId, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var status = await _leases.ClaimOrRenewGenerationLeaseAsync(_deviceId, leaseId, ct).ConfigureAwait(false);
            if (status.Granted) return;
            var waitMs = Math.Clamp(status.RetryAfterMs ?? 5000, 1000, MaxRetryDelayMs);
            await _delay(TimeSpan.FromMilliseconds(waitMs), ct).ConfigureAwait(false);
        }
    }

    private async Task MaintainLeaseAsync(string leaseId, CancellationTokenSource linked, Action<Exception> failed)
    {
        try
        {
            while (true)
            {
                await _delay(_heartbeatInterval, linked.Token).ConfigureAwait(false);
                if (!(await _leases.ClaimOrRenewGenerationLeaseAsync(_deviceId, leaseId, linked.Token).ConfigureAwait(false)).Granted)
                {
                    failed(new InvalidOperationException("Le bail appartient désormais à un autre appareil."));
                    linked.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            failed(ex);
            linked.Cancel();
        }
    }
}
