using System.Text.Json;
using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>
/// Contrat du relais double écran (15/11/2026) : la fenêtre de travail est la seule source de vérité ; le 2e écran affiche l'état reçu.
/// Vecteurs MIROIRS de nemo-https test/sessionDual.test.js (CONTRACT) : le relais de test à deux onglets (dual.js) et l'app trient pareil.
/// </summary>
public class DualSyncContractTests
{
    public static TheoryData<string?, string, string?> Contract => new()
    {
        { "work", """{"step":3,"total":10,"done":false,"clock":3006,"countdown":true,"combo":2,"best":4,"xp":25,"right":3,"answered":4,"from":"aside"}""",
            """{"step":3,"total":10,"done":false,"clock":3006,"countdown":true,"combo":2,"best":4,"xp":25,"right":3,"answered":4,"from":"work"}""" },
        { "work", """{"days":6,"exit":"locked","exitLabel":"Sortie à 18:40","exitFrac":0.4123}""", """{"days":6,"exit":"locked","exitLabel":"Sortie à 18:40","exitFrac":0.412,"from":"work"}""" },
        { "aside", """{"days":6,"exit":"free","exitLabel":"x","exitFrac":1}""", """{"from":"aside"}""" },
        { "work", """{"days":10000,"exit":"open","exitFrac":2}""", """{"from":"work"}""" },
        { "aside", """{"step":3,"clock":10,"combo":9,"xp":9}""", """{"step":3,"from":"aside"}""" },
        { "work", """{"cmd":"calc"}""", """{"cmd":"calc","from":"work"}""" },
        { "aside", """{"cmd":"calc"}""", """{"from":"aside"}""" },
        { "aside", """{"cmd":"jump","step":4}""", """{"step":4,"cmd":"jump","from":"aside"}""" },
        { "aside", """{"cmd":"jump"}""", """{"from":"aside"}""" },
        { "work", """{"cmd":"jump","step":1}""", """{"step":1,"from":"work"}""" },
        { "docs", """{"doc":2,"cmd":"calc","draft":"x"}""", """{"doc":2,"from":"docs"}""" },
        { "aside", """{"draft":"v = d / t"}""", """{"draft":"v = d / t","from":"aside"}""" },
        { "work", """{"clock":90000,"combo":-1,"xp":1.5,"total":0,"step":100}""", """{"from":"work"}""" },
        { null, """{"step":1,"from":"admin"}""", """{"step":1}""" },
        { null, """{"html":"<b>"}""", null }
    };

    [Theory]
    [MemberData(nameof(Contract))]
    public void Champs_connus_et_bornes_from_impose_par_la_fenetre(string? sender, string raw, string? expected)
    {
        var clean = DualScreen.SanitizeSync(raw, sender);
        if (expected is null) { Assert.Null(clean); return; }
        Assert.NotNull(clean);
        Assert.Equal(Flatten(expected), Flatten(clean!));
    }

    [Fact]
    public void Version_du_contrat_annoncee_a_la_page()
        // nemo-https (sessionDual.js) n'emploie l'état partagé et les commandes que si state.contract >= 2 : une app plus ancienne
        // (qui filtrerait ces champs) garde l'ancien comportement au lieu d'un 2e écran figé sur « --:-- ».
        => Assert.Equal(2, DualScreen.Contract);

    [Fact]
    public void La_phrase_de_sortie_est_bornee()
    {
        Assert.Equal("""{"from":"work"}""", DualScreen.SanitizeSync(JsonSerializer.Serialize(new { exitLabel = new string('a', 161) }), "work"));
        Assert.Contains("exitLabel", DualScreen.SanitizeSync(JsonSerializer.Serialize(new { exitLabel = new string('a', 160) }), "work"));
    }

    [Fact]
    public void Le_brouillon_est_borne()
    {
        Assert.Equal("""{"from":"aside"}""", DualScreen.SanitizeSync(JsonSerializer.Serialize(new { draft = new string('a', DualScreen.MaxDraftChars + 1) }), "aside"));
        var ok = DualScreen.SanitizeSync(JsonSerializer.Serialize(new { draft = new string('a', DualScreen.MaxDraftChars) }), "aside");
        Assert.Contains("\"draft\"", ok);
        Assert.Null(DualScreen.SanitizeSync("{\"step\":1,\"hl\":\"" + new string('a', DualScreen.MaxSyncBytes) + "\"}", "work"));
    }

    [Fact]
    public void Le_json_relaye_reste_un_litteral_javascript_sur()
    {
        // Le message nettoyé est injecté tel quel dans `nemoDual.receive(...)` : aucun caractère qui fermerait le script ou la chaîne.
        var clean = DualScreen.SanitizeSync("""{"draft":"</script><script>alert(1)</script>\u2028'"}""", "aside")!;
        Assert.DoesNotContain("<", clean);
        Assert.DoesNotContain("'", clean);
        Assert.DoesNotContain("\u2028", clean);
        Assert.Equal("</script><script>alert(1)</script>\u2028'", JsonDocument.Parse(clean).RootElement.GetProperty("draft").GetString());
    }

    [Theory]
    [InlineData("""{"cmd":"calc","from":"work"}""", "calc")]
    [InlineData("""{"step":2,"cmd":"jump","from":"aside"}""", "jump")]
    [InlineData("""{"step":2,"from":"work"}""", null)]
    [InlineData(null, null)]
    [InlineData("pas du json", null)]
    public void Commande_d_un_message_nettoye(string? clean, string? command) => Assert.Equal(command, DualScreen.CommandOf(clean));

    [Fact]
    public void Focus_natif_apres_une_commande()
    {
        // Alt+K sur l'écran principal : la fenêtre des outils prend le clavier (calculatrice). Une zone cliquée sur le 2e écran : retour à la question.
        Assert.Equal("side", DualScreen.FocusTarget("calc", SideRole.Aside));
        Assert.Equal("side", DualScreen.FocusTarget("draft", SideRole.Aside));
        Assert.Null(DualScreen.FocusTarget("calc", SideRole.Docs)); // pas de calculatrice dans la fenêtre des documents
        Assert.Null(DualScreen.FocusTarget("calc", SideRole.None));
        Assert.Equal("main", DualScreen.FocusTarget("jump", SideRole.Aside));
        Assert.Null(DualScreen.FocusTarget(null, SideRole.Aside));
    }

    private static SortedDictionary<string, string> Flatten(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SortedDictionary<string, string>(doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? "s:" + p.Value.GetString() : p.Value.GetRawText()), StringComparer.Ordinal);
    }
}
