namespace NemoPc;

/// <summary>Où l'app range ses fichiers. NEMO_PC_DATA redirige tout (tests, essais) sans toucher à la vraie configuration.</summary>
internal static class AppPaths
{
    public static string DataDir { get; } = Environment.GetEnvironmentVariable("NEMO_PC_DATA") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NemoPc");

    public static string Config => Path.Combine(DataDir, "config.json");
    public static string State => Path.Combine(DataDir, "state.json");
    public static string PlanCache => Path.Combine(DataDir, "plan-cache.json");
    public static string LogFile => Path.Combine(DataDir, "nemo-pc.log");
    public static string WebViewData => Path.Combine(DataDir, "webview");
}
