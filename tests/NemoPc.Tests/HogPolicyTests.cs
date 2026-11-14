using NemoPc.Core.Focus;

namespace NemoPc.Tests;

public class HogPolicyTests
{
    private static ProcSample P(int pid, string name, double cpu = 0, bool window = true, string? path = null) => new(pid, name, path, window, cpu);

    [Fact]
    public void Un_jeu_du_dossier_Steam_est_ferme_doucement_puis_force_a_la_passe_suivante()
    {
        var policy = new HogPolicy();
        var game = P(10, "Hades", 5, true, @"D:\SteamLibrary\steamapps\common\Hades\x64\Hades.exe");
        var first = Assert.Single(policy.Evaluate([game]));
        Assert.Equal(HogReason.Game, first.Reason);
        Assert.False(first.Escalate);
        var second = Assert.Single(policy.Evaluate([game]));
        Assert.True(second.Escalate);
    }

    [Theory]
    [InlineData("cs2")]
    [InlineData("VALORANT")]
    [InlineData("RobloxPlayerBeta")]
    public void Les_jeux_connus_sont_reconnus_par_leur_nom(string name)
        => Assert.Single(new HogPolicy().Evaluate([P(1, name)]));

    [Fact]
    public void Un_jeu_est_ferme_meme_sans_fenetre_visible_mais_pas_un_processus_calme_sans_fenetre()
    {
        var policy = new HogPolicy();
        Assert.Single(policy.Evaluate([P(1, "cs2", 0, window: false)]));
        Assert.Empty(policy.Evaluate([P(2, "monservice", 90, window: false)]));
    }

    [Fact]
    public void Le_systeme_nemo_et_les_outils_de_travail_ne_sont_jamais_touches()
    {
        var policy = new HogPolicy();
        foreach (var name in new[] { "explorer", "dwm", "NemoPc", "msedgewebview2", "devenv", "claude", "svchost", "MsMpEng" })
            for (var i = 0; i < 10; i++) Assert.Empty(policy.Evaluate([P(5, name, 99)]));
    }

    [Fact]
    public void Un_processus_lourd_n_est_vise_qu_apres_plusieurs_mesures_soutenues()
    {
        var policy = new HogPolicy(heavySamples: 3);
        var heavy = P(7, "zen", 80);
        Assert.Empty(policy.Evaluate([heavy]));
        Assert.Empty(policy.Evaluate([heavy]));
        var v = Assert.Single(policy.Evaluate([heavy]));
        Assert.Equal(HogReason.SustainedHeavy, v.Reason);
        Assert.False(v.Escalate); // fermeture douce d'abord : l'app peut proposer d'enregistrer
        Assert.True(Assert.Single(policy.Evaluate([heavy])).Escalate); // encore là et encore lourd : forcé
    }

    [Fact]
    public void Un_pic_isole_ne_compte_pas()
    {
        var policy = new HogPolicy(heavySamples: 3);
        Assert.Empty(policy.Evaluate([P(7, "zen", 90)]));
        Assert.Empty(policy.Evaluate([P(7, "zen", 5)])); // retombé : le compteur repart de zéro
        Assert.Empty(policy.Evaluate([P(7, "zen", 90)]));
        Assert.Empty(policy.Evaluate([P(7, "zen", 90)]));
    }

    [Fact]
    public void Les_exceptions_de_l_eleve_sont_respectees_avec_ou_sans_exe()
    {
        var policy = new HogPolicy(["MonJeu.exe"]);
        Assert.Empty(policy.Evaluate([P(1, "monjeu", 0, true, @"C:\Program Files\Steam\steamapps\common\MonJeu\monjeu.exe")]));
    }

    [Fact]
    public void Un_processus_disparu_est_oublie_son_numero_reutilise_repart_de_zero()
    {
        var policy = new HogPolicy(heavySamples: 2);
        Assert.Empty(policy.Evaluate([P(7, "zen", 90)]));
        policy.Evaluate([]); // le processus 7 n'existe plus
        Assert.Empty(policy.Evaluate([P(7, "autre", 90)]));
    }
}
