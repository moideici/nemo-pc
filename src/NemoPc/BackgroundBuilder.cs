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
    /// <summary>Essais complets de la construction native (chacun a déjà ses reprises internes : panne passagère, limite de débit, brief trop gros, bascule de fournisseur).</summary>
    private const int NativeAttempts = 3;
    private static readonly TimeSpan[] NativeRetryDelays = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90)];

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
        // Fournisseur natif prêt (le chemin par défaut) : aucune fenêtre, même cachée. Une erreur passagère (réseau, « erreur interne » du serveur) est
        // retentée, avec ses propres reprises à l'intérieur (voir BuildOrchestrator) ; si tout échoue, on rend la main (null) : le verrou construit alors
        // normalement, à l'écran, avec le texte en direct. Avant, on retombait sur une WebView2 posée hors de l'écran, qui échouait sans rien dire (« no-button »).
        // `slot` : le créneau du planning, passé à la commande (`creneau:`), au brief (`slot`) ET ajouté à la publication si le modèle l'oublie.
        var written = ClaudeBuildPrompt.BuildPromptText(reason, minutes, endsAt, subject, slot: slot);
        for (var attempt = 1; attempt <= NativeAttempts; attempt++)
        {
            using var native = NativeBuildRun.TryStart(written, background: true, slot: slot, title: title);
            if (native is null) break;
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
            Log.Warn($"Construction native en arrière-plan sans résultat (essai {attempt}/{NativeAttempts}) : {why}.");
            // Réessayer ne sert à rien quand il faut d'abord agir (clé refusée, jeton Nemo expiré, aucun fournisseur) : on le dit tout de suite.
            if (attempt >= NativeAttempts || native.Failure is { Remedy: not "reessayer" }) break;
            try { await Task.Delay(NativeRetryDelays[Math.Min(attempt - 1, NativeRetryDelays.Length - 1)], ct); } catch (OperationCanceledException) { return null; }
        }
        if (NativeTried)
        {
            Log.Warn("Construction native en arrière-plan abandonnée : la session sera construite à l'écran à l'heure du créneau.");
            return null;
        }

        var window = new LockWindow(locked: false, "Nemo — préparation")
        {
            AllowClose = true,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false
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
