using NemoPc.Core.Ai;
using NemoPc.Core.Assistants;
using NemoPc.Core.Models;
using NemoPc.Locking;

namespace NemoPc;

/// <summary>
/// Construit une session avec Claude SANS verrouiller le PC et SANS rien montrer à l'écran : une fenêtre
/// WebView2 ordinaire, positionnée hors de l'écran (WebView2 a besoin d'une vraie fenêtre affichée pour
/// s'initialiser — voir LockWindow — un <c>Visibility.Hidden</c> pur n'est pas fiable). Utilisé pour la
/// pré-construction en arrière-plan (~5 min avant un créneau, voir SessionRunner) : à l'heure du créneau, la
/// session est déjà prête la plupart du temps, le verrou peut basculer dessus directement au lieu d'afficher
/// la conversation Claude.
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
                Log.Warn($"Construction native en arrière-plan sans résultat : {why}. La session sera construite à l'écran à l'heure du créneau.");
                return null;
            }
        }
        if (NativeBuildRun.BudgetSpent(slot))
        {
            // Pas de repli caché sur le site : ce serait encore un appel à l'IA, pour un créneau qui en a déjà trop fait.
            NativeTried = true;
            LastFailure = new BuildFailure(BuildFailureKind.Budget, "Budget d'appels dépensé.");
            return null;
        }

        var window = new LockWindow(locked: false, "Nemo — préparation")
        {
            AllowClose = true,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false,
            ShowActivated = false // ne prend pas le clavier à l'élève (préparation à tout moment)
        };
        try
        {
            window.Show(); // WebView2 ne s'initialise que dans une fenêtre déjà affichée (même hors écran)
            await window.InitializeAsync(window.Assistant.Host);
            window.Navigate(window.Assistant.NewChatUrl);
            var since = DateTimeOffset.Now;
            var prompt = written;
            var pick = ModelSettings.PickFor(window.Assistant, background: true); // arrière-plan : le plus petit modèle
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(window.Assistant.Adapt(prompt), pick));
            ModelSettings.ReportLater(window, pick, "construction en arrière-plan");
            return await waitForBuiltExerciseAsync(since, _ => { }, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Construction en arrière-plan impossible", ex);
            return null;
        }
        finally
        {
            window.AllowClose = true;
            window.Close();
        }
    }
}
