using NemoPc.Core.Ai;
using NemoPc.Core.Assistants;
using NemoPc.Core.Models;

namespace NemoPc;

/// <summary>
/// Génère une séance sans verrou et sans aucune fenêtre, avec un fournisseur natif (préparation avant ou pendant un créneau, voir SessionRunner).
/// </summary>
internal sealed class BackgroundBuilder
{
    /// <summary>La cause du dernier échec de la construction native (null si elle n'a pas échoué, ou n'a pas été tentée) : de quoi dire pourquoi, en français, à l'élève.</summary>
    public BuildFailure? LastFailure { get; private set; }

    /// <summary>Un fournisseur natif a été essayé (donc le site de l'assistant ne l'a pas été).</summary>
    public bool NativeTried { get; private set; }

    public async Task<string?> BuildAsync(
        BuildReason reason,
        int minutes,
        DateTimeOffset endsAt,
        Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> waitForBuiltExerciseAsync,
        CancellationToken ct,
        string? subject = null,
        string? slot = null,
        Action<string>? onPreview = null,
        string? title = null)
    {
        // Fournisseur natif prêt (le chemin par défaut) : aucune fenêtre, même cachée. UNE construction : ses reprises et ses bascules sont dans
        // BuildOrchestrator, bornées par le budget d'appels du créneau. Si elle échoue on rend la main (null) : le verrou construit alors à l'écran.
        // La rejouer ici en entier répétait la même panne en payant à chaque fois.
        // `slot` : le créneau du planning, passé à la commande (`creneau:`), au brief (`slot`) ET ajouté à la publication si le modèle l'oublie.
        var written = ClaudeBuildPrompt.BuildPromptText(reason, minutes, endsAt, subject, slot: slot);
        using (var native = NativeBuildRun.TryStart(written, background: true, slot: slot, title: title))
        {
            if (native is not null)
            {
                NativeTried = true;
                LastFailure = null;
                if (onPreview is not null) native.PreviewChanged += onPreview; // le verrou peut montrer le texte en direct si la session arrive avant la fin
                using var linked = native.LinkTo(ct);
                try
                {
                    // Deux façons d'apprendre que la séance existe : le lien lu dans la réponse du serveur à la publication (immédiat, et c'est CELLE-LÀ),
                    // ou la détection par le serveur (/api/exercises/recent, créneau) comme avant.
                    var poll = waitForBuiltExerciseAsync(DateTimeOffset.Now, _ => { }, linked.Token);
                    _ = poll.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // jamais d'exception non observée
                    var finished = await Task.WhenAny(poll, native.Completed);
                    if (finished == native.Completed && native.Completed.IsCompletedSuccessfully && native.Completed.Result is { Published: true, Url: { Length: > 0 } url })
                    {
                        linked.Cancel();
                        return url;
                    }
                    var found = await poll;
                    if (found is not null) return found;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                if (ct.IsCancellationRequested) return null;
                LastFailure = native.Failure;
                var why = native.Failure?.Detail ?? (native.Failed.IsCompletedSuccessfully ? native.Failed.Result : "aucune séance publiée");
                Log.Warn($"Construction native en arrière-plan sans résultat : {why}. Nouvel essai plus tard, sans verrou.");
                return null;
            }
        }
        // Pas de repli sur la page de l'assistant : elle reste un choix de l'élève, hors verrou.
        NativeTried = true;
        LastFailure = NativeBuildRun.BudgetSpent(slot)
            ? new BuildFailure(BuildFailureKind.Budget, "Budget d'appels dépensé.")
            : new BuildFailure(BuildFailureKind.NoProvider, "Aucune IA connectée.");
        return null;
    }
}
