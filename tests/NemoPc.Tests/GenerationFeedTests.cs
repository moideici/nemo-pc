using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class GenerationFeedTests
{
    private sealed class Clock
    {
        public DateTimeOffset Now = new(2026, 12, 22, 14, 4, 10, TimeSpan.Zero);
        public DateTimeOffset Read() => Now;
    }

    [Fact]
    public void Un_outil_a_une_ligne_qui_passe_de_en_cours_a_fini_avec_sa_duree()
    {
        var clock = new Clock();
        var feed = new GenerationFeed(clock.Read);
        feed.Add(new AgentToolStarted("read_class_course", """{"path":"secret/cours.md"}"""));
        var running = Assert.Single(feed.Entries);
        Assert.True(running.Running);
        Assert.Equal('→', running.Symbol);
        clock.Now += TimeSpan.FromMilliseconds(1200);
        feed.Add(new AgentToolFinished("read_class_course", true, "contenu du cours"));
        var done = Assert.Single(feed.Entries);
        Assert.False(done.Running);
        Assert.Equal(TimeSpan.FromMilliseconds(1200), done.Duration);
        Assert.EndsWith("✓ Lit un cours de la classe · 1,2 s", done.Line());
    }

    [Fact]
    public void Un_outil_refuse_est_marque_en_echec_sans_afficher_son_resultat()
    {
        var feed = new GenerationFeed();
        feed.Add(new AgentToolStarted("publish_session", """{"dryRun":false}"""));
        feed.Add(new AgentToolFinished("publish_session", false, "Composition refusée : il manque une étude de document.", """{"dryRun":false}"""));
        var text = feed.Render();
        Assert.Contains("✗ Publie la séance", text);
        Assert.DoesNotContain("Composition", text);
    }

    [Fact]
    public void Le_journal_suit_l_ordre_reel_sans_etape_inventee()
    {
        var feed = new GenerationFeed();
        foreach (var e in new AgentEvent[]
        {
            new AgentModelStarted("m"), new AgentModelFinished("m", true),
            new AgentToolStarted("prepare_full_session", "{}"), new AgentToolFinished("prepare_full_session", true, ""),
            new AgentModelStarted("m"), new AgentModelFinished("m", true),
            new AgentToolStarted("publish_session", """{"dryRun":true}"""), new AgentToolFinished("publish_session", true, "", """{"dryRun":true}"""),
        }) feed.Add(e);
        Assert.Equal(["Appel au modèle (m)", "Prépare la séance complète", "Appel au modèle (m)", "Vérifie la séance"], feed.Entries.Select(x => x.Text));
        Assert.All(feed.Entries, x => Assert.False(x.Running));
    }

    [Fact]
    public void Une_fin_sans_debut_n_invente_aucune_ligne()
    {
        var feed = new GenerationFeed();
        feed.Add(new AgentToolFinished("get_stats", true, ""));
        feed.Add(new AgentModelFinished("m", true));
        Assert.Empty(feed.Entries);
    }

    [Fact]
    public void Un_appel_au_modele_interrompu_est_en_echec()
    {
        var feed = new GenerationFeed();
        feed.Add(new AgentModelStarted("m"));
        feed.Add(new AgentModelFinished("m", false));
        var entry = Assert.Single(feed.Entries);
        Assert.Equal('✗', entry.Symbol);
    }

    [Fact]
    public void Les_fragments_de_texte_ne_changent_pas_le_journal()
    {
        var feed = new GenerationFeed();
        Assert.False(feed.Add(new AgentText("Je prépare la séance sur l'énergie.")));
        Assert.False(feed.Add(new AgentToolArgs("publish_session", "{\"items\":")));
        Assert.False(feed.Add(new AgentNote("résultat volumineux")));
        Assert.Equal("", feed.Render());
        Assert.Equal(0, feed.Version);
    }

    [Fact]
    public void Un_outil_inconnu_garde_son_nom_brut_et_les_arguments_ne_sont_jamais_montres()
    {
        var feed = new GenerationFeed();
        feed.Add(new AgentToolStarted("outil_nouveau", """{"jeton":"sk-secret","cours":"Mon cours privé"}"""));
        var text = feed.Render();
        Assert.Contains("outil_nouveau", text);
        Assert.DoesNotContain("sk-secret", text);
        Assert.DoesNotContain("privé", text);
    }

    [Fact]
    public void Les_bascules_et_les_infos_ont_leur_symbole()
    {
        var feed = new GenerationFeed();
        feed.Note(FeedKind.Info, "OpenAI · gpt-6-luna · effort medium");
        feed.Note(FeedKind.Switch, "OpenAI : panne passagère — nouvel essai dans 6 s");
        var text = feed.Render();
        Assert.Contains("· OpenAI · gpt-6-luna · effort medium", text);
        Assert.Contains("⇄ OpenAI : panne passagère", text);
    }

    [Fact]
    public void Publier_un_brouillon_verifie_se_distingue_de_le_corriger()
    {
        Assert.Equal("Corrige le brouillon", GenerationFeed.Label("edit_session_draft", """{"changes":[{"op":"set"}]}"""));
        Assert.Equal("Publie le brouillon", GenerationFeed.Label("edit_session_draft", """{"changes":[],"dryRun":false}"""));
    }

    [Fact]
    public void Un_journal_vide_reste_vide()
    {
        Assert.Equal("", new GenerationFeed().Render());
    }
}
