using System.Text.Json;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class PhibyCircuitTests
{
    // Pile 12 V (le + côté A), R1 = 100 Ω (A→B), fil (B→C), R2 = 200 Ω (C→D) : 12 / 300 = 0,04 A dans la boucle.
    private const string Series = """
        {"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":2,"y":0},{"id":"C","x":2,"y":2},{"id":"D","x":0,"y":2}],
         "edges":[{"id":"e1","from":"A","to":"B","comp":{"type":"resistor","label":"R1","ohms":100}},
                  {"id":"e2","from":"B","to":"C"},
                  {"id":"e3","from":"C","to":"D","comp":{"type":"resistor","label":"R2","ohms":200}},
                  {"id":"e4","from":"D","to":"A","comp":{"type":"battery","volts":12}}]}
        """;

    private static JsonElement Circuit(string json = Series) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Le_courant_et_les_tensions_d_une_boucle_en_serie()
    {
        var c = Circuit();
        Assert.Equal(0.04, PhibyCircuit.Measure(c, new CircuitMeasure("i", "e1", "fwd"))!.Value, 9);
        Assert.Equal(-0.04, PhibyCircuit.Measure(c, new CircuitMeasure("i", "e1", "back"))!.Value, 9);
        Assert.Equal(-4, PhibyCircuit.Measure(c, new CircuitMeasure("u", "e1", "fwd"))!.Value, 9); // V(B) − V(A)
        Assert.Equal(4, PhibyCircuit.Measure(c, new CircuitMeasure("u", "e1", "back"))!.Value, 9);
        Assert.Equal(12, PhibyCircuit.Measure(c, new CircuitMeasure("u", "e4", "fwd"))!.Value, 9);
        Assert.Equal(0, PhibyCircuit.Measure(c, new CircuitMeasure("u", "e2", "fwd"))!.Value, 9); // un fil : pas de tension
    }

    [Fact]
    public void Deux_resistances_en_parallele()
    {
        // Pile 10 V ; R1 = 100 Ω et R2 = 400 Ω en parallèle entre B et D.
        var c = Circuit("""
            {"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":2,"y":0},{"id":"C","x":4,"y":0},{"id":"D","x":0,"y":2},{"id":"E","x":2,"y":2},{"id":"F","x":4,"y":2}],
             "edges":[{"id":"w1","from":"A","to":"B"},
                      {"id":"r1","from":"B","to":"E","comp":{"type":"resistor","ohms":100}},
                      {"id":"w2","from":"B","to":"C"},
                      {"id":"r2","from":"C","to":"F","comp":{"type":"resistor","ohms":400}},
                      {"id":"w3","from":"F","to":"E"},
                      {"id":"w4","from":"E","to":"D"},
                      {"id":"bat","from":"D","to":"A","comp":{"type":"battery","volts":10}}]}
            """);
        Assert.Equal(0.1, PhibyCircuit.Measure(c, new CircuitMeasure("i", "r1", "fwd"))!.Value, 9);
        Assert.Equal(0.025, PhibyCircuit.Measure(c, new CircuitMeasure("i", "r2", "fwd"))!.Value, 9);
        Assert.Equal(0.125, PhibyCircuit.Measure(c, new CircuitMeasure("i", "bat", "fwd"))!.Value, 9);
    }

    [Fact]
    public void Non_resoluble_ou_inconnu_donne_null()
    {
        var diode = Circuit(Series.Replace("\"type\":\"resistor\",\"label\":\"R1\",\"ohms\":100", "\"type\":\"diode\""));
        Assert.Null(PhibyCircuit.Measure(diode, new CircuitMeasure("i", "e3", "fwd")));
        Assert.Null(PhibyCircuit.Measure(Circuit(), new CircuitMeasure("i", "nope", "fwd")));
        // un interrupteur ouvert : plus de courant
        var open = Circuit(Series.Replace("{\"id\":\"e2\",\"from\":\"B\",\"to\":\"C\"}", "{\"id\":\"e2\",\"from\":\"B\",\"to\":\"C\",\"comp\":{\"type\":\"switch\",\"closed\":false}}"));
        Assert.Equal(0, PhibyCircuit.Measure(open, new CircuitMeasure("i", "e1", "fwd"))!.Value, 9);
    }

    [Theory]
    [InlineData("""{"nodes":[{"id":"A","x":0,"y":0}],"edges":[]}""")]
    [InlineData("""{"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":1,"y":1}],"edges":[{"id":"e","from":"A","to":"B"},{"id":"f","from":"B","to":"A"}]}""")] // non alignés
    [InlineData("""{"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":9,"y":0}],"edges":[{"id":"e","from":"A","to":"B"},{"id":"f","from":"B","to":"A"}]}""")] // hors grille
    [InlineData("""{"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":1,"y":0}],"edges":[{"id":"e","from":"A","to":"B","comp":{"type":"resistor","ohms":-5}},{"id":"f","from":"B","to":"A"}]}""")]
    [InlineData("""{"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":1,"y":0}],"edges":[{"id":"e","from":"A","to":"B","comp":{"type":"<script>"}},{"id":"f","from":"B","to":"A"}]}""")]
    public void Un_schema_invalide_est_refuse(string json) => Assert.NotNull(PhibyCircuit.Problem(Circuit(json)));

    [Fact]
    public void Un_schema_valide_passe()
    {
        Assert.Null(PhibyCircuit.Problem(Circuit()));
        Assert.NotNull(PhibyCircuit.Normalize(Circuit()));
    }

    private static string Reply(string question) => "{\"title\":\"T\",\"questions\":[" + question + "]}";

    [Fact]
    public void La_valeur_d_une_question_avec_measure_est_calculee_et_pas_celle_de_l_ia()
    {
        var q = "{\"kind\":\"numeric\",\"prompt\":\"Intensité dans R1 ?\",\"answer\":999,\"circuit\":" + Series.Replace("]}\n", "]").TrimEnd().TrimEnd('}') + ",\"measure\":{\"quantity\":\"i\",\"edge\":\"e1\"}}}";
        var (_, questions) = PhibyTestPrompt.Parse(Reply(q));
        var parsed = Assert.Single(questions);
        Assert.Equal(0.04, parsed.Answer, 9);
        Assert.Equal("A", parsed.Unit); // unité par défaut de l'intensité
        Assert.Contains("mA", parsed.UnitChoices);
        Assert.Equal(2, parsed.TolerancePct);
        Assert.NotNull(parsed.Circuit);
        // 40 mA, bonne unité : juste ; 0,04 avec l'unité A : juste
        Assert.True(NumericAnswer.Check(parsed, "0,04", "A").Ok);
        Assert.False(NumericAnswer.Check(parsed, "40", "A").Ok);
    }

    [Fact]
    public void Question_avec_measure_non_resoluble_ou_schema_invalide_ecartee()
    {
        var bad = "{\"kind\":\"numeric\",\"prompt\":\"x\",\"circuit\":{\"nodes\":[{\"id\":\"A\",\"x\":0,\"y\":0}],\"edges\":[]}}";
        Assert.Empty(PhibyTestPrompt.Parse(Reply(bad)).Questions);
        var diode = Series.Replace("\"type\":\"resistor\",\"label\":\"R1\",\"ohms\":100", "\"type\":\"diode\"");
        var q = "{\"kind\":\"numeric\",\"prompt\":\"x\",\"circuit\":" + diode.TrimEnd().TrimEnd('}') + ",\"measure\":{\"quantity\":\"i\",\"edge\":\"e3\"}}}";
        Assert.Empty(PhibyTestPrompt.Parse(Reply(q)).Questions);
    }

    [Fact]
    public void Un_qcm_peut_porter_un_schema_sans_mesure()
    {
        var q = "{\"kind\":\"qcm\",\"prompt\":\"Quel est le dipôle n°1 ?\",\"choices\":[\"Résistance\",\"Diode\"],\"correctIndex\":0,\"circuit\":" + Series.Trim() + "}";
        var parsed = Assert.Single(PhibyTestPrompt.Parse(Reply(q)).Questions);
        Assert.Equal("qcm", parsed.Kind);
        Assert.NotNull(parsed.Circuit);
        Assert.Null(PhibyTestPrompt.Parse(Reply("{\"kind\":\"qcm\",\"prompt\":\"p\",\"choices\":[\"a\",\"b\"],\"correctIndex\":0}")).Questions.Single().Circuit);
    }

    [Fact]
    public void Le_prompt_reserve_le_circuit_a_la_physique_et_aux_si_et_interdit_de_recopier_un_calcul()
    {
        var prompt = PhibyTestPrompt.Build(new TestSpec(), "Physique-chimie", hasContext: false);
        Assert.Contains("\"circuit\"", prompt);
        Assert.Contains("UNIQUEMENT en physique-chimie ou en sciences de l'ingénieur", prompt);
        Assert.Contains("NE METS PAS « answer »", prompt);
        Assert.Contains("ne recopie jamais un résultat de calcul", prompt);
    }
}
