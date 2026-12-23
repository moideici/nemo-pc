namespace NemoPc.Core.Ai;

/// <summary>
/// Combien d'appels au modèle une construction peut faire, en tout : essais, relances, changement de fournisseur et reprises compris. Un créneau du
/// planning a UN budget, gardé sur le disque (<see cref="GenerationLedgerStore.TryTakeCall"/>) : la préparation, le verrou et une reprise après
/// fermeture puisent dedans au lieu d'en ouvrir chacun un nouveau.
/// </summary>
public sealed class CallBudget
{
    /// <summary>Plafond de sécurité. Une séance réussie avec un petit modèle et des refus de vérification en a demandé 17 (23/12/2026).</summary>
    public const int PerTask = 20;
    /// <summary>En dessous, une construction ne peut plus aboutir : on ne la commence pas.</summary>
    public const int MinToStart = 3;

    private readonly Func<bool> _take;

    public CallBudget(Func<bool> take) => _take = take;

    public CallBudget(int max = PerTask)
    {
        var left = max;
        _take = () => Interlocked.Decrement(ref left) >= 0;
    }

    public ILlmClient Limit(ILlmClient client) => new Limited(client, this);

    private sealed class Limited(ILlmClient inner, CallBudget budget) : ILlmClient
    {
        public IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, CancellationToken ct = default) =>
            budget._take() ? inner.StreamAsync(request, ct) : throw new CallBudgetExhaustedException();
    }
}

public sealed class CallBudgetExhaustedException() : Exception("Budget d'appels à l'IA dépensé pour cette séance.");
