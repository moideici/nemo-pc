using NemoPc.Core.Api;

namespace NemoPc.Tests;

public class SubjectCleanerTests
{
    private static SubjectCard Card(string subject, int sessions, string? lastAt, double? latest = 0.5, string trend = "flat") =>
        new(subject, 0, latest, trend, [], sessions, lastAt);

    [Theory]
    [InlineData("Révisions multi-matières")]
    [InlineData("révision multi-matières")]
    [InlineData("Multi matières")]
    [InlineData("Révision")]
    [InlineData("divers")]
    [InlineData("Session de révision")]
    [InlineData("")]
    public void Ce_qui_n_est_pas_une_matiere_est_ecarte(string label) => Assert.True(SubjectCleaner.IsGeneric(label));

    [Theory]
    [InlineData("Maths")]
    [InlineData("SVT")]
    [InlineData("Histoire-Géo")]
    public void Les_vraies_matieres_restent(string label) => Assert.False(SubjectCleaner.IsGeneric(label));

    [Fact]
    public void Variantes_d_ecriture_fusionnees_resultats_gardes()
    {
        var cleaned = SubjectCleaner.Clean([
            Card("Maths", 4, "2026-10-22T09:00:00Z", 0.8, "up"),
            Card("mathématiques", 2, "2026-10-20T09:00:00Z", 0.4),
            Card("Histoire", 1, "2026-10-19T09:00:00Z"),
            Card("Histoire-Géo", 3, "2026-10-21T09:00:00Z", 0.9)
        ]);
        Assert.Equal(2, cleaned.Count);
        var maths = cleaned.Single(c => SubjectCleaner.Key(c.Subject).StartsWith("math"));
        Assert.Equal(6, maths.Sessions);          // tous les résultats comptent
        Assert.Equal(0.8, maths.Latest);          // le dernier score est celui de la plus récente
        Assert.Equal("up", maths.Trend);
        Assert.Equal(4, cleaned.Single(c => c.Subject.StartsWith("Histoire")).Sessions);
    }

    [Fact]
    public void Jamais_plus_de_douze_cartes_les_plus_recentes_d_abord_et_les_generiques_disparaissent()
    {
        var cards = Enumerable.Range(1, 40).Select(i => Card($"Titre de séance numéro {i}", 1, $"2026-10-{(i % 28) + 1:00}T08:00:00Z")).ToList();
        cards.Add(Card("Révisions multi-matières", 9, "2026-10-30T08:00:00Z"));
        var cleaned = SubjectCleaner.Clean(cards);
        Assert.Equal(SubjectCleaner.MaxCards, cleaned.Count);
        Assert.DoesNotContain(cleaned, c => c.Subject.Contains("multi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void L_accueil_ne_montre_que_des_cartes_nettoyees()
    {
        const string json = """
            {"subjects":[
              {"subject":"Révisions multi-matières","accent":1,"latest":0.91,"trend":"flat","points":[0.9],"sessions":2,"lastAt":"2026-10-22T08:00:00Z"},
              {"subject":"révision multi-matières","accent":2,"latest":0.89,"trend":"new","points":[0.89],"sessions":1,"lastAt":"2026-10-22T09:00:00Z"},
              {"subject":"Maths","accent":3,"latest":0.8,"trend":"up","points":[0.8],"sessions":4,"lastAt":"2026-10-21T08:00:00Z"}
            ]}
            """;
        var overview = Overview.Parse(json);
        Assert.Equal(["Maths"], overview.Subjects.Select(s => s.Subject).ToArray());
    }
}
