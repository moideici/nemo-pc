using System.Runtime.CompilerServices;

namespace NemoPc.Tests;

/// <summary>Règle de session de décembre 2026 : le verrou en panne ne demande jamais un clic de plus, et une réponse tardive n'est jamais « perdue ».</summary>
public class SessionSansVerrouSourceTests
{
    private static string Runner([CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", "SessionRunner.cs")));

    [Fact]
    public void Verrou_en_panne_la_seance_s_ouvre_sans_clic_de_plus()
    {
        var src = Runner();
        Assert.DoesNotContain("Clique pour ouvrir une séance sans verrou", src);
        Assert.Contains("FreeInsteadAsync", src);
    }

    [Fact]
    public void Aucun_message_ne_dit_qu_une_reponse_tardive_est_perdue()
    {
        var src = Runner();
        Assert.DoesNotContain("réponses perdues", src, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tes réponses sont gardées", src);
    }
}
