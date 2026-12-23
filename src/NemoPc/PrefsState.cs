using System.IO;
using NemoPc.Core.Api;

namespace NemoPc;

/// <summary>
/// Les préférences communes du profil (mode confort, heures calmes) vues par l'app PC : une copie dans le dossier de données (appliquée dès le
/// lancement, avant tout affichage), remise à jour depuis le serveur à chaque lecture du planning. Le réglage se fait UNE fois, sur le site.
/// Côté PC, le mode confort applique le thème (clair / sombre forcé) au prochain affichage ; les heures calmes coupent les annonces
/// (révision du jour, préavis) — jamais le verrou, qui suit le planning.
/// </summary>
internal static class PrefsState
{
    private static readonly string CacheFile = Path.Combine(AppPaths.DataDir, "prefs.json");
    private static readonly object Gate = new();

    public static SharedPrefs Current { get; private set; } = SharedPrefs.Default;

    /// <summary>Lit la copie locale et applique le thème forcé (à appeler avant la première fenêtre). Illisible = réglages par défaut.</summary>
    public static void LoadCached()
    {
        try
        {
            if (File.Exists(CacheFile)) Current = SharedPrefs.Parse(File.ReadAllText(CacheFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Préférences communes illisibles : " + ex.Message);
        }
        ApplyTheme(Current);
    }

    /// <summary>Garde les préférences reçues du serveur ; le thème forcé s'applique à la prochaine fenêtre.</summary>
    public static void Save(SharedPrefs prefs)
    {
        lock (Gate)
        {
            Current = prefs;
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                // Même forme que la réponse du serveur : relue telle quelle par SharedPrefs.Parse au prochain lancement.
                File.WriteAllText(CacheFile, System.Text.Json.JsonSerializer.Serialize(new
                {
                    prefs = new
                    {
                        comfort = new { text = prefs.Comfort.Text, spacing = prefs.Comfort.Spacing, contrast = prefs.Comfort.Contrast, motion = prefs.Comfort.Motion, theme = prefs.Comfort.Theme },
                        quiet = new { enabled = prefs.Quiet.Enabled, from = prefs.Quiet.From, to = prefs.Quiet.To }
                    }
                }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Préférences communes non enregistrées : " + ex.Message);
            }
        }
        ApplyTheme(prefs);
    }

    private static void ApplyTheme(SharedPrefs prefs)
    {
        // NEMO_THEME (outil de développement) l'emporte sur le réglage du profil.
        if (Environment.GetEnvironmentVariable("NEMO_THEME") is { Length: > 0 }) return;
        if (prefs.Comfort.ForcedDark is { } dark) Charte.IsDark = dark;
    }

    public static bool QuietNow() => Current.Quiet.IsQuietAt(DateTimeOffset.Now);
}

/// <summary>La version installée et ce que le serveur en dit (latest.json de maj.moideici.tech) : l'accueil et une notification préviennent d'une mise à jour.</summary>
internal static class UpdateState
{
    public static string? Installed { get; private set; }
    public static UpdateStatus Status { get; private set; } = UpdateStatus.Ok;

    /// <summary>« 0.1.4 » lue dans version.txt à côté de l'exécutable (écrit par le CI) ; null pour un build local.</summary>
    public static string? ReadInstalled()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "version.txt");
            return VersionCheck.InstalledFrom(File.Exists(path) ? File.ReadAllText(path) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>La dernière version publiée, telle que vue à la dernière vérification réussie.</summary>
    public static string? Latest { get; private set; }

    /// <summary>null = serveur de mises à jour injoignable : on garde ce qu'on savait.</summary>
    public static async Task<(UpdateStatus Status, string Version)?> CheckAsync()
    {
        Installed = ReadInstalled();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            var latest = await ServerUpdate.GetLatestAsync(http);
            Status = VersionCheck.Status(Installed, latest);
            Latest = latest.Version;
            return (Status, latest.Version);
        }
        catch (UpdateFailedException)
        {
            return null;
        }
    }
}
