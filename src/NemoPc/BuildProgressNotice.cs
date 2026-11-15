using System.Windows.Threading;
using NemoPc.Core.Assistants;

namespace NemoPc;

/// <summary>
/// Pendant que Claude construit une session : affiche un texte vivant (temps écoulé) au lieu d'un message statique
/// (item 7), et bascule sur un message d'erreur visible dès que le poll du serveur échoue (item 8) — au lieu d'un
/// simple <see cref="Log.Warn"/> invisible pour l'utilisateur. Utilisé à la fois par le verrou (<c>LockController</c>)
/// et le mode libre (<c>SessionRunner</c>), d'où sa place à part.
/// </summary>
internal sealed class BuildProgressNotice : IDisposable
{
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly Action<string, string?> _show;

    /// <summary>
    /// Le bouton qui relance la construction (revue du tour 2, M5) : « Relancer » seul se lisait « relancer le PC » ou « recommencer ma séance ».
    /// Il n'apparaît qu'au bout d'une minute (ou dès une erreur) : avant, rien n'est bloqué.
    /// </summary>
    public const string RetryLabel = "Ça bloque ? Relancer la préparation";
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60);
    private readonly string _label;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? _error;

    /// <param name="label">Qui construit la session (« OpenAI… ») ; par défaut l'assistant du site.</param>
    /// <param name="show">Affiche le texte, avec le libellé du bouton de relance (null : pas encore de bouton).</param>
    public BuildProgressNotice(Action<string, string?> show, AssistantSite? assistant = null, string? label = null)
    {
        _show = show;
        _label = label ?? (assistant ?? AssistantSite.Current).Label;
        _timer.Tick += (_, _) => Render();
        _timer.Start();
        Render();
    }

    /// <summary>À appeler après chaque tentative de vérification : message d'erreur, ou null si elle a réussi.</summary>
    public void ReportStatus(string? error) => _error = error;

    private void Render()
    {
        var elapsed = DateTimeOffset.Now - _startedAt;
        var retry = _error is not null || elapsed >= RetryAfter ? RetryLabel : null;
        _show(_error is not null
            ? $"Nemo attend ta séance ({elapsed:m\\:ss}). {_error}"
            : elapsed >= TimeSpan.FromMinutes(10)
                ? $"{_label} met du temps — Nemo attend toujours ta séance ({(int)elapsed.TotalMinutes}:{elapsed.Seconds:00})."
                : $"{_label} prépare ta séance… ({elapsed:m\\:ss})", retry);
    }

    public void Dispose() => _timer.Stop();
}
