namespace NemoPc.Core.Ai;

/// <summary>Faut-il jouer le petit son « séance prête » ? Oui seulement pour une séance publiée, si le réglage est activé, hors mode Concentration et hors heures calmes. Jamais pour un échec ni une annulation.</summary>
public static class ReadySoundPolicy
{
    public static bool ShouldPlay(bool published, bool enabled, bool focusActive, bool quietNow) => published && enabled && !focusActive && !quietNow;
}
