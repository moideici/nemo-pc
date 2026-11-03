using System.IO;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// Les réglages de la fenêtre de Phiby (voir <see cref="PhibyWindowPrefs"/>) : lus au premier accès, réécrits à chaque changement. Chaque changement
/// prévient les abonnés (<see cref="Changed"/>) : le panneau se replace et se redessine tout de suite, sans redémarrage.
/// </summary>
internal static class PhibyWindowSettings
{
    private static readonly object Gate = new();
    private static PhibyWindowPrefs? _current;

    public static event Action? Changed;

    /// <summary>Une commande des réglages (« preset:wide », « reset », « focus-test ») : le contrôleur de Phiby l'exécute.</summary>
    public static event Action<string>? CommandRequested;

    public static void Command(string command) => CommandRequested?.Invoke(command);

    public static PhibyWindowPrefs Current
    {
        get
        {
            lock (Gate)
            {
                if (_current is null)
                {
                    try { _current = PhibyWindowPrefs.Parse(File.Exists(AppPaths.PhibyWindowPrefs) ? File.ReadAllText(AppPaths.PhibyWindowPrefs) : null); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Warn("Réglages de la fenêtre de Phiby illisibles : " + ex.Message);
                        _current = PhibyWindowPrefs.Default;
                    }
                }
                return _current;
            }
        }
    }

    /// <param name="notify">faux pour une mémoire silencieuse (largeur tirée, position libre) qui ne doit pas replacer la fenêtre</param>
    public static void Update(Func<PhibyWindowPrefs, PhibyWindowPrefs> change, bool notify = true)
    {
        lock (Gate)
        {
            _current = change(Current).Normalized();
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllText(AppPaths.PhibyWindowPrefs, _current.Serialize());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Réglages de la fenêtre de Phiby non enregistrés : " + ex.Message);
            }
        }
        if (notify) Changed?.Invoke();
    }
}
