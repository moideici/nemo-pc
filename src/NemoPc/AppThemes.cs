using System.Windows.Threading;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Le thème d'écran de l'app : lit le choix (« auto » ou un thème) et la dernière série de jours connue dans les préférences locales, résout le thème à appliquer
/// (<see cref="NativeThemes.Resolve"/>) et le donne à <see cref="Charte"/>. Appelé au lancement (la série vient du cache), quand les chiffres de l'accueil arrivent
/// (<c>streak</c> de /api/me/overview, la série du jeu), quand le choix change et au changement de jour (un thème de fête, voir <see cref="NativeThemeEvents"/>, passe au-dessus de tous les autres
/// tant que « Thèmes de fête automatiques » est actif).
/// </summary>
internal static class AppThemes
{
    public static int StreakDays => LocalPrefs.Current.StreakDays;

    /// <summary>Le jour (date de Paris) pris en compte ; testable en le fixant.</summary>
    internal static Func<DateOnly> Today { get; set; } = () => NativeThemeEvents.ParisToday(DateTimeOffset.UtcNow);

    /// <summary>La fête en cours (date de Paris) si les thèmes de fête sont actifs, sinon null.</summary>
    public static NativeThemeEvent? ActiveFestive => LocalPrefs.Current.FestiveThemes ? NativeThemeEvents.ActiveEvent(Today()) : null;

    /// <summary>Interface unique : plus de thème à choisir, le thème de base est toujours l'interface d'origine (id vide) ; seules les fêtes changent les couleurs.</summary>
    public static NativeTheme Chosen => NativeThemes.ById("");

    /// <summary>Le thème réellement appliqué : la fête en cours, sinon le thème de la série.</summary>
    public static NativeTheme Current => ActiveFestive?.ToTheme() ?? Chosen;

    /// <summary>Applique le thème qui convient maintenant ; sans effet si c'est déjà lui.</summary>
    public static void Apply() => Charte.ApplyTheme(Current);

    /// <summary>La série vient d'être relue : retenue pour le prochain lancement, et le thème suit (un thème se débloque tout seul).</summary>
    public static void SetStreak(int days)
    {
        if (days != LocalPrefs.Current.StreakDays) LocalPrefs.Update(p => p with { StreakDays = Math.Max(0, days) });
        Apply();
    }

    /// <summary>La couleur d'accent de l'interface unique (voir <see cref="NativeAppearance.Accents"/>) : appliquée tout de suite.</summary>
    public static void SetAccent(string hex)
    {
        LocalPrefs.Update(p => p with { Accent = NativeAppearance.NormalizeAccent(hex) });
        Charte.AccentChanged();
    }

    public static void SetFont(string key)
    {
        LocalPrefs.Update(p => p with { FontFamily = key is "serif" or "system" or "mono" ? key : "default" });
        Charte.RefreshFonts();
    }

    public static void SetAnimLevel(string level) => LocalPrefs.Update(p => p with { AnimLevel = level is "none" or "marked" ? level : "sobre" });

    /// <summary>« Thèmes de fête automatiques » : activé ou coupé, le thème suit tout de suite.</summary>
    public static void SetFestive(bool enabled)
    {
        LocalPrefs.Update(p => p with { FestiveThemes = enabled });
        Apply();
    }

    private static DispatcherTimer? _dayTimer;
    private static DateOnly _lastDay;

    /// <summary>
    /// Surveille le changement de jour (minuit à Paris, ou réveil du PC) : une fête qui commence ou finit change le thème à chaud, comme un changement de choix. Une minute de précision
    /// suffit, et le minuteur survit à la mise en veille (il compare des dates, il n'attend pas minuit). À appeler une fois, depuis le fil de l'interface.
    /// </summary>
    public static void StartDayWatcher()
    {
        if (_dayTimer is not null) return;
        _lastDay = Today();
        _dayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _dayTimer.Tick += (_, _) =>
        {
            try
            {
                var today = Today();
                if (today == _lastDay) return;
                _lastDay = today;
                Apply();
            }
            catch (Exception ex)
            {
                Log.Error("Thèmes de fête : le changement de jour a échoué.", ex);
            }
        };
        _dayTimer.Start();
    }
}
