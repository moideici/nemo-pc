using NemoPc.Core.Locking;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class LockPauseTests
{
    private static LockSession Slot(int minutes = 40) => new(Session("s1", Now, minutes), Now);

    [Fact]
    public void Une_pause_demandee_est_accordee_cinq_minutes_sans_toucher_a_l_heure_de_fin()
    {
        var s = Slot();
        var p = new LockPause();
        Assert.True(p.TryBeginRequest(s, Now.AddMinutes(10)));
        var until = p.Grant(s, Now.AddMinutes(10), 5);
        p.EndRequest();
        Assert.Equal(Now.AddMinutes(15), until);
        Assert.True(p.Active);
        Assert.Equal(1, p.Taken);
        Assert.Equal(Now.AddMinutes(40), s.EndsAt); // le créneau ne s'allonge pas
    }

    [Fact]
    public void La_pause_est_tronquee_a_l_heure_de_fin_du_creneau()
    {
        var s = Slot(40);
        var p = new LockPause();
        var until = p.Grant(s, Now.AddMinutes(38), 5);
        Assert.Equal(s.EndsAt, until);
    }

    [Fact]
    public void La_pause_se_termine_a_son_heure_et_le_verrou_reprend()
    {
        var s = Slot();
        var p = new LockPause();
        p.Grant(s, Now, 5);
        Assert.False(p.Tick(Now.AddMinutes(4)));
        Assert.Equal(TimeSpan.FromMinutes(1), p.Remaining(Now.AddMinutes(4)));
        Assert.True(p.Tick(Now.AddMinutes(5)));
        Assert.False(p.Active);
        Assert.False(p.Tick(Now.AddMinutes(6))); // une seule fois
    }

    [Fact]
    public void Pas_de_deuxieme_pause_pendant_une_pause_ni_de_double_demande()
    {
        var s = Slot();
        var p = new LockPause();
        Assert.True(p.TryBeginRequest(s, Now));
        Assert.Equal(PauseRefusal.RequestInFlight, p.Check(s, Now));
        Assert.False(p.TryBeginRequest(s, Now));
        p.Grant(s, Now, 5);
        p.EndRequest();
        Assert.Equal(PauseRefusal.AlreadyPaused, p.Check(s, Now.AddMinutes(1)));
        p.Resume();
        Assert.Equal(PauseRefusal.None, p.Check(s, Now.AddMinutes(6)));
    }

    [Fact]
    public void Pas_de_pause_dans_la_derniere_minute_ni_apres_la_fin()
    {
        var s = Slot(40);
        var p = new LockPause();
        Assert.Equal(PauseRefusal.SlotEnding, p.Check(s, Now.AddMinutes(39).AddSeconds(30)));
        s.Tick(Now.AddMinutes(41));
        Assert.Equal(PauseRefusal.NotLocked, p.Check(s, Now.AddMinutes(41)));
    }

    [Fact]
    public void Reprise_anticipee_ne_rend_pas_la_sortie_deja_comptee()
    {
        var s = Slot();
        var p = new LockPause();
        p.Grant(s, Now, 5);
        p.Resume();
        Assert.False(p.Active);
        Assert.Equal(1, p.Taken);
    }

    [Theory]
    [InlineData(null, "Sortie d'urgence (5 min)")]
    [InlineData(2, "Sortie d'urgence (5 min · 2 restantes)")]
    [InlineData(1, "Sortie d'urgence (5 min · 1 restante)")]
    [InlineData(0, "Plus de sortie d'urgence aujourd'hui")]
    public void Libelle_du_bouton(int? remaining, string expected) => Assert.Equal(expected, LockPause.ButtonLabel(5, remaining));

    /// <summary>Vocabulaire commun (rapport de style, C3) : « Pause » est la pause du lecteur web, qui ne libère rien. Aucun texte du bouton
    /// natif, qui libère le PC et consomme une sortie du jour, ne doit pouvoir se lire « Pause ».</summary>
    [Fact]
    public void Le_bouton_natif_ne_s_appelle_jamais_pause()
    {
        var texts = new List<string> { LockPause.ConfirmLabel, LockPause.RequestingLabel, LockPause.FailedLabel, LockPause.DeniedLabel(true), LockPause.DeniedLabel(false) };
        texts.AddRange(new int?[] { null, 0, 1, 2 }.Select(n => LockPause.ButtonLabel(5, n)));
        texts.AddRange(Enum.GetValues<PauseRefusal>().Select(LockPause.RefusalText));
        foreach (var text in texts)
        {
            Assert.DoesNotContain("pause", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("sortie d'urgence", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Horloge_de_pause() => Assert.Equal("4:05", LockPause.Clock(TimeSpan.FromSeconds(245)));

    [Theory]
    [InlineData(true, false, true)]   // verrou, page sans compte à rebours : pastille native
    [InlineData(true, true, false)]   // la page affiche déjà le temps restant : pas de doublon
    [InlineData(false, false, false)] // fenêtre libre : jamais
    public void Pastille_native_selon_ce_que_la_page_affiche(bool locked, bool page, bool expected) =>
        Assert.Equal(expected, LockBarPolicy.ShowCountdown(locked, page));

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, true, false)]  // verrou libéré (page de résultats)
    [InlineData(false, false, true, false)] // fenêtre libre
    [InlineData(true, false, false, false)] // pas de route de pause branchée
    public void Bouton_de_pause_seulement_sous_verrou(bool locked, bool released, bool wired, bool expected) =>
        Assert.Equal(expected, LockBarPolicy.ShowPause(locked, released, wired));
}
