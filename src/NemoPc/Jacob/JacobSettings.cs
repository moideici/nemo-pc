using System.IO;
using NemoPc.Core.Homework;

namespace NemoPc.Jacob;

/// <summary>
/// Les réglages de Jacob (voir <see cref="JacobPrefs"/>) : lus au premier accès, réécrits à chaque changement (fichier <c>jacob.json</c>). Chaque changement prévient les abonnés
/// (<see cref="Changed"/>) : le raccourci, la page et la disposition suivent tout de suite, sans redémarrage. Même schéma que <c>PhibyWindowSettings</c>.
/// </summary>
internal static class JacobSettings
{
    private static readonly object Gate = new();
    private static JacobPrefs? _current;

    public static event Action? Changed;

    public static JacobPrefs Current
    {
        get
        {
            lock (Gate)
            {
                if (_current is null)
                {
                    try { _current = JacobPrefs.Parse(File.Exists(AppPaths.JacobPrefs) ? File.ReadAllText(AppPaths.JacobPrefs) : null); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Warn("Réglages de Jacob illisibles : " + ex.Message);
                        _current = JacobPrefs.Default;
                    }
                }
                return _current;
            }
        }
    }

    /// <param name="notify">faux pour une mémoire silencieuse (largeur tirée, disposition retenue) qui ne doit pas tout redessiner</param>
    public static void Update(Func<JacobPrefs, JacobPrefs> change, bool notify = true)
    {
        lock (Gate)
        {
            _current = change(Current).Normalized();
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllText(AppPaths.JacobPrefs, _current.Serialize());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Réglages de Jacob non enregistrés : " + ex.Message);
            }
        }
        if (notify) Changed?.Invoke();
    }
}
