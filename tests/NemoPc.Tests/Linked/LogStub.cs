namespace NemoPc;

/// <summary>Remplace le journal de l'app (WPF, hors du projet de tests) pour les fichiers liés comme LocalBlocklistServer.</summary>
internal static class Log
{
    public static void Info(string message) { }
    public static void Warn(string message) { }
}
