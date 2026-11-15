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

/// <summary>Ce que montre la fenêtre du 2e écran.</summary>
public enum SideRole
{
    /// <summary>Pas de 2e fenêtre : les autres écrans sont des couvertures.</summary>
    None,
    /// <summary>Tâche complexe : l'énoncé et les documents (#pane=docs).</summary>
    Docs,
    /// <summary>Exercice ordinaire : le suivi de la séance et les outils — brouillon, calculatrice, zones (#pane=aside).</summary>
    Aside
}

/// <summary>Répartition décidée pour l'instant : quel écran porte la 2e fenêtre (documents ou outils), lesquels restent des couvertures.</summary>
public sealed record DualPlan(bool Split, string? DocsScreen, IReadOnlyList<string> CoverScreens, SideRole Side = SideRole.None)
{
    public static DualPlan None(IEnumerable<string> others) => new(false, null, others.ToList());
}

/// <summary>
/// Double écran. Règles (décidées avec l'élève le 15/11/2026 ; volontairement courtes) :
/// - la question est TOUJOURS sur l'écran principal de Windows (fenêtre principale, rôle « work ») ;
/// - un seul écran, ou l'élève a tout regroupé (« userMerged », tient pour la session) : tout est dans la page (rôle « all ») ;
/// - au moins un écran de plus : le plus grand des autres porte une 2e fenêtre — l'énoncé et les documents pour une tâche
///   complexe (<see cref="SideRole.Docs"/>), sinon le suivi de la séance et les outils (<see cref="SideRole.Aside"/>) ;
///   les écrans restants sont des couvertures.
/// </summary>
public static class DualScreen
{
    public static DualPlan Plan(IReadOnlyList<ScreenInfo> screens, string mainScreen, WorkspaceKind kind, bool userMerged)
    {
        var others = screens.Where(s => s.Name != mainScreen).ToList();
        if (userMerged || others.Count == 0) return DualPlan.None(others.Select(s => s.Name));
        // Le plus grand écran secondaire : un énoncé avec tableaux et graphiques (ou un grand brouillon) s'y lit mieux. À égalité, l'ordre du système.
        var side = others.OrderByDescending(s => (long)s.Bounds.Width * s.Bounds.Height).First();
        return new DualPlan(true, side.Name, others.Where(s => s.Name != side.Name).Select(s => s.Name).ToList(),
            kind == WorkspaceKind.Problem ? SideRole.Docs : SideRole.Aside);
    }

    /// <summary>Nom du rôle de la 2e fenêtre, tel que la page le lit (<c>window.__nemoDualInit.role</c>, <c>#pane=…</c>).</summary>
    public static string RoleName(SideRole role) => role == SideRole.Docs ? "docs" : "aside";

    /// <summary>
    /// URL de la 2e fenêtre : la même page d'exercice avec #pane=docs ou #pane=aside. On repart de l'URL courante de la fenêtre
    /// principale (jamais d'une adresse fournie par la page) ; null hors d'un exercice de confiance (attente, assistant, résultats).
    /// </summary>
    public static string? SideUrl(string? currentUrl, string? serverUrl, SideRole role)
    {
        if (role == SideRole.None || !NemoPc.Core.Assistants.ExerciseLink.IsTrusted(currentUrl, serverUrl)) return null;
        var u = new UriBuilder(new Uri(currentUrl!)) { Fragment = "pane=" + RoleName(role) };
        return u.Uri.ToString();
    }

    /// <summary>
    /// La 2e fenêtre doit-elle recharger ? Documents : à chaque étape (chaque étape a ses documents). Outils : seulement quand
    /// l'exercice change (même adresse sans la requête) — le brouillon et la calculatrice restent d'une étape à l'autre ;
    /// l'étape en cours arrive par le relais.
    /// </summary>
    public static bool NeedsReload(string? shownUrl, string wantedUrl, SideRole role)
    {
        if (string.IsNullOrEmpty(shownUrl) || !Uri.TryCreate(shownUrl, UriKind.Absolute, out var shown) || !Uri.TryCreate(wantedUrl, UriKind.Absolute, out var wanted)) return true;
        if (role == SideRole.Docs) return !string.Equals(shown.AbsoluteUri, wanted.AbsoluteUri, StringComparison.Ordinal);
        return !string.Equals(shown.GetLeftPart(UriPartial.Path), wanted.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase)
            || !shown.Fragment.Equals(wanted.Fragment, StringComparison.Ordinal);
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
    public static string? DocsUrl(string? currentUrl, string? serverUrl) => SideUrl(currentUrl, serverUrl, SideRole.Docs);

    public const int MaxSyncBytes = 2048;

    /// <summary>
    /// Les deux fenêtres se parlent par l'app (relais) : document affiché, défilement, zoom du texte, étape en cours (aussi pour la fenêtre des outils),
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
            if (root.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.String && from.GetString() is "docs" or "work" or "aside") clean["from"] = from.GetString()!;
            return clean.Count == 0 ? null : JsonSerializer.Serialize(clean);
        }
        catch (JsonException) { return null; }
    }

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
    private static double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) ? n : null;
}
