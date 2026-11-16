using System.Reflection;

namespace NemoPc;

/// <summary>Ce que la CI grave dans NemoPc.exe au moment du build (attributs d'assemblage, voir NemoPc.csproj et pc-build.yml).</summary>
internal static class BuildInfo
{
    /// <summary>Empreinte de l'ensemble des fichiers du surveillant (<see cref="Core.Security.HelperDigest"/>) ; vide pour un build local.</summary>
    public static string? HelperDigest { get; } = typeof(BuildInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "NemoHelperDigest")?.Value;
}
