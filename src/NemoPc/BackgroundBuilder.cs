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
    private const int NativeAttempts = 2;
    private static readonly TimeSpan NativeRetryDelay = TimeSpan.FromSeconds(15);

    public async Task<string?> BuildAsync(
        BuildReason reason,
        int minutes,
        DateTimeOffset endsAt,
        Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> waitForBuiltExerciseAsync,
        CancellationToken ct,
        string? subject = null,
        string? slot = null,
        Action<string>? onPreview = null)
    {
        // Fournisseur natif choisi et prêt : aucune fenêtre, même cachée. Une erreur passagère (réseau, « erreur interne » du serveur) est
        // retentée une fois ; si ça échoue encore, on rend la main (null) : le verrou construit alors normalement, à l'écran, avec le
        // texte en direct. Avant, on retombait sur une WebView2 posée hors de l'écran, qui échouait sans rien dire (« no-button »).
        // `slot` : le créneau du planning, passé à la commande (`creneau:`) et au brief (`slot`) pour que les autres appareils ouvrent CETTE session.
        var written = ClaudeBuildPrompt.BuildPromptText(reason, minutes, endsAt, subject, slot: slot);
        var nativeTried = false;
        for (var attempt = 1; attempt <= NativeAttempts; attempt++)
        {
            using var native = NativeBuildRun.TryStart(written, background: true);
            if (native is null) break;
            nativeTried = true;
            if (onPreview is not null) native.PreviewChanged += onPreview; // le verrou peut montrer le texte en direct si la session arrive avant la fin
            using var linked = native.LinkTo(ct);
            try
            {
                var found = await waitForBuiltExerciseAsync(DateTimeOffset.Now, _ => { }, linked.Token);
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
            var why = native.Failed.IsCompletedSuccessfully ? native.Failed.Result : "aucune séance publiée";
            Log.Warn($"Construction native en arrière-plan sans résultat (essai {attempt}/{NativeAttempts}) : {why}.");
            if (attempt < NativeAttempts)
            {
                try { await Task.Delay(NativeRetryDelay, ct); } catch (OperationCanceledException) { return null; }
            }
        }
        if (nativeTried)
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
