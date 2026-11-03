using System.Globalization;

namespace NemoPc.Core.Ai;

/// <summary>Le résultat d'un calcul : la valeur, ou l'erreur en français (« Division par zéro », « Parenthèse manquante »…).</summary>
public sealed record CalcResult(bool Ok, double Value, string Error)
{
    public static CalcResult Success(double value) => new(true, value, "");
    public static CalcResult Fail(string error) => new(false, double.NaN, error);
}

/// <summary>
/// La calculatrice de Phiby : un analyseur récursif descendant écrit à la main — jamais d'eval, jamais de script. Accepte + − × ÷ * / ^, les parenthèses, le pourcentage
/// (« 200+10% » = 220), la racine (√ ou sqrt), π et e, sin/cos/tan et leurs réciproques (degrés ou radians), ln, log (base 10), exp, abs, la factorielle, la multiplication
/// implicite (« 2π », « 3(4+1) ») et la virgule décimale. <c>ans</c> vaut le résultat précédent. Pur : testable sans fenêtre.
/// </summary>
public static class PhibyCalculator
{
    private const int MaxDepth = 64;
    private const int MaxLength = 400;

    public static CalcResult Evaluate(string? expression, bool degrees = true, double ans = 0)
    {
        if (string.IsNullOrWhiteSpace(expression)) return CalcResult.Fail("Rien à calculer");
        if (expression.Length > MaxLength) return CalcResult.Fail("Expression trop longue");
        try
        {
            var parser = new Parser(expression, degrees, ans);
            var value = parser.ParseAll();
            if (double.IsNaN(value)) return CalcResult.Fail("Résultat indéfini");
            return double.IsInfinity(value) ? CalcResult.Fail("Résultat trop grand") : CalcResult.Success(value);
        }
        catch (CalcException ex)
        {
            return CalcResult.Fail(ex.Message);
        }
    }

    /// <summary>Le nombre tel qu'on l'affiche : 12 chiffres significatifs au plus, virgule française, notation scientifique pour les très grands et très petits.</summary>
    public static string Format(double value)
    {
        if (value == 0) return "0";
        var rounded = double.Parse(value.ToString("G12", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var abs = Math.Abs(rounded);
        var text = abs is >= 1e15 or < 1e-9
            ? rounded.ToString("0.###########E+0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.###############", CultureInfo.InvariantCulture);
        return text.Replace('.', ',');
    }

    private sealed class CalcException(string message) : Exception(message);

    private enum Kind { Number, Name, Op, Open, Close, Bang, Percent, End }

    private readonly record struct Token(Kind Kind, string Text, double Value);

    private sealed class Parser
    {
        private readonly List<Token> _tokens = [];
        private readonly bool _degrees;
        private readonly double _ans;
        private int _pos;
        private int _depth;

        public Parser(string text, bool degrees, double ans)
        {
            _degrees = degrees;
            _ans = ans;
            Tokenize(text);
        }

        private void Tokenize(string text)
        {
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (char.IsWhiteSpace(c) || c == ' ') { i++; continue; }
                if (char.IsDigit(c) || c is '.' or ',')
                {
                    var start = i;
                    while (i < text.Length && (char.IsDigit(text[i]) || text[i] is '.' or ',')) i++;
                    // notation scientifique « 3e2 » / « 3E-2 » : seulement si des chiffres suivent, sinon « e » reste la constante (« 2e »)
                    if (i + 1 < text.Length && text[i] is 'e' or 'E')
                    {
                        var j = i + 1;
                        if (j < text.Length && text[j] is '+' or '-' or '−') j++;
                        if (j < text.Length && char.IsDigit(text[j]))
                        {
                            while (j < text.Length && char.IsDigit(text[j])) j++;
                            i = j;
                        }
                    }
                    var raw = text[start..i].Replace(',', '.').Replace('−', '-');
                    if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) throw new CalcException("Nombre illisible : " + text[start..i]);
                    _tokens.Add(new Token(Kind.Number, raw, number));
                    continue;
                }
                if (char.IsLetter(c) || c is 'π' or '√')
                {
                    var start = i;
                    if (c is 'π' or '√') i++;
                    else while (i < text.Length && char.IsLetter(text[i]) && text[i] is not 'π' and not '√') i++;
                    _tokens.Add(new Token(Kind.Name, text[start..i].ToLowerInvariant(), 0));
                    continue;
                }
                i++;
                switch (c)
                {
                    case '(': _tokens.Add(new Token(Kind.Open, "(", 0)); break;
                    case ')': _tokens.Add(new Token(Kind.Close, ")", 0)); break;
                    case '!': _tokens.Add(new Token(Kind.Bang, "!", 0)); break;
                    case '%': _tokens.Add(new Token(Kind.Percent, "%", 0)); break;
                    case '+': _tokens.Add(new Token(Kind.Op, "+", 0)); break;
                    case '-' or '−' or '–': _tokens.Add(new Token(Kind.Op, "-", 0)); break;
                    case '*' or '×' or '·' or '✕': _tokens.Add(new Token(Kind.Op, "*", 0)); break;
                    case '/' or '÷' or ':': _tokens.Add(new Token(Kind.Op, "/", 0)); break;
                    case '^': _tokens.Add(new Token(Kind.Op, "^", 0)); break;
                    default: throw new CalcException("Caractère non reconnu : " + c);
                }
            }
            _tokens.Add(new Token(Kind.End, "", 0));
        }

        private Token Peek => _tokens[_pos];
        private bool IsOp(string op) => Peek.Kind == Kind.Op && Peek.Text == op;

        public double ParseAll()
        {
            var value = Sum();
            if (Peek.Kind == Kind.Close) throw new CalcException("Parenthèse fermante en trop");
            if (Peek.Kind != Kind.End) throw new CalcException("Expression incomplète ou mal écrite");
            return value;
        }

        // somme : terme ((+|-) terme)* — « 200 + 10% » veut dire 10 % DE 200, comme sur une calculatrice de poche
        private double Sum()
        {
            var (left, _) = Product();
            while (IsOp("+") || IsOp("-"))
            {
                var minus = Peek.Text == "-";
                _pos++;
                var (right, percent) = Product();
                if (percent) right = left * right;
                left = minus ? left - right : left + right;
            }
            return left;
        }

        private (double Value, bool Percent) Product()
        {
            var (left, percent) = Unary();
            while (true)
            {
                if (IsOp("*") || IsOp("/"))
                {
                    var divide = Peek.Text == "/";
                    _pos++;
                    var (right, _) = Unary();
                    if (divide)
                    {
                        if (right == 0) throw new CalcException("Division par zéro");
                        left /= right;
                    }
                    else left *= right;
                    percent = false;
                }
                else if (StartsOperand(Peek))
                {
                    // multiplication implicite : 2π, 3(4+1), 2sin(x)
                    var right = Power();
                    left *= right;
                    percent = false;
                }
                else return (left, percent);
            }
        }

        private static bool StartsOperand(Token t) => t.Kind is Kind.Number or Kind.Name or Kind.Open;

        private (double Value, bool Percent) Unary()
        {
            if (IsOp("-")) { _pos++; var (v, p) = Unary(); return (-v, p); }
            if (IsOp("+")) { _pos++; return Unary(); }
            return (PowerWithPercent(out var percent), percent);
        }

        private double PowerWithPercent(out bool percent)
        {
            var value = Power();
            percent = false;
            while (Peek.Kind == Kind.Percent)
            {
                _pos++;
                value /= 100;
                percent = true;
            }
            return value;
        }

        // puissance : postfixe ^ unaire — associative à droite (2^3^2 = 2^9) et l'exposant peut être négatif (2^-1)
        private double Power()
        {
            var baseValue = Postfix();
            if (!IsOp("^")) return baseValue;
            _pos++;
            Enter();
            double exponent;
            if (IsOp("-")) { _pos++; exponent = -Power(); }
            else if (IsOp("+")) { _pos++; exponent = Power(); }
            else exponent = Power();
            _depth--;
            if (baseValue == 0 && exponent < 0) throw new CalcException("Division par zéro");
            var result = Math.Pow(baseValue, exponent);
            if (double.IsNaN(result)) throw new CalcException("Puissance impossible dans les réels");
            return result;
        }

        private double Postfix()
        {
            var value = Primary();
            while (Peek.Kind == Kind.Bang)
            {
                _pos++;
                if (value < 0 || value != Math.Floor(value)) throw new CalcException("Factorielle : entier positif attendu");
                if (value > 170) throw new CalcException("Résultat trop grand");
                var f = 1.0;
                for (var k = 2; k <= (int)value; k++) f *= k;
                value = f;
            }
            return value;
        }

        private void Enter()
        {
            if (++_depth > MaxDepth) throw new CalcException("Expression trop imbriquée");
        }

        private double Primary()
        {
            var t = Peek;
            switch (t.Kind)
            {
                case Kind.Number:
                    _pos++;
                    return t.Value;
                case Kind.Open:
                {
                    _pos++;
                    Enter();
                    var inner = Sum();
                    _depth--;
                    if (Peek.Kind != Kind.Close) throw new CalcException("Parenthèse manquante");
                    _pos++;
                    return inner;
                }
                case Kind.Name:
                    _pos++;
                    return Named(t.Text);
                case Kind.End:
                    throw new CalcException("Expression incomplète");
                default:
                    throw new CalcException("Expression mal écrite");
            }
        }

        private double Named(string name)
        {
            switch (name)
            {
                case "π" or "pi": return Math.PI;
                case "e": return Math.E;
                case "ans": return _ans;
            }
            // une fonction : « sin(30) », « sin 30 », « √9 », « √(2+7) » — l'argument est une puissance (pas toute une somme) : « sin 30 + 1 » = sin(30) + 1
            Enter();
            var argument = Peek.Kind == Kind.Open ? Primary() : Power();
            _depth--;
            return name switch
            {
                "√" or "sqrt" or "racine" => argument < 0 ? throw new CalcException("Racine d'un nombre négatif") : Math.Sqrt(argument),
                "sin" => Clean(Math.Sin(ToRadians(argument))),
                "cos" => Clean(Math.Cos(ToRadians(argument))),
                "tan" => TanOf(argument),
                "asin" => argument is < -1 or > 1 ? throw new CalcException("asin : valeur entre −1 et 1") : FromRadians(Math.Asin(argument)),
                "acos" => argument is < -1 or > 1 ? throw new CalcException("acos : valeur entre −1 et 1") : FromRadians(Math.Acos(argument)),
                "atan" => FromRadians(Math.Atan(argument)),
                "ln" => argument <= 0 ? throw new CalcException("ln : nombre strictement positif") : Math.Log(argument),
                "log" => argument <= 0 ? throw new CalcException("log : nombre strictement positif") : Math.Log10(argument),
                "exp" => Math.Exp(argument),
                "abs" => Math.Abs(argument),
                _ => throw new CalcException("Fonction inconnue : " + name)
            };
        }

        private double ToRadians(double x) => _degrees ? x * Math.PI / 180 : x;
        private double FromRadians(double x) => _degrees ? x * 180 / Math.PI : x;

        // sin 180° = 0 et cos 90° = 0 exactement (et non 1,2e-16) : on arrondit le bruit de calcul à 1e-12
        private static double Clean(double value) => Math.Abs(value) < 1e-12 ? 0 : value;

        private double TanOf(double x)
        {
            if (_degrees && Math.Abs(Math.IEEERemainder(x - 90, 180)) < 1e-9) throw new CalcException("tan indéfinie (90° + k·180°)");
            if (!_degrees && Math.Abs(Math.Cos(x)) < 1e-12) throw new CalcException("tan indéfinie");
            return Clean(Math.Tan(ToRadians(x)));
        }
    }
}
