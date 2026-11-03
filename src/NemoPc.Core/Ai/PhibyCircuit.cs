using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>Ce que la question demande de mesurer sur le schéma : une tension (« u ») ou une intensité (« i ») sur un dipôle, dans le sens de la flèche affichée (« fwd » par défaut, de <c>from</c> vers <c>to</c>).</summary>
public sealed record CircuitMeasure(string Quantity, string Edge, string Dir);

/// <summary>
/// Un schéma électrique dans une question de test (champ <c>circuit</c> : <c>{nodes, edges, measure?}</c>, même forme que le type d'exercice « circuit » du site, voir
/// nemo-https/src/circuit.js). La page dessine le schéma avec une copie de ce module (Assets/Phiby/vendor/circuit.js) ; la VALEUR d'une question numérique est calculée
/// ICI, par analyse nodale en courant continu, à partir de <c>measure</c> : jamais recopiée d'une IA, et jamais confiée à la page (la correction reste côté application).
/// Pur, testable. Mêmes règles et mêmes conventions que le site : nœuds sur une grille 0-8, dipôles entre nœuds alignés ; une pile a son + côté <c>to</c> ;
/// diode, LED, moteur et GBF ne sont pas résolubles (le dessin reste possible, pas la mesure).
/// </summary>
public static class PhibyCircuit
{
    private const int MaxCoord = 8, MaxEdges = 24, MaxRawLength = 20_000;

    private static readonly HashSet<string> Types = ["resistor", "battery", "lamp", "switch", "capacitor", "inductor", "diode", "led", "motor", "ammeter", "voltmeter", "gbf", "wire"];

    private sealed record Node(string Id, int X, int Y);
    private sealed record Comp(string Type, double? Ohms, double? Volts, bool Closed);
    private sealed record Edge(string Id, string From, string To, Comp Comp);

    /// <summary>La raison pour laquelle ce schéma est inutilisable (en français, pour le journal), ou null s'il est valide. Ne regarde pas <c>measure</c> (voir <see cref="Measure"/>).</summary>
    public static string? Problem(JsonElement circuit) => TryRead(circuit, out _, out _, out var problem) ? null : problem;

    /// <summary>Le texte JSON à garder dans la question (nœuds, dipôles et mesure seulement), ou null si le schéma est invalide ou trop gros.</summary>
    public static string? Normalize(JsonElement circuit)
    {
        if (circuit.ValueKind != JsonValueKind.Object || Problem(circuit) is not null) return null;
        var raw = circuit.GetRawText();
        return raw.Length <= MaxRawLength ? raw : null;
    }

    /// <summary>La mesure demandée, si <c>measure</c> existe et est bien formée (grandeur u/i, dipôle existant).</summary>
    public static CircuitMeasure? ReadMeasure(JsonElement circuit)
    {
        if (circuit.ValueKind != JsonValueKind.Object || !circuit.TryGetProperty("measure", out var m) || m.ValueKind != JsonValueKind.Object) return null;
        var quantity = Text(m, "quantity");
        var edge = Text(m, "edge");
        var dir = Text(m, "dir");
        if (quantity is not ("u" or "i") || edge.Length == 0) return null;
        return new CircuitMeasure(quantity, edge, dir == "back" ? "back" : "fwd");
    }

    /// <summary>
    /// La valeur mesurée (signée, dans le sens de la flèche affichée), ou null si le schéma n'est pas valide, si le dipôle n'existe pas ou si le circuit n'est pas
    /// résoluble (composant non linéaire, ohms ou volts manquants, matrice singulière).
    /// </summary>
    public static double? Measure(JsonElement circuit, CircuitMeasure measure)
    {
        if (!TryRead(circuit, out var nodes, out var edges, out _)) return null;
        var edge = edges.FirstOrDefault(e => e.Id == measure.Edge);
        if (edge is null) return null;
        var solution = Solve(nodes, edges);
        if (solution is null) return null;
        var raw = measure.Quantity == "i" ? solution.Value.I[edge.Id] : solution.Value.V[edge.To] - solution.Value.V[edge.From];
        var value = Math.Round((measure.Dir == "back" ? -1 : 1) * raw * 1e9) / 1e9;
        return value == 0 ? 0 : value; // jamais -0
    }

    private static string Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    private static bool Finite(JsonElement o, string name, out double value)
    {
        value = 0;
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out value) && double.IsFinite(value);
    }

    // Même validation que circuitProblem du site (sans les questions « items »).
    private static bool TryRead(JsonElement circuit, out List<Node> nodes, out List<Edge> edges, out string? problem)
    {
        nodes = [];
        edges = [];
        problem = null;
        if (circuit.ValueKind != JsonValueKind.Object || !circuit.TryGetProperty("nodes", out var rawNodes) || rawNodes.ValueKind != JsonValueKind.Array || rawNodes.GetArrayLength() < 2)
        {
            problem = "nodes[] requis (au moins 2 nœuds).";
            return false;
        }
        var byId = new Dictionary<string, Node>();
        foreach (var n in rawNodes.EnumerateArray())
        {
            if (n.ValueKind != JsonValueKind.Object || Text(n, "id").Length == 0 || !Coord(n, "x", out var x) || !Coord(n, "y", out var y))
            {
                problem = "chaque nœud = {id, x, y} avec x et y entiers entre 0 et 8.";
                return false;
            }
            var node = new Node(Text(n, "id"), x, y);
            if (!byId.TryAdd(node.Id, node)) { problem = "nœud en double : " + node.Id; return false; }
            nodes.Add(node);
        }
        if (!circuit.TryGetProperty("edges", out var rawEdges) || rawEdges.ValueKind != JsonValueKind.Array || rawEdges.GetArrayLength() < 2 || rawEdges.GetArrayLength() > MaxEdges)
        {
            problem = $"edges[] requis (2 à {MaxEdges} dipôles).";
            return false;
        }
        var ids = new HashSet<string>();
        var pairs = new HashSet<string>();
        foreach (var e in rawEdges.EnumerateArray())
        {
            var id = e.ValueKind == JsonValueKind.Object ? Text(e, "id") : "";
            if (id.Length == 0 || !ids.Add(id)) { problem = "chaque dipôle a un id unique."; return false; }
            if (!byId.TryGetValue(Text(e, "from"), out var a) || !byId.TryGetValue(Text(e, "to"), out var b) || a == b)
            {
                problem = $"dipôle {id} : from et to doivent être deux nœuds existants différents.";
                return false;
            }
            if (a.X != b.X && a.Y != b.Y) { problem = $"dipôle {id} : les deux nœuds doivent être alignés."; return false; }
            var comp = new Comp("wire", null, null, true);
            if (e.TryGetProperty("comp", out var c))
            {
                var type = c.ValueKind == JsonValueKind.Object ? Text(c, "type") : "";
                if (!Types.Contains(type)) { problem = $"dipôle {id} : type de composant inconnu."; return false; }
                double? ohms = null, volts = null;
                if (c.TryGetProperty("ohms", out _)) { if (!Finite(c, "ohms", out var o) || o <= 0) { problem = $"dipôle {id} : ohms = nombre > 0."; return false; } ohms = o; }
                if (c.TryGetProperty("volts", out _)) { if (!Finite(c, "volts", out var v)) { problem = $"dipôle {id} : volts = nombre."; return false; } volts = v; }
                comp = new Comp(type, ohms, volts, !(c.TryGetProperty("closed", out var closed) && closed.ValueKind == JsonValueKind.False));
            }
            if (!pairs.Add(string.CompareOrdinal(a.Id, b.Id) <= 0 ? a.Id + "|" + b.Id : b.Id + "|" + a.Id)) { problem = $"dipôle {id} : deux dipôles entre les mêmes nœuds."; return false; }
            edges.Add(new Edge(id, a.Id, b.Id, comp));
        }
        // d'un seul tenant
        var reach = new HashSet<string> { nodes[0].Id };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var e in edges)
                if (reach.Contains(e.From) != reach.Contains(e.To)) { reach.Add(e.From); reach.Add(e.To); grew = true; }
        }
        if (reach.Count != nodes.Count) { problem = "le circuit doit être d'un seul tenant."; return false; }
        return true;
    }

    private static bool Coord(JsonElement n, string name, out int value)
    {
        value = 0;
        return n.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out value) && value is >= 0 and <= MaxCoord;
    }

    private sealed record Stamp(string EdgeId, int A, int B, double G);
    private sealed record Source(string EdgeId, int A, int B, double V);

    /// <summary>Analyse nodale modifiée (potentiels et courants de from vers to), élimination de Gauss à pivot partiel : la même que le site.</summary>
    private static (Dictionary<string, double> V, Dictionary<string, double> I)? Solve(List<Node> nodes, List<Edge> edges)
    {
        var index = nodes.Select((n, k) => (n.Id, k)).ToDictionary(t => t.Id, t => t.k - 1); // le premier nœud sert de masse (−1)
        var stamps = new List<Stamp>();
        var sources = new List<Source>();
        foreach (var e in edges)
        {
            var a = index[e.From];
            var b = index[e.To];
            switch (e.Comp.Type)
            {
                case "resistor" or "lamp":
                    if (e.Comp.Ohms is not { } ohms || ohms <= 0) return null;
                    stamps.Add(new Stamp(e.Id, a, b, 1 / ohms));
                    break;
                case "battery":
                    if (e.Comp.Volts is not { } volts) return null;
                    sources.Add(new Source(e.Id, a, b, volts));
                    break;
                case "wire" or "ammeter" or "inductor":
                    sources.Add(new Source(e.Id, a, b, 0));
                    break;
                case "switch" when e.Comp.Closed:
                    sources.Add(new Source(e.Id, a, b, 0));
                    break;
                case "voltmeter" or "capacitor" or "switch":
                    break; // circuit ouvert : aucun courant
                default:
                    return null; // diode, LED, moteur, GBF : hors du modèle linéaire continu
            }
        }
        var nv = nodes.Count - 1;
        var n = nv + sources.Count;
        var m = new double[n, n + 1];
        for (var k = 0; k < nv; k++) m[k, k] += 1e-15; // évite une matrice singulière si un morceau du circuit flotte
        foreach (var s in stamps)
        {
            if (s.A >= 0) m[s.A, s.A] += s.G;
            if (s.B >= 0) m[s.B, s.B] += s.G;
            if (s.A >= 0 && s.B >= 0) { m[s.A, s.B] -= s.G; m[s.B, s.A] -= s.G; }
        }
        for (var j = 0; j < sources.Count; j++)
        {
            var s = sources[j];
            var col = nv + j;
            if (s.A >= 0) { m[s.A, col] += 1; m[col, s.A] -= 1; }
            if (s.B >= 0) { m[s.B, col] -= 1; m[col, s.B] += 1; }
            m[col, n] = s.V; // V(to) − V(from) = v
        }
        for (var col = 0; col < n; col++)
        {
            var best = col;
            for (var r = col + 1; r < n; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[best, col])) best = r;
            if (Math.Abs(m[best, col]) < 1e-14) return null;
            if (best != col) for (var k = 0; k <= n; k++) (m[col, k], m[best, k]) = (m[best, k], m[col, k]);
            for (var r = 0; r < n; r++)
            {
                if (r == col) continue;
                var f = m[r, col] / m[col, col];
                if (f != 0) for (var k = col; k <= n; k++) m[r, k] -= f * m[col, k];
            }
        }
        var x = new double[n];
        for (var k = 0; k < n; k++)
        {
            x[k] = m[k, n] / m[k, k];
            if (!double.IsFinite(x[k])) return null;
        }
        static double Clean(double value) => Math.Abs(value) < 1e-9 ? 0 : value;
        var v = new Dictionary<string, double>();
        for (var k = 0; k < nodes.Count; k++) v[nodes[k].Id] = k == 0 ? 0 : Clean(x[k - 1]);
        var i = edges.ToDictionary(e => e.Id, _ => 0.0);
        foreach (var s in stamps) i[s.EdgeId] = Clean(s.G * ((s.A >= 0 ? x[s.A] : 0) - (s.B >= 0 ? x[s.B] : 0)));
        for (var j = 0; j < sources.Count; j++) i[sources[j].EdgeId] = Clean(x[nv + j]);
        return (v, i);
    }

    /// <summary>L'unité et les unités proposées par défaut pour une mesure (quand le prof n'en donne pas).</summary>
    public static (string Unit, IReadOnlyList<string> Choices) DefaultUnits(CircuitMeasure measure) =>
        measure.Quantity == "i" ? ("A", ["A", "mA", "V", "Ω"]) : ("V", ["V", "mV", "A", "W"]);
}
