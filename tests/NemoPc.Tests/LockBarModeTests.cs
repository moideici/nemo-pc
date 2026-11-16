using System.Runtime.CompilerServices;
using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>
/// Barre native du verrou (15/11/2026) : en double écran, l'habillage prenait la moitié de la hauteur de l'écran 1. Quand la page a
/// signé le contrat de verrou (elle montre le temps restant et la sortie), la barre se réduit à la pause d'urgence, ou disparaît.
/// Elle reste complète dès que la page ne montre pas le temps (page qui ne charge pas, hors ligne, erreur) ou qu'un avis est à lire.
/// </summary>
public class LockBarModeTests
{
    [Theory]
    //          verrou released page   avis   pause  attendu
    [InlineData(true,  false,   true,  false, false, LockBarMode.Hidden)]  // lecteur de séance, rien d'autre à offrir
    [InlineData(true,  false,   true,  false, true,  LockBarMode.Compact)] // vrai verrou : la pause d'urgence reste, en petit
    [InlineData(true,  false,   false, false, true,  LockBarMode.Full)]    // page qui ne montre pas le temps (erreur, hors ligne, claude.ai…)
    [InlineData(true,  false,   false, false, false, LockBarMode.Full)]
    [InlineData(true,  false,   true,  true,  true,  LockBarMode.Full)]    // avis à lire (connexion perdue, série pas finie)
    [InlineData(true,  true,    true,  false, false, LockBarMode.Full)]    // verrou libéré : page de résultats et « Retour à Claude »
    [InlineData(false, false,   true,  false, false, LockBarMode.Full)]    // fenêtre ordinaire : inchangée
    public void Hauteur_de_la_barre_selon_ce_que_la_page_montre(bool locked, bool released, bool page, bool notice, bool pause, LockBarMode expected) =>
        Assert.Equal(expected, LockBarPolicy.Mode(locked, released, page, notice, pause));

    [Fact]
    public void Le_temps_restant_est_toujours_visible_quelque_part()
    {
        // Barre masquée ou compacte (sans pastille native) seulement si la page affiche le temps ; sinon la pastille native est là.
        foreach (var page in new[] { true, false })
        foreach (var notice in new[] { true, false })
        foreach (var pause in new[] { true, false })
        {
            var mode = LockBarPolicy.Mode(true, false, page, notice, pause);
            var nativeClock = mode == LockBarMode.Full && LockBarPolicy.ShowCountdown(true, page);
            Assert.True(page || nativeClock, $"page={page} avis={notice} pause={pause}");
        }
    }

    // Revue du tour 2 (M4) : « reste 22:22 » se lisait comme une heure, juste à côté de l'heure de fin.
    [Theory]
    [InlineData(1342, "Fin à 22:13 · encore 23 min")]
    [InlineData(1320, "Fin à 22:13 · encore 22 min")]
    [InlineData(95, "Fin à 22:13 · encore 1 min 35 s")]
    [InlineData(42, "Fin à 22:13 · encore 42 s")]
    [InlineData(3600, "Fin à 22:13 · encore 1 h")]
    [InlineData(5130, "Fin à 22:13 · encore 1 h 26")]
    [InlineData(0, "Fin à 22:13")]
    public void Le_temps_restant_ne_ressemble_jamais_a_une_heure(int seconds, string expected)
    {
        var end = new DateTimeOffset(new DateTime(2026, 11, 15, 22, 13, 0, DateTimeKind.Local));
        Assert.Equal(expected, LockBarPolicy.CountdownText(TimeSpan.FromSeconds(seconds), end));
    }

    private static string WebShimSource([CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", "WebShim.cs")));

    [Fact]
    public void La_page_signe_le_contrat_par_un_element_de_verrou_visible()
    {
        var src = WebShimSource();
        // seulement les éléments DU LECTEUR (jauge #session-exit, pastille #pb-pill), jamais un [data-nemo-lock] venu du contenu
        Assert.Contains("var ids = ['session-exit', 'pb-pill'];", src);
        Assert.DoesNotContain("querySelector('#nemo-session .session-lock, [data-nemo-lock]')", src);
        Assert.Contains("querySelectorAll('#' + ids[i]).length !== 1", src); // un doublon d'identifiant : personne n'est cru
        Assert.Contains("!el.hidden", src);                                    // jauge masquée faute d'heure de fin : pas de signature
        Assert.Contains("setInterval(probeLock", src);                         // revu pendant la page (jauge qui apparaît ou disparaît)
    }
}
