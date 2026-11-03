using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

/// <summary>La forme des réponses d'un test : QCM, réponses libres (valeur et unité, ou rédaction), ou un mélange.</summary>
public enum TestForm { Qcm, Free, Mixed }

/// <summary>Le réglage d'un test lancé par « /teste-moi » : durée (0 = sans minuteur), nombre de questions, forme, niveau et indices autorisés.</summary>
public sealed record TestSpec(int Minutes = 10, int Questions = 8, TestForm Form = TestForm.Mixed, string Level = "controle", bool Hints = true, string Topic = "")
{
    public const int MaxQuestions = 30;
    /// <summary>Le prof fabrique les questions par lots de cette taille : le premier lot ouvre le test, les suivants arrivent pendant qu'on répond.</summary>
    public const int BatchSize = 8;
    public const int MaxHints = 3;
    public const int MaxTopic = 400;

    /// <summary>La taille de chaque lot pour <paramref name="total"/> questions (8, 8, 8, 6…) : le dernier lot prend le reste.</summary>
    public static IReadOnlyList<int> Batches(int total)
    {
        var sizes = new List<int>();
        for (var left = Math.Clamp(total, 0, MaxQuestions); left > 0; left -= BatchSize) sizes.Add(Math.Min(BatchSize, left));
        return sizes;
    }

    /// <summary>
    /// Combien de réponses l'élève doit avoir DONNÉES avant qu'on fabrique le lot <paramref name="nextBatch"/> (0 = premier lot) : le lot N+1 part quand il entame la
    /// seconde moitié du lot N (début du lot N + la moitié de sa taille). Ainsi la difficulté du lot suivant peut tenir compte de ses résultats, sans le faire attendre.
    /// </summary>
    public static int AdaptiveGate(IReadOnlyList<int> batches, int nextBatch)
    {
        if (nextBatch <= 0 || nextBatch >= batches.Count + 1) return 0;
        var start = 0;
        for (var i = 0; i < nextBatch - 1; i++) start += batches[i];
        return start + (batches[nextBatch - 1] + 1) / 2;
    }

    public TestSpec Normalized() => this with
    {
        Minutes = Math.Clamp(Minutes, 0, 60),
        Questions = Math.Clamp(Questions, 3, MaxQuestions),
        Level = Level is "facile" or "difficile" ? Level : "controle",
        Topic = (Topic ?? "").Trim() is { Length: > MaxTopic } t ? t[..MaxTopic] : (Topic ?? "").Trim()
    };
}

/// <summary>
/// Une question d'un test. <c>Kind</c> : « qcm » (un choix), « numeric » (une VALEUR et son UNITÉ choisie dans une liste) ou « open » (rédaction courte, corrigée
/// par le prof d'après <c>Reference</c>). <c>Data</c> = les données de l'énoncé, affichées à part et surlignées. <c>Circuit</c> = (facultatif) le schéma électrique
/// à dessiner au-dessus de l'énoncé, en JSON {nodes, edges, measure?} (voir <see cref="PhibyCircuit"/>) : pour une question numérique avec <c>measure</c>, la réponse est CALCULÉE.
/// </summary>
public sealed record TestQuestion(
    string Kind, string Prompt, IReadOnlyList<string> Data, IReadOnlyList<string> Choices, int CorrectIndex,
    double Answer, string Unit, IReadOnlyList<string> UnitChoices, double Tolerance, double TolerancePct, string Explanation, string Reference,
    string? Circuit = null);

/// <summary>Où en est l'élève au moment de fabriquer le lot suivant : questions corrigées, réussies, et énoncés des questions ratées (les notions à revoir).</summary>
public sealed record TestPerformance(int Answered, int Correct, IReadOnlyList<string> MissedPrompts)
{
    public int Percent => Answered == 0 ? 0 : (int)Math.Round(100.0 * Correct / Answered);

    /// <summary>« up » (taux d'au moins 80 %), « down » (40 % ou moins), sinon « same » ; trop peu de réponses (moins de 3) : « same », on ne conclut rien.</summary>
    public string Trend => Answered < 3 ? "same" : Percent >= 80 ? "up" : Percent <= 40 ? "down" : "same";

    /// <summary>La perf à partir des verdicts donnés (index d'origine → juste ou non) et des questions du test.</summary>
    public static TestPerformance From(IReadOnlyDictionary<int, bool> outcomes, IReadOnlyList<TestQuestion> questions)
    {
        var missed = outcomes.Where(o => !o.Value && o.Key >= 0 && o.Key < questions.Count).OrderBy(o => o.Key).Select(o => questions[o.Key].Prompt).ToList();
        return new TestPerformance(outcomes.Count, outcomes.Count(o => o.Value), missed);
    }
}

/// <summary>Le verdict d'une réponse numérique : la valeur ET l'unité comptent, et le verdict dit laquelle des deux est fausse.</summary>
public sealed record NumericVerdict(bool Ok, bool ValueOk, bool UnitOk, double? Given);

/// <summary>Lecture et correction d'une réponse « valeur et unité » (« 5,4 », « 5.4 J », « 1/2 », « 3e2 »). Pur, testable sans fenêtre.</summary>
public static class NumericAnswer
{
    private static readonly Regex Number = new(@"^\s*(?<sign>[-+−–])?\s*(?<n>(?:\d{1,3}(?:[   ]\d{3})+|\d+)(?:[.,]\d+)?(?:\s?[eE][-+]?\d+)?)\s*(?:/\s*(?<d>\d+(?:[.,]\d+)?))?\s*(?<rest>.*)$", RegexOptions.Compiled);

    /// <summary>Le nombre écrit au début du texte (virgule ou point, fraction a/b), et ce qui reste derrière (l'unité éventuelle tapée avec). Null si le texte ne commence pas par un nombre.</summary>
    public static (double Value, string Remainder)? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Number.Match(text.Replace(' ', ' ').Replace(' ', ' '));
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups["n"].Value.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        if (m.Groups["d"].Success)
        {
            if (!double.TryParse(m.Groups["d"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) || denominator == 0) return null;
            value /= denominator;
        }
        if (m.Groups["sign"].Success && m.Groups["sign"].Value != "+") value = -value;
        return (value, m.Groups["rest"].Value.Trim());
    }

    public static bool SameUnit(string? a, string? b) =>
        string.Equals(Canon(a), Canon(b), StringComparison.OrdinalIgnoreCase) || Canon(a) == Canon(b);

    private static string Canon(string? unit) => (unit ?? "").Replace(" ", "").Replace("·", "").Replace("*", "").Replace("μ", "µ").Trim();

    /// <summary>
    /// Corrige une réponse. L'unité est exigée seulement si la question en propose (liste de choix) : l'élève la CHOISIT, il ne la tape pas. Sans liste, une unité tapée derrière
    /// le nombre est tolérée mais jamais exigée. La valeur est juste à l'intérieur de la tolérance (absolue, sinon en pourcentage, sinon exacte à 1e-9 près).
    /// </summary>
    public static NumericVerdict Check(TestQuestion q, string? value, string? unitChosen)
    {
        if (Parse(value) is not var (given, rest)) return new NumericVerdict(false, false, true, null);
        var tolerance = q.Tolerance > 0 ? q.Tolerance : q.TolerancePct > 0 ? Math.Abs(q.Answer) * q.TolerancePct / 100 : Math.Max(1e-9, Math.Abs(q.Answer) * 1e-9);
        var valueOk = Math.Abs(given - q.Answer) <= tolerance + 1e-12;
        var unitOk = q.UnitChoices.Count == 0 || SameUnit(unitChosen, q.Unit) || (string.IsNullOrWhiteSpace(unitChosen) && rest.Length > 0 && SameUnit(rest, q.Unit));
        return new NumericVerdict(valueOk && unitOk, valueOk, unitOk, given);
    }

    /// <summary>La bonne réponse telle qu'on la montre à l'élève (« 5,4 J »), avec la virgule française.</summary>
    public static string Display(TestQuestion q) =>
        (q.Answer.ToString("0.######", CultureInfo.GetCultureInfo("fr-FR")) + (string.IsNullOrWhiteSpace(q.Unit) ? "" : " " + q.Unit)).Trim();
}

/// <summary>Ce qu'on demande au prof pour fabriquer un test, et la lecture (tolérante) de sa réponse JSON. Pur : testable sans réseau.</summary>
public static class PhibyTestPrompt
{
    private const string Shapes =
        """
        {"title":"titre court du test","questions":[
        {"kind":"qcm","prompt":"…","choices":["…","…","…","…"],"correctIndex":0,"explanation":"le raisonnement, en 1 ou 2 phrases"},
        {"kind":"numeric","prompt":"énoncé SANS les données","data":["m = 1,2 kg","v = 3 m/s"],"answer":5.4,"unit":"J","unitChoices":["J","kJ","W","N"],"tolerance":0.05,"explanation":"…"},
        {"kind":"open","prompt":"…","reference":"la réponse attendue, en 1 à 3 phrases","explanation":"…"},
        {"kind":"numeric","prompt":"Quelle est l'intensité du courant dans la résistance repérée par le numéro 1 ?","circuit":{"nodes":[{"id":"A","x":0,"y":0},{"id":"B","x":2,"y":0},{"id":"C","x":2,"y":2},{"id":"D","x":0,"y":2}],"edges":[{"id":"e1","from":"A","to":"B","comp":{"type":"resistor","label":"R1","ohms":100}},{"id":"e2","from":"B","to":"C"},{"id":"e3","from":"C","to":"D","comp":{"type":"resistor","label":"R2","ohms":200}},{"id":"e4","from":"D","to":"A","comp":{"type":"battery","label":"E","volts":12}}],"measure":{"quantity":"i","edge":"e1"}},"unit":"A","unitChoices":["A","mA","V","Ω"],"explanation":"…"}]}
        """;

    /// <summary>
    /// La consigne pour fabriquer le test, ou UN LOT du test : <paramref name="batch"/> questions (0 = tout le test d'un coup), en évitant les énoncés déjà
    /// posés (<paramref name="alreadyAsked"/>) pour que les lots successifs ne se répètent pas.
    /// </summary>
    public static string Build(TestSpec spec, string? subject, bool hasContext, int batch = 0, IReadOnlyList<string>? alreadyAsked = null, TestPerformance? performance = null)
    {
        spec = spec.Normalized();
        var count = batch > 0 ? Math.Min(batch, spec.Questions) : spec.Questions;
        var asked = alreadyAsked ?? [];
        var form = spec.Form switch
        {
            TestForm.Qcm => "UNIQUEMENT des questions « qcm ».",
            TestForm.Free => "AUCUN qcm : des questions « numeric » (valeur et unité) quand la matière s'y prête, sinon « open » (réponse courte).",
            _ => "Un MÉLANGE : environ la moitié de « qcm », le reste en « numeric » (matières scientifiques) ou « open » (réponse courte)."
        };
        var level = spec.Level switch { "facile" => "facile (révision, un seul raisonnement par question)", "difficile" => "difficile (au-delà du cours, plusieurs étapes)", _ => "niveau contrôle de lycée" };
        var text = new StringBuilder();
        text.Append(asked.Count > 0 ? "Fabrique la SUITE d'un test de révision : " : "Fabrique un TEST de révision de ").Append(count).Append(" questions");
        if (batch > 0 && spec.Questions > count) text.Append(asked.Count > 0 ? " (le test en comptera " + spec.Questions + " en tout)" : " (premier lot : le test en comptera " + spec.Questions + " en tout, la suite viendra ensuite)");
        text.Append(string.IsNullOrWhiteSpace(subject) ? "" : " en " + subject.Trim());
        text.Append(", ").Append(level).Append(". ");
        if (spec.Topic.Length > 0) text.Append("THÈMES À COUVRIR (demandés par l'élève, répartis les questions entre eux, n'en oublie aucun) : ").Append(spec.Topic).Append(". ");
        text.Append(hasContext
            ? "Base-le sur ce que tu vois (écran, fichier ouvert, dossier, cours Nemo) : utilise d'abord tes outils pour lire le contenu, puis pose des questions sur CE contenu. "
            : "Base-le sur les cours Nemo de l'élève si tu peux les lire, sinon sur le programme de la matière. ");
        text.Append(form).Append(" Les questions vont du plus simple au plus difficile. ");
        if (asked.Count > 0)
            text.Append("QUESTIONS DÉJÀ POSÉES (n'en repose AUCUNE, ni une variante proche : change de notion ou d'angle) : ")
                .Append(string.Join(" | ", asked.Select(a => a.Length > 160 ? a[..160] : a))).Append(". ");
        if (AdaptiveNote(performance) is { } adaptive) text.Append(adaptive);
        text.Append("Pour une question « numeric » : mets TOUTES les données dans « data » (jamais dans « prompt »), « answer » est un NOMBRE JSON (5.4), « unit » l'unité attendue et « unitChoices » 3 à 5 unités plausibles dont « unit » ; « tolerance » = l'écart absolu accepté (arrondis). ");
        text.Append("« circuit » (facultatif, sur n'importe quelle question) dessine un schéma électrique au-dessus de l'énoncé : à utiliser UNIQUEMENT en physique-chimie ou en sciences de l'ingénieur (SI), jamais ailleurs. " +
                    "Nœuds sur une grille (x et y entiers de 0 à 8), dipôles entre deux nœuds alignés (comp.type parmi resistor, battery, lamp, switch, capacitor, inductor, diode, led, motor, ammeter, voltmeter, gbf ; sans comp = un fil ; ohms pour une résistance, volts pour une pile dont le + est côté « to »). " +
                    "Pour une question « numeric » sur le schéma, NE METS PAS « answer » : donne « circuit.measure » {quantity:\"u\" (tension) ou \"i\" (intensité), edge:id du dipôle, dir facultatif \"back\"} et l'application CALCULE la valeur elle-même (courant continu, composants linéaires seulement) ; ne recopie jamais un résultat de calcul. Le dipôle mesuré porte le numéro 1 sur le schéma. ");
        text.Append("Les 3 mauvaises réponses d'un « qcm » sont plausibles (erreurs classiques), jamais absurdes. Écris les formules de maths, physique et chimie en LaTeX entre dollars ($x^2$, $\\\\frac{a}{b}$, $\\\\Omega$) dans « prompt », « data », « choices » et les explications ; comme tout est dans du JSON, DOUBLE chaque antislash (\\\\frac, jamais \\frac). ");
        text.Append("Réponds UNIQUEMENT avec un JSON valide, sans texte autour ni bloc de code, de cette forme exacte :\n").Append(Shapes);
        return text.ToString();
    }

    /// <summary>
    /// La consigne d'adaptation d'un lot (à partir du 2e) : taux de réussite actuel et notions ratées. Réussite haute = on monte d'un cran ; basse = on redescend et on revoit
    /// les notions ratées sous un autre angle ; entre les deux = même niveau avec une ou deux questions sur les notions ratées. Null sans réponse donnée (rien à adapter).
    /// </summary>
    public static string? AdaptiveNote(TestPerformance? performance)
    {
        if (performance is null || performance.Answered == 0) return null;
        var text = new StringBuilder($"ADAPTE LA DIFFICULTÉ À L'ÉLÈVE : sur le début du test il a réussi {performance.Correct} question{(performance.Correct > 1 ? "s" : "")} sur {performance.Answered} ({performance.Percent} %). ");
        text.Append(performance.Trend switch
        {
            "up" => "C'est très bien : monte d'un cran (questions plus longues ou à plusieurs étapes), sans sortir du niveau demandé. ",
            "down" => "C'est difficile pour lui : redescends d'un cran (un seul raisonnement par question, énoncés plus guidés) et reviens sur les bases. ",
            _ => "Garde le même niveau. "
        });
        if (performance.MissedPrompts.Count > 0)
            text.Append("NOTIONS RATÉES (fais-les retravailler par 1 ou 2 questions sous un autre angle, sans reprendre l'énoncé) : ")
                .Append(string.Join(" | ", performance.MissedPrompts.TakeLast(6).Select(p => p.Length > 140 ? p[..140] : p))).Append(". ");
        return text.ToString();
    }

    /// <summary>Les questions valides lues dans la réponse du modèle (texte libre autour du JSON toléré) ; une question mal formée est ignorée, jamais une exception.</summary>
    public static (string Title, IReadOnlyList<TestQuestion> Questions) Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return ("", []);
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return ("", []);
        JsonElement root;
        try { root = JsonDocument.Parse(RepairEscapes(reply[start..(end + 1)])).RootElement.Clone(); }
        catch (JsonException) { return ("", []); }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array) return ("", []);
        var questions = new List<TestQuestion>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || questions.Count >= TestSpec.MaxQuestions) continue;
            if (ReadQuestion(item) is { } q) questions.Add(q);
        }
        return (Str(root, "title"), questions);
    }

    // Un antislash seul que JSON refuse (une formule « \( » ou « \alpha ») est doublé, pour que le reste du test reste lisible ; une paire « \\ » est laissée telle quelle.
    private static readonly Regex LoneBackslash = new(@"(\\\\)|\\(?!(?:[""/bfnrt\\]|u[0-9a-fA-F]{4}))", RegexOptions.Compiled);

    internal static string RepairEscapes(string json) => LoneBackslash.Replace(json, m => m.Groups[1].Success ? m.Value : "\\\\");

    // « \frac » écrit avec un seul antislash devient, lu en JSON, un saut de page suivi de « rac » : on rétablit l'antislash des formules.
    internal static string Latex(string text) => text.Replace("\f", "\\f").Replace("\t", "\\t").Replace("\b", "\\b").Replace("\r", "\\r");

    private static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Latex((v.GetString() ?? "").Trim()) : "";

    private static List<string> Strings(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind is JsonValueKind.String or JsonValueKind.Number).Select(x => Latex(x.ToString().Trim())).Where(x => x.Length > 0).ToList()
            : [];

    private static double Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble()
        : o.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.String && NumericAnswer.Parse(s.GetString()) is { } p ? p.Value : double.NaN;

    private static TestQuestion? ReadQuestion(JsonElement item)
    {
        var kind = Str(item, "kind").ToLowerInvariant();
        var prompt = Str(item, "prompt");
        if (prompt.Length == 0) return null;
        var data = Strings(item, "data");
        var explanation = Str(item, "explanation");
        // Un schéma électrique facultatif : invalide, la question est écartée (l'énoncé y renvoie, il serait incompréhensible sans lui).
        string? circuit = null;
        CircuitMeasure? measure = null;
        JsonElement circuitElement = default;
        if (item.TryGetProperty("circuit", out var circuitProp) && circuitProp.ValueKind != JsonValueKind.Null)
        {
            circuit = circuitProp.ValueKind == JsonValueKind.Object ? PhibyCircuit.Normalize(circuitProp) : null;
            if (circuit is null) return null;
            circuitElement = circuitProp;
            measure = PhibyCircuit.ReadMeasure(circuitProp);
        }
        switch (kind)
        {
            case "qcm":
            {
                var choices = Strings(item, "choices");
                var correct = item.TryGetProperty("correctIndex", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : -1;
                if (choices.Count < 2 || choices.Count > 6 || correct < 0 || correct >= choices.Count || choices.Distinct(StringComparer.OrdinalIgnoreCase).Count() != choices.Count) return null;
                return new TestQuestion("qcm", prompt, data, choices, correct, 0, "", [], 0, 0, explanation, "", circuit);
            }
            case "numeric":
            {
                // Sur un schéma avec « measure », la valeur est calculée ici (jamais celle de l'IA) ; circuit non résoluble : question écartée.
                var answer = measure is not null ? PhibyCircuit.Measure(circuitElement, measure) ?? double.NaN : Num(item, "answer");
                if (double.IsNaN(answer) || double.IsInfinity(answer)) return null;
                var unit = Str(item, "unit");
                var units = Strings(item, "unitChoices");
                if (measure is not null && unit.Length == 0) { var defaults = PhibyCircuit.DefaultUnits(measure); unit = defaults.Unit; units = [.. defaults.Choices]; }
                // Une liste d'unités sans la bonne n'a pas de sens : on y remet la bonne unité plutôt que de jeter la question.
                if (units.Count > 0 && unit.Length > 0 && !units.Any(u => NumericAnswer.SameUnit(u, unit))) units.Add(unit);
                if (units.Count > 0 && unit.Length == 0) units = [];
                var tolerance = Num(item, "tolerance");
                var pct = Num(item, "tolerancePct");
                var tol = double.IsNaN(tolerance) ? 0 : Math.Abs(tolerance);
                var tolPct = double.IsNaN(pct) ? 0 : Math.Clamp(pct, 0, 100);
                if (measure is not null && tol == 0 && tolPct == 0) tolPct = 2; // valeur calculée : 2 % d'écart accepté, comme sur le site
                return new TestQuestion("numeric", prompt, data, [], -1, answer, unit, units, tol, tolPct, explanation, "", circuit);
            }
            case "open":
            {
                var reference = Str(item, "reference");
                return reference.Length == 0 ? null : new TestQuestion("open", prompt, data, [], -1, 0, "", [], 0, 0, explanation, reference, circuit);
            }
            default:
                return null;
        }
    }

    /// <summary>La consigne pour corriger UNE réponse rédigée : le prof répond « JUSTE » ou « FAUX » puis une phrase, jamais le contraire.</summary>
    public static string GradeOpen(TestQuestion q, string answer) =>
        "Corrige la réponse d'un élève à une question de test. Réponds par UN seul mot, « JUSTE » ou « FAUX » (« JUSTE » si l'idée essentielle y est, même mal écrite), " +
        "puis une phrase d'explication bienveillante.\n" +
        $"QUESTION : {q.Prompt}\nRÉPONSE ATTENDUE : {q.Reference}\nRÉPONSE DE L'ÉLÈVE : {answer.Trim()}";

    /// <summary>« JUSTE » ou « FAUX » en tête de la réponse du prof : null si elle ne commence par aucun des deux (on ne devine pas).</summary>
    public static (bool Ok, string Comment)? ParseGrade(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        var m = Regex.Match(reply.Trim().TrimStart('*', '"', ' '), @"^(JUSTE|FAUX)\b[\s.:,;\-—*""]*(?<c>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return m.Success ? (m.Groups[1].Value.Equals("JUSTE", StringComparison.OrdinalIgnoreCase), m.Groups["c"].Value.Trim().Trim('*')) : null;
    }

    /// <summary>La consigne pour un indice : le prof aide à avancer SANS donner la réponse ni la valeur à trouver.</summary>
    public static string Hint(TestQuestion q, int number) =>
        $"L'élève passe un test et te demande l'indice n°{number} (sur {TestSpec.MaxHints}) pour cette question. Donne un coup de pouce en une ou deux phrases : la méthode ou la notion à utiliser, " +
        "JAMAIS la réponse, ni le résultat d'un calcul, ni quelle proposition est la bonne.\n" +
        $"QUESTION : {q.Prompt}" + (q.Data.Count > 0 ? "\nDONNÉES : " + string.Join(" ; ", q.Data) : "") + (q.Choices.Count > 0 ? "\nPROPOSITIONS : " + string.Join(" / ", q.Choices) : "");
}
