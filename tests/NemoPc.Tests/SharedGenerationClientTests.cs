using System.Runtime.CompilerServices;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;

namespace NemoPc.Tests;

public sealed class SharedGenerationClientTests
{
    private sealed class LeaseStore : IGenerationLeaseClient
    {
        private readonly object _gate = new();
        private string? _holder;
        public int Renewals;
        public bool FailClaims;

        public Task<GenerationLeaseResponse> ClaimOrRenewGenerationLeaseAsync(string deviceId, string leaseId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (FailClaims) throw new NemoApiException(0, "offline");
            lock (_gate)
            {
                if (_holder is null || _holder == leaseId)
                {
                    if (_holder == leaseId) Interlocked.Increment(ref Renewals);
                    _holder = leaseId;
                    return Task.FromResult(new GenerationLeaseResponse(true));
                }
                return Task.FromResult(new GenerationLeaseResponse(false, 1));
            }
        }

        public Task<bool> ReleaseGenerationLeaseAsync(string deviceId, string leaseId, CancellationToken ct = default)
        {
            lock (_gate)
            {
                if (_holder != leaseId) return Task.FromResult(false);
                _holder = null;
                return Task.FromResult(true);
            }
        }

        public bool IsFree { get { lock (_gate) return _holder is null; } }
    }

    private sealed class CountingClient : ILlmClient
    {
        private int _active;
        public int MaximumActive;
        public int Calls;

        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            var active = Interlocked.Increment(ref _active);
            int observed;
            while (active > (observed = Volatile.Read(ref MaximumActive)) && Interlocked.CompareExchange(ref MaximumActive, active, observed) != observed) { }
            try
            {
                await Task.Delay(60, ct);
                yield return new TextDelta("ok");
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }

    private static readonly LlmRequest Request = new("model", "medium", "system", [LlmMessage.User("question")], []);

    [Fact]
    public async Task Quinze_appareils_d_un_profil_n_envoient_qu_un_appel_au_modele_a_la_fois()
    {
        var leases = new LeaseStore();
        var model = new CountingClient();
        var clients = Enumerable.Range(0, 15).Select(i => new SharedGenerationClient(model, leases, $"pc-{i}", heartbeatInterval: TimeSpan.FromMilliseconds(15))).ToArray();

        await Task.WhenAll(clients.Select(Collect));

        Assert.Equal(15, model.Calls);
        Assert.Equal(1, model.MaximumActive);
        Assert.True(leases.Renewals > 0, "le détenteur garde son bail pendant un flux long");
        Assert.True(leases.IsFree, "chaque appel libère son bail");
    }

    [Fact]
    public async Task Panne_du_serveur_de_coordination_refuse_l_appel_modele()
    {
        var leases = new LeaseStore { FailClaims = true };
        var model = new CountingClient();
        var client = new SharedGenerationClient(model, leases, "pc-1");

        await Assert.ThrowsAsync<NemoApiException>(async () => await Collect(client));

        Assert.Equal(0, model.Calls);
    }

    private static async Task Collect(ILlmClient client)
    {
        await foreach (var _ in client.StreamAsync(Request)) { }
    }
}
