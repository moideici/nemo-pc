using NemoPc.Core.Api;
using NemoPc.Locking;

namespace NemoPc;

internal sealed record ExamScanOutcome(bool Done, int Found);

/// <summary>
/// La détection des contrôles, en arrière-plan : une conversation avec l'assistant dans une fenêtre hors écran (comme <see cref="BackgroundBuilder"/>),
/// avec le PLUS PETIT modèle, qui lit les énoncés de mes devoirs et déclare lui-même les contrôles annoncés (outils declare_exam / finish_exam_scan du
/// serveur, voir nemo-https/src/examScan.js). L'app attend le témoin du serveur (GET /api/exams/scan) : sans lui au bout de quelques minutes (assistant non
/// connecté, page changée…), elle abandonne sans bruit et réessaiera plus tard. Rien n'est publié, aucune session ne démarre.
/// </summary>
internal sealed class ExamScanner
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    public async Task<ExamScanOutcome> ScanAsync(NemoApiClient api, CancellationToken ct)
    {
        // Fournisseur natif choisi et prêt : aucune fenêtre, et un seul essai (le site de l'assistant ne sert que sans fournisseur natif).
        using (var native = NativeBuildRun.TryStart(ClaudeBuildPrompt.BuildScanPromptText(), background: true, scan: true))
        {
            if (native is not null)
            {
                var since = DateTimeOffset.Now;
                var until = since + Timeout;
                while (DateTimeOffset.Now < until && !native.Failed.IsCompleted)
                {
                    try { await Task.Delay(Poll, ct); }
                    catch (OperationCanceledException) { return new ExamScanOutcome(false, 0); }
                    try
                    {
                        var status = await api.GetExamScanAsync(ct);
                        if (status.At is { } at && at >= since.AddSeconds(-5)) return new ExamScanOutcome(true, status.Found);
                    }
                    catch (NemoApiException)
                    {
                        // le serveur ne répond pas pour l'instant : on réessaie jusqu'à l'échéance
                    }
                }
                Log.Warn("Détection des contrôles sans résultat : nouvel essai demain.");
                return new ExamScanOutcome(false, 0);
            }
        }

        var window = new LockWindow(locked: false, "Nemo — détection des contrôles")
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
            var started = DateTimeOffset.Now;
            var pick = ModelSettings.PickFor(window.Assistant, background: true);
            _ = window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(window.Assistant.Adapt(ClaudeBuildPrompt.BuildScanPromptText()), pick));
            ModelSettings.ReportLater(window, pick, "détection des contrôles");
            var deadline = started + Timeout;
            while (DateTimeOffset.Now < deadline)
            {
                await Task.Delay(Poll, ct);
                try
                {
                    var status = await api.GetExamScanAsync(ct);
                    if (status.At is { } at && at >= started.AddSeconds(-5)) return new ExamScanOutcome(true, status.Found);
                }
                catch (NemoApiException)
                {
                    // le serveur ne répond pas pour l'instant : on réessaie jusqu'à l'échéance
                }
            }
            Log.Warn("Détection des contrôles : l'assistant n'a pas terminé à temps (non connecté, ou la page a changé).");
            return new ExamScanOutcome(false, 0);
        }
        catch (OperationCanceledException)
        {
            return new ExamScanOutcome(false, 0);
        }
        catch (Exception ex)
        {
            Log.Error("Détection des contrôles impossible", ex);
            return new ExamScanOutcome(false, 0);
        }
        finally
        {
            window.AllowClose = true;
            window.Close();
        }
    }
}
