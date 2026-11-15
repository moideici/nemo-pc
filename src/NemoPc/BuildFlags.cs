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

    public static string? DevEnvironment(string name) =>
        Core.Startup.DevFlags.Environment(name, DevToolsAllowed, Environment.GetEnvironmentVariable);
}
