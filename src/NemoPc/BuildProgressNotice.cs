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
    private readonly Action<string> _show;
    private readonly AssistantSite _assistant;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? _error;

    public BuildProgressNotice(Action<string> show, AssistantSite? assistant = null)
    {
        _show = show;
        _assistant = assistant ?? AssistantSite.Current;
        _timer.Tick += (_, _) => Render();
        _timer.Start();
        Render();
    }

    /// <summary>À appeler après chaque tentative de vérification : message d'erreur, ou null si elle a réussi.</summary>
    public void ReportStatus(string? error) => _error = error;

    private void Render()
    {
        var elapsed = DateTimeOffset.Now - _startedAt;
        _show(_error is not null
            ? $"Le serveur ne répond pas ({elapsed:m\\:ss}) : {_error}"
            : elapsed >= TimeSpan.FromMinutes(10)
                ? $"{_assistant.Label} met du temps — Nemo attend toujours ta session ({(int)elapsed.TotalMinutes}:{elapsed.Seconds:00})."
                : $"{_assistant.Label} prépare ta session… ({elapsed:m\\:ss})");
    }

    public void Dispose() => _timer.Stop();
}
