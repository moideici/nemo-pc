using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class ReleaseNotesTests
{
    private static ReleaseNote Note(string id) => new(id, "2026-11-03", "Titre " + id, [new ReleaseHighlight(null, "t", "x")]);

    [Fact]
    public void Pas_d_affichage_a_la_toute_premiere_installation_mais_l_id_est_retenu()
    {
        var d = ReleaseNotes.Decide([Note("c"), Note("b")], null, firstInstall: true);
        Assert.Empty(d.Show);
        Assert.Equal("c", d.MarkSeen);
    }

    [Fact]
    public void Deja_vu_rien_a_faire()
    {
        Assert.Equal(NotesDecision.Nothing, ReleaseNotes.Decide([Note("c"), Note("b")], "c", false));
        Assert.Equal(NotesDecision.Nothing, ReleaseNotes.Decide([], null, false));
    }

    [Fact]
    public void Une_nouvelle_entree_s_affiche_avec_les_entrees_manquees_plus_recentes_d_abord()
    {
        var d = ReleaseNotes.Decide([Note("d"), Note("c"), Note("b"), Note("a")], "b", false);
        Assert.Equal(["d", "c"], d.Show.Select(n => n.Id));
        Assert.Null(d.MarkSeen);
    }

    [Fact]
    public void Jamais_plus_de_trois_entrees()
    {
        var d = ReleaseNotes.Decide([Note("e"), Note("d"), Note("c"), Note("b"), Note("a")], "a", false);
        Assert.Equal(3, d.Show.Count);
        Assert.Equal("e", d.Show[0].Id);
    }

    [Fact]
    public void Ancienne_installation_sans_id_retenu_ou_id_inconnu_montre_la_plus_recente_seulement()
    {
        Assert.Equal(["c"], ReleaseNotes.Decide([Note("c"), Note("b")], null, firstInstall: false).Show.Select(n => n.Id));
        Assert.Equal(["c"], ReleaseNotes.Decide([Note("c"), Note("b")], "zzz", false).Show.Select(n => n.Id));
    }

    [Fact]
    public void Lecture_du_fichier_tolerante()
    {
        var json = """
        [
          {"id":"2026-11-03-x","date":"2026-11-03","title":"Une","highlights":[{"icon":"✨","title":"A","text":"a"},{"title":"","text":""},{"title":"B","text":"b"}]},
          {"id":"2026-11-03-x","title":"Doublon"},
          {"title":"Sans id"},
          {"id":"y","title":""},
          42
        ]
        """;
        var notes = ReleaseNotes.Parse(json);
        var one = Assert.Single(notes);
        Assert.Equal(2, one.Highlights.Count);
        Assert.Equal("✨", one.Highlights[0].Icon);
        Assert.Null(one.Highlights[1].Icon);
        Assert.Empty(ReleaseNotes.Parse("pas du json"));
        Assert.Empty(ReleaseNotes.Parse("{}"));
        Assert.Empty(ReleaseNotes.Parse(null));
    }

    [Fact]
    public void Preferences_locales_aller_retour()
    {
        var back = LocalPrefsData.Parse(new LocalPrefsData { LastSeenNotesId = "x", ReduceMotion = true }.Serialize());
        Assert.Equal("x", back.LastSeenNotesId);
        Assert.True(back.ReduceMotion);
        Assert.Null(LocalPrefsData.Parse("{illisible").LastSeenNotesId);
    }

    [Fact]
    public void Le_vrai_fichier_de_notes_est_lisible_et_la_plus_recente_est_en_tete()
    {
        var notes = ReleaseNotes.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ReleaseNotes.json")));
        Assert.NotEmpty(notes);
        Assert.All(notes, n => Assert.NotEmpty(n.Highlights));
        // plus récente en premier : les dates ne montent jamais en descendant la liste
        Assert.Equal(notes.OrderByDescending(n => n.Date, StringComparer.Ordinal).Select(n => n.Id), notes.Select(n => n.Id));
    }
}
