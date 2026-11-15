using System.Runtime.CompilerServices;

namespace NemoPc.Tests;

/// <summary>
/// La 2e fenêtre du double écran (WPF, hors du projet de tests) ne doit jamais prendre le clavier en s'ouvrant : essai réel du 15/11/2026
/// (0.1.142), elle prenait le premier plan à l'ouverture et à chaque « Séparer », et les touches de l'élève partaient dans la copie.
/// </summary>
public class DocsWindowSourceTests
{
    private static string Source([CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", "Locking", "DocsWindow.cs")));

    [Fact]
    public void La_seconde_fenetre_ne_prend_pas_le_clavier_en_s_ouvrant()
    {
        var src = Source();
        Assert.Contains("ShowActivated = false;", src);
        // Seule FocusPage (Alt+K, « Brouillon » sur la question) l'active.
        Assert.Equal(1, src.Split("Activate();").Length - 1);
    }
}
