namespace NemoPc;

/// <summary>
/// Ce que le build permet. Les options de développement (<c>--dev</c> : Échap ×3 sort du verrou ; <c>--test-*</c>,
/// <c>--self-complete</c>, aperçus, configuration par variables d'environnement) n'existent que dans un build Debug
/// (<c>dotnet build</c> / <c>dotnet run</c> en local) : le binaire Release de la CI, celui installé chez l'élève, les ignore
/// (voir <see cref="Core.Startup.DevFlags"/>).
/// </summary>
internal static class BuildFlags
{
#if DEBUG
    public const bool DevToolsAllowed = true;
#else
    public const bool DevToolsAllowed = false;
#endif

#if NEMO_PERF
    /// <summary>Build de mesure (<c>-p:NemoPerfProbe=true</c>, scripts/perf.ps1), jamais celui de la CI : une instance isolée (dossier de
    /// données, serveur et port de test par variables d'environnement) qui ne touche ni au fichier hosts, ni au démarrage avec Windows.</summary>
    public static readonly bool PerfProbe = true;
#else
    public static readonly bool PerfProbe = false;
#endif

    public static string? DevEnvironment(string name) =>
        PerfProbe && name is "NEMO_PC_DATA" or "NEMO_PC_URL" or "NEMO_PC_TOKEN" or "NEMO_PC_PORT" ? Environment.GetEnvironmentVariable(name)
        : Core.Startup.DevFlags.Environment(name, DevToolsAllowed, Environment.GetEnvironmentVariable);
}
