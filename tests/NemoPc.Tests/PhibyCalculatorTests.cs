using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class PhibyCalculatorTests
{
    private static double Calc(string expression, bool degrees = true, double ans = 0)
    {
        var r = PhibyCalculator.Evaluate(expression, degrees, ans);
        Assert.True(r.Ok, $"« {expression} » : {r.Error}");
        return r.Value;
    }

    private static string Fail(string expression, bool degrees = true) => PhibyCalculator.Evaluate(expression, degrees).Error;

    [Theory]
    [InlineData("1+2", 3)]
    [InlineData("2+3*4", 14)]
    [InlineData("(2+3)*4", 20)]
    [InlineData("10-4-3", 3)]
    [InlineData("100/4/5", 5)]
    [InlineData("2×3÷4", 1.5)]
    [InlineData("7−2", 5)]
    [InlineData("1,5+2,5", 4)]
    [InlineData("  12 * 3 ", 36)]
    [InlineData("-3+5", 2)]
    [InlineData("2*-3", -6)]
    [InlineData("--4", 4)]
    [InlineData("3e2+1", 301)]
    public void Les_quatre_operations_et_les_parentheses(string expression, double expected) => Assert.Equal(expected, Calc(expression), 9);

    [Theory]
    [InlineData("2^10", 1024)]
    [InlineData("2^3^2", 512)]       // associative à droite
    [InlineData("-2^2", -4)]          // le moins passe après la puissance
    [InlineData("(-2)^2", 4)]
    [InlineData("2^-1", 0.5)]
    [InlineData("4^0,5", 2)]
    public void Puissances(string expression, double expected) => Assert.Equal(expected, Calc(expression), 9);

    [Theory]
    [InlineData("√9", 3)]
    [InlineData("√(16+9)", 5)]
    [InlineData("sqrt(2)^2", 2)]
    [InlineData("racine(81)", 9)]
    [InlineData("2√9", 6)]
    [InlineData("5!", 120)]
    [InlineData("0!", 1)]
    [InlineData("abs(-7)", 7)]
    [InlineData("ln(e)", 1)]
    [InlineData("log(1000)", 3)]
    [InlineData("exp(0)", 1)]
    public void Fonctions(string expression, double expected) => Assert.Equal(expected, Calc(expression), 9);

    [Theory]
    [InlineData("π", Math.PI)]
    [InlineData("2π", 2 * Math.PI)]
    [InlineData("pi*2", 2 * Math.PI)]
    [InlineData("e^2", 7.38905609893065)]
    [InlineData("3(4+1)", 15)]
    [InlineData("(1+1)(2+2)", 8)]
    public void Constantes_et_multiplication_implicite(string expression, double expected) => Assert.Equal(expected, Calc(expression), 9);

    [Theory]
    [InlineData("sin(30)", 0.5)]
    [InlineData("cos(60)", 0.5)]
    [InlineData("tan(45)", 1)]
    [InlineData("sin 30 + 1", 1.5)]   // l'argument d'une fonction sans parenthèses est un seul facteur
    [InlineData("asin(0,5)", 30)]
    [InlineData("sin(180)", 0)]       // pas de 1,2e-16
    [InlineData("cos(90)", 0)]
    public void Trigonometrie_en_degres(string expression, double expected) => Assert.Equal(expected, Calc(expression, degrees: true), 9);

    [Fact]
    public void Trigonometrie_en_radians()
    {
        Assert.Equal(0.5, Calc("sin(π/6)", degrees: false), 9);
        Assert.Equal(-1, Calc("cos(π)", degrees: false), 9);
        Assert.Equal(Math.PI / 2, Calc("asin(1)", degrees: false), 9);
    }

    [Theory]
    [InlineData("50%", 0.5)]
    [InlineData("200+10%", 220)]      // 10 % DE 200
    [InlineData("200-10%", 180)]
    [InlineData("200*10%", 20)]
    [InlineData("50+50%+10", 85)]
    public void Pourcentage_comme_une_calculatrice_de_poche(string expression, double expected) => Assert.Equal(expected, Calc(expression), 9);

    [Fact]
    public void Ans_reprend_le_resultat_precedent() => Assert.Equal(15, Calc("ans*3", ans: 5), 9);

    [Theory]
    [InlineData("1/0", "Division par zéro")]
    [InlineData("0^-1", "Division par zéro")]
    [InlineData("√(-4)", "Racine d'un nombre négatif")]
    [InlineData("ln(0)", "ln : nombre strictement positif")]
    [InlineData("(1+2", "Parenthèse manquante")]
    [InlineData("1+2)", "Parenthèse fermante en trop")]
    [InlineData("1+", "Expression incomplète")]
    [InlineData("*3", "Expression mal écrite")]
    [InlineData("2 $ 3", "Caractère non reconnu : $")]
    [InlineData("foo(3)", "Fonction inconnue : foo")]
    [InlineData("(-1)!", "Factorielle : entier positif attendu")]
    [InlineData("2,5!", "Factorielle : entier positif attendu")]
    [InlineData("1.2.3", "Nombre illisible : 1.2.3")]
    [InlineData("tan(90)", "tan indéfinie (90° + k·180°)")]
    [InlineData("acos(2)", "acos : valeur entre −1 et 1")]
    public void Erreurs_en_francais_jamais_d_exception(string expression, string message) => Assert.Equal(message, Fail(expression));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Rien_a_calculer(string? expression) => Assert.False(PhibyCalculator.Evaluate(expression).Ok);

    [Fact]
    public void Pas_d_evaluation_de_code_ni_de_debordement()
    {
        // Ce n'est qu'un analyseur : du code, des noms de fonctions système ou des appels imbriqués à l'infini ne font que des erreurs propres.
        Assert.False(PhibyCalculator.Evaluate("System.Diagnostics.Process.Start(\"calc\")").Ok);
        Assert.False(PhibyCalculator.Evaluate("alert(1)").Ok);
        Assert.False(PhibyCalculator.Evaluate("Environment.Exit(0)").Ok);
        Assert.Equal("Expression trop imbriquée", PhibyCalculator.Evaluate(new string((char)40, 100) + "1" + new string((char)41, 100)).Error);
        Assert.Equal("Expression trop longue", PhibyCalculator.Evaluate(new string('1', 500)).Error);
        Assert.False(PhibyCalculator.Evaluate("9^9^9^9").Ok); // infini -> « Résultat trop grand »
        Assert.False(PhibyCalculator.Evaluate("171!").Ok);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(3, "3")]
    [InlineData(1.5, "1,5")]
    [InlineData(-0.25, "-0,25")]
    [InlineData(0.1 + 0.2, "0,3")]                 // pas de 0,30000000000000004
    [InlineData(1d / 3, "0,333333333333")]
    [InlineData(1e20, "1E+20")]
    [InlineData(1234567.891, "1234567,891")]
    public void Affichage_avec_virgule_et_douze_chiffres(double value, string expected) => Assert.Equal(expected, PhibyCalculator.Format(value));
}
