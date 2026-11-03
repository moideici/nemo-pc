using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class NumericAnswerTests
{
    private static TestQuestion Q(double answer, string unit = "", string[]? units = null, double tolerance = 0, double pct = 0) =>
        new("numeric", "q", [], [], -1, answer, unit, units ?? [], tolerance, pct, "", "");

    [Theory]
    [InlineData("5,4", 5.4, "")]
    [InlineData("5.4", 5.4, "")]
    [InlineData("  5,4 J", 5.4, "J")]
    [InlineData("1/2", 0.5, "")]
    [InlineData("-3,5", -3.5, "")]
    [InlineData("−3,5", -3.5, "")]
    [InlineData("3e2", 300, "")]
    [InlineData("1 200", 1200, "")]
    [InlineData("12 m/s", 12, "m/s")]
    public void Lit_le_nombre_au_debut_et_garde_l_unite_tapee(string text, double value, string rest)
    {
        var parsed = NumericAnswer.Parse(text);
        Assert.NotNull(parsed);
        Assert.Equal(value, parsed!.Value.Value, 9);
        Assert.Equal(rest, parsed.Value.Remainder);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1/0")]
    [InlineData(null)]
    public void Texte_sans_nombre_donne_null(string? text) => Assert.Null(NumericAnswer.Parse(text));

    [Fact]
    public void Valeur_et_unite_comptent_toutes_les_deux()
    {
        var q = Q(5.4, "J", ["J", "kJ", "W"], tolerance: 0.05);
        Assert.True(NumericAnswer.Check(q, "5,4", "J").Ok);
        Assert.True(NumericAnswer.Check(q, "5,43", "J").Ok);                    // dans la tolérance
        var wrongUnit = NumericAnswer.Check(q, "5,4", "kJ");
        Assert.False(wrongUnit.Ok);
        Assert.True(wrongUnit.ValueOk);
        Assert.False(wrongUnit.UnitOk);                                         // « bonne valeur, mauvaise unité »
        var wrongValue = NumericAnswer.Check(q, "5,9", "J");
        Assert.False(wrongValue.Ok);
        Assert.True(wrongValue.UnitOk);
        Assert.False(NumericAnswer.Check(q, "5,4", null).Ok);                    // l'unité est exigée quand la question en propose
    }

    [Fact]
    public void Sans_liste_d_unites_une_unite_tapee_est_tolerée_jamais_exigee()
    {
        var q = Q(12, "m/s", pct: 1);
        Assert.True(NumericAnswer.Check(q, "12", null).Ok);
        Assert.True(NumericAnswer.Check(q, "12 m/s", null).Ok);
        Assert.True(NumericAnswer.Check(q, "12,05", null).Ok);                  // 1 % de 12 = 0,12
        Assert.False(NumericAnswer.Check(q, "13", null).Ok);
    }

    [Fact]
    public void Sans_tolerance_la_valeur_est_exacte_et_l_unite_tapee_derriere_le_nombre_compte_si_une_liste_existe()
    {
        var exact = Q(0.5);
        Assert.True(NumericAnswer.Check(exact, "1/2", null).Ok);
        Assert.False(NumericAnswer.Check(exact, "0,51", null).Ok);
        var q = Q(5, "N", ["N", "J"]);
        Assert.True(NumericAnswer.Check(q, "5 N", null).Ok);                     // l'élève a tapé l'unité avec le nombre
        Assert.False(NumericAnswer.Check(q, "5 J", null).Ok);
    }

    [Fact]
    public void Affiche_la_bonne_reponse_avec_la_virgule_francaise()
    {
        Assert.Equal("5,4 J", NumericAnswer.Display(Q(5.4, "J")));
        Assert.Equal("12", NumericAnswer.Display(Q(12)));
    }
}

public class PhibyTestPromptTests
{
    private const string Reply = """
        Voici le test :
        {"title":"Énergie cinétique","questions":[
          {"kind":"qcm","prompt":"Ec vaut ?","choices":["½mv²","mv","mgh","m/v"],"correctIndex":0,"explanation":"définition"},
          {"kind":"numeric","prompt":"Calcule Ec.","data":["m = 1,2 kg","v = 3 m/s"],"answer":5.4,"unit":"J","unitChoices":["kJ","W"],"tolerance":0.05},
          {"kind":"open","prompt":"Énonce le théorème.","reference":"La variation d'Ec vaut la somme des travaux."},
          {"kind":"qcm","prompt":"un seul choix","choices":["a"],"correctIndex":0},
          {"kind":"qcm","prompt":"index faux","choices":["a","b"],"correctIndex":5},
          {"kind":"numeric","prompt":"sans réponse"},
          {"kind":"open","prompt":"sans référence"},
          {"kind":"autre","prompt":"inconnu"},
          {"prompt":"sans type"}
        ]}
        Bon courage !
        """;

    [Fact]
    public void Lit_le_JSON_au_milieu_du_texte_et_ignore_les_questions_mal_formees()
    {
        var (title, questions) = PhibyTestPrompt.Parse(Reply);
        Assert.Equal("Énergie cinétique", title);
        Assert.Equal(["qcm", "numeric", "open"], questions.Select(q => q.Kind).ToArray());
        Assert.Equal(["Calcule Ec."], questions.Where(q => q.Kind == "numeric").Select(q => q.Prompt).ToArray());
        Assert.Equal(["m = 1,2 kg", "v = 3 m/s"], questions[1].Data);
    }

    [Fact]
    public void La_bonne_unite_est_remise_dans_la_liste_des_choix()
    {
        var numeric = PhibyTestPrompt.Parse(Reply).Questions.Single(q => q.Kind == "numeric");
        Assert.Contains("J", numeric.UnitChoices);
        Assert.Equal(3, numeric.UnitChoices.Count);
        Assert.True(NumericAnswer.Check(numeric, "5,4", "J").Ok);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas de json")]
    [InlineData("{ cassé")]
    [InlineData("{\"questions\":\"non\"}")]
    [InlineData("{\"questions\":[]}")]
    public void Reponse_inutilisable_donne_une_liste_vide_jamais_une_exception(string reply) => Assert.Empty(PhibyTestPrompt.Parse(reply).Questions);

    [Fact]
    public void Jamais_plus_de_quinze_questions_et_pas_de_doublon_de_choix()
    {
        var many = string.Join(",", Enumerable.Range(1, 30).Select(i => $$"""{"kind":"qcm","prompt":"Q{{i}}","choices":["a","b"],"correctIndex":0}"""));
        Assert.Equal(TestSpec.MaxQuestions, PhibyTestPrompt.Parse("{\"questions\":[" + many + "]}").Questions.Count);
        Assert.Empty(PhibyTestPrompt.Parse("""{"questions":[{"kind":"qcm","prompt":"Q","choices":["a","A"],"correctIndex":0}]}""").Questions);
    }

    [Fact]
    public void Le_prompt_suit_le_reglage()
    {
        var qcm = PhibyTestPrompt.Build(new TestSpec(Questions: 5, Form: TestForm.Qcm, Level: "facile"), "Physique-Chimie", hasContext: false);
        Assert.Contains("5 questions", qcm);
        Assert.Contains("Physique-Chimie", qcm);
        Assert.Contains("UNIQUEMENT des questions « qcm »", qcm);
        Assert.Contains("facile", qcm);
        var free = PhibyTestPrompt.Build(new TestSpec(Form: TestForm.Free, Level: "difficile"), null, hasContext: true);
        Assert.Contains("AUCUN qcm", free);
        Assert.Contains("utilise d'abord tes outils", free);
        Assert.Equal(30, new TestSpec(Questions: 99).Normalized().Questions);
        Assert.Equal("controle", new TestSpec(Level: "n'importe quoi").Normalized().Level);
    }

    [Theory]
    [InlineData("JUSTE : l'idée y est.", true, "l'idée y est.")]
    [InlineData("**FAUX** — tu confonds m et v.", false, "tu confonds m et v.")]
    [InlineData("juste, bravo", true, "bravo")]
    [InlineData("\"FAUX\" non", false, "non")]
    public void Lit_le_verdict_du_prof_sur_une_reponse_redigee(string reply, bool ok, string comment)
    {
        var grade = PhibyTestPrompt.ParseGrade(reply);
        Assert.NotNull(grade);
        Assert.Equal((ok, comment), grade!.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Peut-être que oui")]
    [InlineData("INJUSTE")]
    public void Un_verdict_ambigu_n_est_jamais_devine(string reply) => Assert.Null(PhibyTestPrompt.ParseGrade(reply));

    [Fact]
    public void L_indice_ne_donne_jamais_la_reponse()
    {
        var q = new TestQuestion("qcm", "Ec vaut ?", ["m = 1 kg"], ["a", "b"], 0, 0, "", [], 0, 0, "secret", "");
        var hint = PhibyTestPrompt.Hint(q, 2);
        Assert.Contains("JAMAIS la réponse", hint);
        Assert.Contains("n°2", hint);
        Assert.DoesNotContain("secret", hint);
    }
}

public class PhibyLancerTestTests
{
    private sealed class NoEnv : IPhibyEnvironment
    {
        public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) => Task.FromResult<ImagePart?>(null);
        public string? ActiveWindowTitle() => null;
        public string? ClipboardText() => null;
        public OpenDocument? OpenDocument() => null;
    }

    [Fact]
    public void Les_themes_demandes_sont_dans_la_consigne_du_test_et_tronques()
    {
        var text = PhibyTestPrompt.Build(new TestSpec(Topic: "SI : pont diviseur, SysML").Normalized(), "SI", false);
        Assert.Contains("THÈMES À COUVRIR", text);
        Assert.Contains("pont diviseur, SysML", text);
        Assert.DoesNotContain("THÈMES À COUVRIR", PhibyTestPrompt.Build(new TestSpec().Normalized(), "SI", false));
        Assert.Equal(TestSpec.MaxTopic, new TestSpec(Topic: new string('x', 900)).Normalized().Topic.Length);
    }

    [Fact]
    public async Task L_outil_proposer_test_ouvre_le_reglage_sans_autorisation()
    {
        TestOffer? offer = null;
        var tools = new PhibyTools(() => PhibyPermissions.None, () => "", new NoEnv(), onTestOffer: o => offer = o);
        Assert.True(tools.Owns("proposer_test"));
        var ok = await tools.CallAsync("proposer_test", """{"themes":"pont diviseur, SysML","matiere":"SI","questions":10,"forme":"mixte"}""", CancellationToken.None);
        Assert.False(ok.IsError);
        Assert.Equal("SI : pont diviseur, SysML", offer!.Topic);
        Assert.Equal(10, offer.Questions);
        Assert.Equal("mixte", offer.Form);
        Assert.True((await tools.CallAsync("proposer_test", "{}", CancellationToken.None)).IsError);
    }

    [Fact]
    public void La_consigne_de_phiby_connait_les_tests()
    {
        var text = PhibyPrompt.Build(TeachingStyle.Balanced, PhibyPermissions.None, false, null, DateTimeOffset.Now);
        Assert.Contains("proposer_test", text);
        Assert.Contains("/teste-moi", text);
    }
}

public class PhibyTestLatexTests
{
    private static string Reply(string prompt, string choiceA, string choiceB) =>
        "{\"title\":\"Maths\",\"questions\":[{\"kind\":\"qcm\",\"prompt\":\"" + prompt + "\",\"choices\":[\"" + choiceA + "\",\"" + choiceB + "\",\"x\",\"y\"],\"correctIndex\":0,\"explanation\":\"ok\"}]}";

    [Fact]
    public void Un_antislash_double_est_lu_tel_quel()
    {
        var (_, questions) = PhibyTestPrompt.Parse(Reply("Simplifie $\\\\frac{2}{4}$", "$\\\\frac{1}{2}$", "$\\\\beta$"));
        var q = Assert.Single(questions);
        Assert.Equal("Simplifie $\\frac{2}{4}$", q.Prompt);
        Assert.Equal("$\\frac{1}{2}$", q.Choices[0]);
        Assert.Equal("$\\beta$", q.Choices[1]);
    }

    [Fact]
    public void Un_antislash_seul_est_rattrape_meme_pour_frac_et_beta()
    {
        // \f, \b, \t, \r sont des échappements JSON valides (saut de page, retour arrière…) : on rétablit la formule ; \( et \alpha sont refusés par JSON : on les double.
        var (_, questions) = PhibyTestPrompt.Parse(Reply("Calcule $\\frac{2}{4}$ et \\(\\alpha\\)", "$\\frac{1}{2}$", "$\\beta + \\theta$"));
        var q = Assert.Single(questions);
        Assert.Equal("Calcule $\\frac{2}{4}$ et \\(\\alpha\\)", q.Prompt);
        Assert.Equal("$\\frac{1}{2}$", q.Choices[0]);
        Assert.Equal("$\\beta + \\theta$", q.Choices[1]);
    }

    [Fact]
    public void Les_consignes_demandent_du_latex_entre_dollars()
    {
        var test = PhibyTestPrompt.Build(new TestSpec(), "Mathématiques", hasContext: false);
        Assert.Contains("LaTeX entre dollars", test);
        Assert.Contains("DOUBLE chaque antislash", test);
        Assert.Contains("LaTeX entre dollars", PhibyPrompt.Build(TeachingStyle.Balanced, new PhibyPermissions(), false, null, DateTimeOffset.Now));
    }
}
