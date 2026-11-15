namespace NemoPc.Core.Focus;

/// <summary>
/// Les processus que Nemo ne ferme JAMAIS, quel que soit le mode (surveillance des programmes lourds pendant un verrou, mode
/// inclusion « école », limite de temps d'une app) : système et session Windows, sécurité, outils d'accessibilité, et tout ce
/// qui tourne depuis le dossier Windows ou hors de la session de l'élève (services, session 0, autre utilisateur). Une règle
/// par nom ne suffit pas (la liste n'est jamais complète) : le chemin et la session sont aussi contrôlés.
/// </summary>
public static class CriticalProcesses
{
    public static readonly IReadOnlySet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // noyau, session, ouverture de session
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost",
        "dwm", "logonui", "userinit", "lockapp", "consent", "spoolsv", "wudfhost", "dllhost", "conhost", "sihost", "taskhostw", "ctfmon",
        "audiodg", "runtimebroker", "backgroundtaskhost", "applicationframehost",
        // bureau et interface Windows
        "explorer", "searchhost", "searchindexer", "searchapp", "startmenuexperiencehost", "shellexperiencehost", "textinputhost",
        "tabtip", "systemsettings", "displayswitch",
        // sécurité et mises à jour
        "msmpeng", "nissrv", "mpdefendercoreservice", "mpcmdrun", "securityhealthservice", "securityhealthsystray", "securityhealthhost",
        "smartscreen", "msiexec", "trustedinstaller", "tiworker", "wuauclt", "taskmgr",
        // accessibilité : ne jamais retirer à l'élève un outil dont il a besoin pour lire ou écrire
        "osk", "magnify", "narrator", "atbroker", "utilman", "sethc", "voiceaccess",
        // Nemo lui-même
        "nemopc", "nemopchostshelper", "msedgewebview2",
    };

    public static string Normalize(string? name)
    {
        var n = (name ?? "").Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }

    /// <param name="sessionId">Session Windows du processus (-1 = inconnue).</param>
    /// <param name="currentSession">Session de l'app (celle de l'élève ; -1 = ne pas contrôler).</param>
    /// <param name="windowsDir">Dossier Windows (C:\Windows) ; null = ne pas contrôler.</param>
    public static bool IsProtected(string? name, string? path, int sessionId, int currentSession, string? windowsDir)
    {
        if (Names.Contains(Normalize(name))) return true;
        if (sessionId == 0) return true; // services
        if (currentSession >= 0 && sessionId >= 0 && sessionId != currentSession) return true; // autre session, autre utilisateur
        if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(windowsDir) && IsUnder(path, windowsDir)) return true;
        return false;
    }

    private static bool IsUnder(string path, string root)
    {
        try
        {
            var full = Path.GetFullPath(path.Replace('/', '\\'));
            var parent = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            return full.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true; // chemin illisible : dans le doute, on ne touche pas
        }
    }
}
