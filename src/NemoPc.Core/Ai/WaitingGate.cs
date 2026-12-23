namespace NemoPc.Core.Ai;

/// <summary>
/// L'écran d'attente d'une fenêtre : un seul endroit décide s'il peut s'afficher. Il s'ouvre au début d'une génération, se ferme dès qu'elle
/// réussit, et une ligne du journal arrivée après (BeginInvoke en retard) ne le rouvre pas : son ticket n'est plus valable.
/// </summary>
public sealed class WaitingGate
{
    private int _current;
    private bool _closed = true;

    /// <summary>Une génération commence : le ticket à présenter pour afficher ses lignes.</summary>
    public int Begin()
    {
        _closed = false;
        return ++_current;
    }

    /// <summary>Cette génération a-t-elle encore le droit de montrer l'écran d'attente ?</summary>
    public bool Accepts(int ticket) => !_closed && ticket == _current;

    /// <summary>Réussie, abandonnée ou remplacée : plus rien d'elle ne s'affiche.</summary>
    public void Close() => _closed = true;

    /// <summary>La page d'une séance (ou d'une fiche) : l'afficher vaut réussite, l'écran d'attente n'a plus rien à dire.</summary>
    public static bool IsExercisePage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
        (uri.AbsolutePath.Contains("/exercise/", StringComparison.Ordinal) || uri.AbsolutePath.Contains("/fiche/", StringComparison.Ordinal));
}
