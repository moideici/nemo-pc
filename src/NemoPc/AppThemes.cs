using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Le thème d'écran de l'app : lit le choix (« auto » ou un thème) et la dernière série de jours connue dans les préférences locales, résout le thème à appliquer
/// (<see cref="NativeThemes.Resolve"/>) et le donne à <see cref="Charte"/>. Appelé au lancement (la série vient du cache), quand les chiffres de l'accueil arrivent
/// (<c>streakDays</c> de /api/me/overview) et quand le choix change.
/// </summary>
internal static class AppThemes
{
    public static int StreakDays => LocalPrefs.Current.StreakDays;

    public static NativeTheme Current => NativeThemes.Resolve(LocalPrefs.Current.ThemeChoice, StreakDays);

    /// <summary>Applique le thème qui convient maintenant ; sans effet si c'est déjà lui.</summary>
    public static void Apply() => Charte.ApplyTheme(Current);

    /// <summary>La série vient d'être relue : retenue pour le prochain lancement, et le thème suit (un thème se débloque tout seul).</summary>
    public static void SetStreak(int days)
    {
        if (days != LocalPrefs.Current.StreakDays) LocalPrefs.Update(p => p with { StreakDays = Math.Max(0, days) });
        Apply();
    }

    public static void Choose(string choice)
    {
        LocalPrefs.Update(p => p with { ThemeChoice = NativeThemes.NormalizeChoice(choice) });
        Apply();
    }
}
