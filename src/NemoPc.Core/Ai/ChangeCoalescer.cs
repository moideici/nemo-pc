namespace NemoPc.Core.Ai;

/// <summary>
/// Regroupe les changements rapprochés : mille appels à <see cref="Trigger"/> dans l'intervalle donnent UNE seule exécution de l'action, à la fin de l'intervalle
/// (elle lit alors l'état le plus récent). Sert à ne jamais pousser un rendu par fragment de texte vers l'interface. Sûr entre fils ; un déclenchement n'attend rien.
/// </summary>
public sealed class ChangeCoalescer(Action action, TimeSpan interval, Func<TimeSpan, Task>? delay = null)
{
    private int _pending;
    private readonly Func<TimeSpan, Task> _delay = delay ?? (span => Task.Delay(span));

    public void Trigger()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await _delay(interval).ConfigureAwait(false);
            Interlocked.Exchange(ref _pending, 0); // un déclenchement pendant l'action replanifie un tour
            try { action(); } catch (Exception) { /* un abonné fautif ne casse pas la génération */ }
        });
    }
}
