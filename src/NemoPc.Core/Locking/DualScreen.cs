using System.Text.Json;
using NemoPc.Core.Ai;

namespace NemoPc.Core.Locking;

/// <summary>Un écran, vu de la logique pure (le dessin des fenêtres reste dans l'app).</summary>
public readonly record struct ScreenInfo(string Name, PixelRect Bounds, bool Primary);

/// <summary>Ce que la page affichée demande à l'app (événement « workspace » de la page).</summary>
public enum WorkspaceKind
{
    /// <summary>Une seule surface : QCM, calcul, formule, leçon… Les écrans secondaires restent des couvertures.</summary>
    Single,
    /// <summary>Tâche complexe sur documents : énoncé et documents d'un côté, réponse de l'autre.</summary>
    Problem
}

/// <summary>Répartition décidée pour l'instant : quel écran porte l'énoncé/les documents, lesquels restent des couvertures.</summary>
public sealed record DualPlan(bool Split, string? DocsScreen, IReadOnlyList<string> CoverScreens)
{
    public static DualPlan None(IEnumerable<string> others) => new(false, null, others.ToList());
}

/// <summary>
/// Double écran des tâches complexes. Règles (volontairement courtes : pas de gadget) :
/// - un seul écran, ou une tâche simple : rien ne change (la page se range toute seule, onglets Documents / Travail) ;
/// - tâche complexe ET un écran de plus : le travail reste sur l'écran principal, l'énoncé et les documents passent sur
///   l'autre écran (le plus grand si plusieurs) — les autres écrans restent des couvertures ;
/// - l'élève peut tout regrouper sur un écran (« userMerged ») : le choix tient pour la session.
/// </summary>
public static class DualScreen
{
    public static DualPlan Plan(IReadOnlyList<ScreenInfo> screens, string mainScreen, WorkspaceKind kind, bool userMerged)
    {
        var others = screens.Where(s => s.Name != mainScreen).ToList();
        if (kind != WorkspaceKind.Problem || userMerged || others.Count == 0) return DualPlan.None(others.Select(s => s.Name));
        // Le plus grand écran secondaire : un énoncé avec tableaux et graphiques s'y lit mieux. À égalité, l'ordre du système.
        var docs = others.OrderByDescending(s => (long)s.Bounds.Width * s.Bounds.Height).First();
        return new DualPlan(true, docs.Name, others.Where(s => s.Name != docs.Name).Select(s => s.Name).ToList());
    }

    /// <summary>Rôle de la fenêtre principale : « work » si l'énoncé est parti sur l'autre écran, sinon « all » (tout dans la page).</summary>
    public static string MainRole(DualPlan plan) => plan.Split ? "work" : "all";

    /// <summary>Lit le message « workspace » de la page. Texte inconnu → Single (le plus sûr).</summary>
    public static WorkspaceKind ParseKind(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) return WorkspaceKind.Single;
        return k.GetString() == "problem" ? WorkspaceKind.Problem : WorkspaceKind.Single;
    }

    /// <summary>
    /// URL de la fenêtre « énoncé » : la même page d'exercice, avec #pane=docs (la page n'affiche alors que les documents,
    /// en grand). On repart de l'URL courante de la fenêtre principale : jamais une adresse fournie par la page.
    /// </summary>
    public static string? DocsUrl(string? currentUrl, string? serverUrl)
    {
        if (!NemoPc.Core.Assistants.ExerciseLink.IsTrusted(currentUrl, serverUrl)) return null;
        var u = new UriBuilder(new Uri(currentUrl!)) { Fragment = "pane=docs" };
        return u.Uri.ToString();
    }

    public const int MaxSyncBytes = 2048;

    /// <summary>
    /// Les deux fenêtres se parlent par l'app (relais) : document affiché, défilement, zoom du texte, étape en cours,
    /// passage surligné. Rien d'autre ne passe, et chaque champ est borné : la page est du contenu, jamais une consigne.
    /// Renvoie le JSON nettoyé, ou null si le message est refusé.
    /// </summary>
    public static string? SanitizeSync(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxSyncBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var clean = new Dictionary<string, object>();
            if (Int(root, "doc") is { } d && d is >= 0 and <= 19) clean["doc"] = d;
            if (Int(root, "step") is { } s && s is >= 0 and <= 99) clean["step"] = s;
            if (Num(root, "scroll") is { } sc && sc is >= 0 and <= 1) clean["scroll"] = Math.Round(sc, 4);
            if (Num(root, "zoom") is { } z && z is >= 0.6 and <= 2.5) clean["zoom"] = Math.Round(z, 2);
            if (root.TryGetProperty("hl", out var hl) && hl.ValueKind == JsonValueKind.String)
            {
                var text = (hl.GetString() ?? "").Trim();
                if (text.Length is > 0 and <= 200) clean["hl"] = text;
            }
            if (root.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.String && from.GetString() is "docs" or "work") clean["from"] = from.GetString()!;
            return clean.Count == 0 ? null : JsonSerializer.Serialize(clean);
        }
        catch (JsonException) { return null; }
    }

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
    private static double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) ? n : null;
}
