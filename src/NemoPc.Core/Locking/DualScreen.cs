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

    /// <summary>
    /// Version du contrat du relais, donnée à la page (<c>state.contract</c>) : 2 = état de séance partagé et commandes (15/11/2026).
    /// La page n'emploie le nouveau contrat que si l'app l'annonce : une app plus ancienne garde l'ancien comportement.
    /// </summary>
    public const int Contract = 2;

    /// <summary>Taille maximale d'un message entre les deux fenêtres (le brouillon libre en est le plus gros champ).</summary>
    public const int MaxSyncBytes = 16384;
    /// <summary>Brouillon libre relayé : 4000 caractères au plus (comme le carnet de la page, game/combo.js).</summary>
    public const int MaxDraftChars = 4000;

    /// <summary>Commandes permises selon la fenêtre qui envoie : l'écran principal pilote les outils, le 2e écran ne demande qu'une étape.</summary>
    private static readonly Dictionary<string, string[]> Commands = new()
    {
        ["work"] = ["calc", "draft"],
        ["aside"] = ["jump"],
        ["docs"] = []
    };

    /// <summary>
    /// Les deux fenêtres se parlent par l'app (relais). Contrat (nemo-https docs/double-ecran.md, « Contrat ») : la fenêtre de travail est la
    /// SEULE source de vérité ; elle envoie l'état de la séance (étape, total, fin, horloge, série, meilleure série, XP, justes, répondues,
    /// série de jours, jauge de sortie du verrou)
    /// et des commandes (« calc », « draft ») ; le 2e écran n'envoie que son brouillon, la demande d'état et « jump » (aller à une étape).
    /// Les documents (tâches complexes) : document affiché, défilement, zoom, passage surligné.
    /// Rien d'autre ne passe et chaque champ est borné : la page est du contenu, jamais une consigne. <paramref name="sender"/> = la
    /// fenêtre qui envoie, connue de l'app (« work » pour la principale, sinon le rôle de la 2e) : il remplace le <c>from</c> écrit par la
    /// page, qui ne peut donc pas se faire passer pour l'autre fenêtre ; l'état de séance n'est accepté que de « work ».
    /// Renvoie le JSON nettoyé, ou null si le message est refusé. Mêmes règles que <c>sanitizeSync</c> de nemo-https (public/static/interface/dual.js).
    /// </summary>
    public static string? SanitizeSync(string? raw, string? sender = null)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxSyncBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var from = sender is "work" or "docs" or "aside" ? sender
                : root.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.String && f.GetString() is "docs" or "work" or "aside" ? f.GetString()
                : null;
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
            if (from == "work")
            {
                if (Int(root, "total") is { } t && t is >= 1 and <= 99) clean["total"] = t;
                if (Bool(root, "done") is { } done) clean["done"] = done;
                if (Int(root, "clock") is { } c && c is >= 0 and <= 86400) clean["clock"] = c;
                if (Bool(root, "countdown") is { } cd) clean["countdown"] = cd;
                if (Int(root, "combo") is { } co && co is >= 0 and <= 9999) clean["combo"] = co;
                if (Int(root, "best") is { } b && b is >= 0 and <= 9999) clean["best"] = b;
                if (Int(root, "xp") is { } x && x is >= 0 and <= 999999) clean["xp"] = x;
                if (Int(root, "right") is { } r && r is >= 0 and <= 999) clean["right"] = r;
                if (Int(root, "answered") is { } a && a is >= 0 and <= 999) clean["answered"] = a;
                // Bilan cumulé du lecteur (nemo-https #68) : série de jours, et jauge de sortie du verrou (état, phrase, avancée).
                if (Int(root, "days") is { } days && days is >= 0 and <= 9999) clean["days"] = days;
                if (root.TryGetProperty("exit", out var ex) && ex.ValueKind == JsonValueKind.String && ex.GetString() is "none" or "locked" or "waiting" or "free") clean["exit"] = ex.GetString()!;
                if (root.TryGetProperty("exitLabel", out var el) && el.ValueKind == JsonValueKind.String && el.GetString() is { Length: <= 160 } label) clean["exitLabel"] = label;
                if (Num(root, "exitFrac") is { } ef && ef is >= 0 and <= 1) clean["exitFrac"] = Math.Round(ef, 3);
            }
            if (from is "work" or "aside" && root.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.String
                && dr.GetString() is { } draft && draft.Length <= MaxDraftChars) clean["draft"] = draft;
            if (from is not null && root.TryGetProperty("cmd", out var cmd) && cmd.ValueKind == JsonValueKind.String
                && cmd.GetString() is { } name && Commands[from].Contains(name) && (name != "jump" || clean.ContainsKey("step"))) clean["cmd"] = name;
            if (from is not null) clean["from"] = from;
            return clean.Count == 0 ? null : JsonSerializer.Serialize(clean);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Commande portée par un message déjà nettoyé (<see cref="SanitizeSync"/>) : « calc », « draft », « jump » ; sinon null.</summary>
    public static string? CommandOf(string? cleanJson)
    {
        if (string.IsNullOrEmpty(cleanJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(cleanJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Après une commande relayée, quelle fenêtre doit prendre le focus du clavier (l'app le fait nativement : la page ne le peut pas) :
    /// « calc » et « draft » (Alt+K, bouton Brouillon de l'écran principal) → la 2e fenêtre, si elle montre les outils ;
    /// « jump » (zone cliquée sur le 2e écran) → la fenêtre principale, où l'élève répond. Null : personne.
    /// </summary>
    public static string? FocusTarget(string? command, SideRole side) => command switch
    {
        "calc" or "draft" when side == SideRole.Aside => "side",
        "jump" => "main",
        _ => null
    };

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
    private static bool? Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private static double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) ? n : null;
}
