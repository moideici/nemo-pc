using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class GenerationFeedTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 18, 14, 4, 10, TimeSpan.Zero);

    [Fact]
    public void Un_outil_lance_puis_refuse_se_lit_avec_son_message()
    {
        var feed = new GenerationFeed(() => T);
        feed.Add(new AgentToolStarted("publish_session", "{}"));
        feed.Add(new AgentToolFinished("publish_session", false, "Composition refusée : il manque une étude de document."));
        var lines = feed.Render().Split('\n');
        Assert.Contains("→ Publie la séance", lines[0]);
        Assert.Contains("✗ Publie la séance : refusé — Composition refusée : il manque une étude de document.", lines[1]);
    }

    [Fact]
    public void Les_bascules_et_les_infos_ont_leur_symbole()
    {
        var feed = new GenerationFeed(() => T);
        feed.Note(FeedKind.Info, "OpenAI · gpt-6-luna · effort medium");
        feed.Note(FeedKind.Switch, "Compte « 28 » indisponible (token expired) → compte suivant");
        var text = feed.Render();
        Assert.Contains("· OpenAI · gpt-6-luna · effort medium", text);
        Assert.Contains("⇄ Compte « 28 » indisponible", text);
    }

    [Fact]
    public void Le_texte_ecrit_en_direct_vient_en_dernier()
    {
        var feed = new GenerationFeed(() => T);
        feed.Add(new AgentToolStarted("prepare_full_session", "{}"));
        feed.Add(new AgentText("Je prépare la séance sur l'énergie."));
        var text = feed.Render();
        Assert.True(text.IndexOf("→ Prépare la séance complète", StringComparison.Ordinal) < text.IndexOf("Je prépare la séance", StringComparison.Ordinal));
    }

    [Fact]
    public void Les_outils_de_lecture_ont_un_nom_en_francais_et_un_journal_vide_reste_vide()
    {
        Assert.Equal("Lit tes cours", GenerationFeed.Label("read_course"));
        Assert.Equal("", new GenerationFeed(() => T).Render());
    }
}
