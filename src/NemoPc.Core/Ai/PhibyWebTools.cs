using System.Text;
using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>Une page lue dans la visionneuse : adresse, titre, texte principal et (si demandé) les éléments numérotés que Phiby peut viser.</summary>
public sealed record WebPage(string Url, string Title, string Text, IReadOnlyList<WebElement> Elements);

/// <summary>Le résultat d'une navigation : la page atteinte, ou la raison du refus ou de l'échec.</summary>
public sealed record WebNavigation(bool Ok, string Url, string Title, string Message = "");

/// <summary>Le résultat d'une action sur la page (clic, saisie, défilement).</summary>
public sealed record WebActionResult(bool Ok, string Message);

/// <summary>
/// La visionneuse web de Phiby (Windows : une fenêtre WebView2 à côté du panneau). Abstraite pour les tests. Chaque navigation, même provoquée par un clic,
/// repasse par <see cref="WebUrlPolicy"/> côté fenêtre ; l'élève voit tout ce qui s'y passe.
/// </summary>
public interface IPhibyBrowser
{
    string? CurrentUrl { get; }
    Task<WebNavigation> NavigateAsync(Uri uri, CancellationToken ct);
    Task<WebNavigation> BackAsync(CancellationToken ct);
    /// <summary>Le texte principal ; <paramref name="numberElements"/> : numérote aussi les liens, boutons et champs visibles (pour cliquer ou écrire).</summary>
    Task<WebPage> ReadAsync(bool numberElements, CancellationToken ct);
    Task<IReadOnlyList<WebSearchHit>> ReadSearchResultsAsync(CancellationToken ct);
    Task<WebActionResult> ClickAsync(int id, CancellationToken ct);
    Task<WebActionResult> TypeAsync(int id, string text, bool submit, CancellationToken ct);
    Task<WebActionResult> ScrollAsync(bool down, CancellationToken ct);
}

/// <summary>
/// Les outils web de Phiby : chercher, ouvrir, lire (droit « Internet ») ; cliquer, écrire, faire défiler (droit « Piloter des pages »). Chaque outil relit
/// les droits au moment de l'appel. Garde-fous : <see cref="WebUrlPolicy"/> pour chaque adresse, <see cref="WebElementPolicy"/> pour chaque clic et chaque saisie,
/// et tout ce qui vient d'une page est rendu entre marqueurs comme une DONNÉE (<see cref="WebData"/>), jamais comme une consigne.
/// </summary>
public sealed class PhibyWebTools : IToolSource
{
    public const int PageChars = 20_000;
    /// <summary>Après une ouverture ou une action, le début de la page seulement (le reste avec web_lire) : la conversation ne gonfle pas à chaque clic.</summary>
    public const int PreviewChars = 6_000;
    public const int MaxListedElements = 150;

    private readonly Func<PhibyPermissions> _permissions;
    private readonly Func<IPhibyBrowser?> _browser;
    private readonly Func<WebContext> _context;
    private readonly Func<string?> _searchTemplate;
    private readonly Action<string>? _onActivity;
    private readonly Func<Uri, CancellationToken, Task<bool>>? _confirmOpen;
    private Dictionary<int, WebElement> _elements = [];
    // Revue sécurité tour 3 (M6) : ce que la conversation a déjà lu de non fiable (page, document, écran…) et les adresses qu'elle a vues
    // telles quelles (résultats de recherche, liens des pages lues) — voir WebOpenPolicy.
    private bool _untrusted;
    private readonly HashSet<string> _knownUrls = new(StringComparer.Ordinal);
    private readonly HashSet<string> _knownHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="confirmOpen">Demande à l'élève s'il veut ouvrir une adresse (voir <see cref="WebOpenPolicy"/>) ; absent = une telle adresse est refusée.</param>
    public PhibyWebTools(Func<PhibyPermissions> permissions, Func<IPhibyBrowser?> browser, Func<WebContext>? context = null, Func<string?>? searchTemplate = null,
        Action<string>? onActivity = null, Func<Uri, CancellationToken, Task<bool>>? confirmOpen = null)
    {
        _permissions = permissions;
        _browser = browser;
        _context = context ?? (() => WebContext.Free);
        _searchTemplate = searchTemplate ?? (() => null);
        _onActivity = onActivity;
        _confirmOpen = confirmOpen;
    }

    /// <summary>La conversation vient de lire un contenu non fiable hors du web (document, presse-papiers, écran, cours) : la prochaine adresse
    /// nouvelle que Phiby voudra ouvrir demandera l'accord de l'élève.</summary>
    public void NoteUntrustedContent() => _untrusted = true;

    /// <summary>Nouvelle conversation : plus rien de lu, plus d'adresse connue.</summary>
    public void ResetConversation()
    {
        _untrusted = false;
        _knownUrls.Clear();
        _knownHosts.Clear();
        _elements = [];
    }

    private void Remember(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        _knownUrls.Add(uri.AbsoluteUri);
        _knownHosts.Add(uri.Host);
    }

    private const string NoArgs = """{"type":"object","properties":{}}""";

    /// <summary>Les outils montrés au modèle : rien sans « Internet », la lecture avec, le pilotage en plus avec « Piloter des pages » (relu à chaque tour).</summary>
    public IReadOnlyList<LlmTool> Tools
    {
        get
        {
            var p = _permissions();
            return !p.Web ? [] : p.WebControl ? AllTools : AllTools.Where(t => t.Name is not ("web_cliquer" or "web_saisir" or "web_defiler")).ToList();
        }
    }

    public static IReadOnlyList<LlmTool> AllTools { get; } =
    [
        new("web_chercher", "Cherche sur le web (moteur réglé par l'élève, filtre strict) : la page de résultats s'ouvre dans la visionneuse de Phiby, sous les yeux de l'élève, et tu reçois titres, adresses et extraits. Nécessite l'autorisation « Internet ».",
            """{"type":"object","properties":{"requete":{"type":"string","description":"Les mots à chercher, ex. « théorème de Thalès démonstration »"}},"required":["requete"]}"""),
        new("web_ouvrir", "Ouvre une page web (http ou https) dans la visionneuse et renvoie son titre et le début de son texte principal. Nécessite l'autorisation « Internet ».",
            """{"type":"object","properties":{"url":{"type":"string","description":"L'adresse complète, ex. https://fr.wikipedia.org/wiki/Atome"}},"required":["url"]}"""),
        new("web_lire", "Relit la page affichée dans la visionneuse (celle que l'élève regarde peut-être) : texte principal par pages de 20 000 caractères (paramètre « debut ») et, avec « Piloter des pages », la liste numérotée des liens, boutons et champs. Nécessite l'autorisation « Internet ».",
            """{"type":"object","properties":{"debut":{"type":"integer","description":"Position du premier caractère à lire (pagination)"}}}"""),
        new("web_retour", "Revient à la page précédente de la visionneuse. Nécessite l'autorisation « Internet ».", NoArgs),
        new("web_cliquer", "Clique sur l'élément numéro « element » de la DERNIÈRE lecture (web_lire, web_ouvrir ou action précédente). Jamais pour acheter, payer, s'abonner, télécharger ou installer. Nécessite l'autorisation « Piloter des pages ».",
            """{"type":"object","properties":{"element":{"type":"integer","description":"Le numéro entre crochets, ex. 12 pour [12]"}},"required":["element"]}"""),
        new("web_saisir", "Écrit un texte dans le champ numéro « element » (recherche d'un site, formulaire d'exercice). Jamais de mot de passe, de code, de carte bancaire ni de donnée personnelle. « valider » = appuyer sur Entrée après. Nécessite l'autorisation « Piloter des pages ».",
            """{"type":"object","properties":{"element":{"type":"integer"},"texte":{"type":"string","description":"500 caractères au plus"},"valider":{"type":"boolean"}},"required":["element","texte"]}"""),
        new("web_defiler", "Fait défiler la page affichée d'un écran vers le bas ou vers le haut. Nécessite l'autorisation « Piloter des pages ».",
            """{"type":"object","properties":{"sens":{"type":"string","enum":["bas","haut"]}},"required":["sens"]}""")
    ];

    public bool Owns(string toolName) => AllTools.Any(t => t.Name == toolName);

    private static ToolOutcome Refused(string box) =>
        new($"L'élève n'a pas autorisé ça. Dis-lui de cocher « {box} » dans le menu « + » du panneau Phiby si tu en as besoin, puis continue sans.", IsError: true);

    private static ToolOutcome Error(string text) => new(text, IsError: true);

    public async Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        var permissions = _permissions();
        JsonElement args;
        try { args = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson).RootElement.Clone(); }
        catch (JsonException) { return Error("Arguments illisibles (JSON attendu)."); }
        if (args.ValueKind != JsonValueKind.Object) return Error("Arguments illisibles (objet JSON attendu).");
        string? Str(string name) => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int? Int(string name) => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

        var acts = toolName is "web_cliquer" or "web_saisir" or "web_defiler";
        if (!permissions.Web) return Refused("Internet");
        if (acts && !permissions.WebControl) return Refused("Piloter des pages");
        if (_browser() is not { } browser) return Error("La visionneuse web n'est pas disponible ici.");
        var context = _context();

        switch (toolName)
        {
            case "web_chercher":
            {
                var query = Str("requete")?.Trim();
                if (string.IsNullOrEmpty(query)) return Error("« requete » est obligatoire.");
                if (query.Length > 300) return Error("Recherche trop longue (300 caractères au plus).");
                var url = WebSearch.ResultsUrl(query, _searchTemplate());
                var verdict = WebUrlPolicy.Check(url, context);
                if (!verdict.Ok) return Error(verdict.Reason);
                _onActivity?.Invoke("Phiby cherche sur le web…");
                var nav = await browser.NavigateAsync(verdict.Uri!, ct).ConfigureAwait(false);
                if (!nav.Ok) return Error("Recherche impossible : " + nav.Message);
                var hits = WebSearch.Clean(await browser.ReadSearchResultsAsync(ct).ConfigureAwait(false), nav.Url, context);
                _untrusted = true; // titres et extraits viennent de pages quelconques
                foreach (var hit in hits) _knownUrls.Add(Uri.TryCreate(hit.Url, UriKind.Absolute, out var h) ? h.AbsoluteUri : hit.Url);
                if (hits.Count == 0)
                    return Error("La page de résultats n'a rien donné de lisible (peut-être une vérification anti-robot : ne la contourne jamais). Dis à l'élève de regarder la visionneuse, ou reformule.");
                return new ToolOutcome($"{hits.Count} résultat(s) pour « {query} » (ouvre le plus pertinent avec web_ouvrir) :\n" + WebData.Wrap(nav.Url, WebSearch.Format(hits)));
            }

            case "web_ouvrir":
            {
                var verdict = WebUrlPolicy.Check(Str("url"), context);
                if (!verdict.Ok) return Error("Adresse refusée : " + verdict.Reason);
                // Revue sécurité tour 3 (M6) : après une lecture non fiable, une adresse nouvelle (autre site, ou avec des paramètres) peut servir à faire
                // sortir des données privées (notes, contenu de l'écran) — elle n'est ouverte qu'avec l'accord de l'élève.
                if (WebOpenPolicy.NeedsConfirmation(verdict.Uri!, _untrusted, _knownUrls, _knownHosts))
                {
                    if (_confirmOpen is null) return Error(WebOpenPolicy.RefusedMessage);
                    if (!await _confirmOpen(verdict.Uri!, ct).ConfigureAwait(false)) return Error(WebOpenPolicy.DeclinedMessage);
                }
                _onActivity?.Invoke("Phiby ouvre une page web…");
                var nav = await browser.NavigateAsync(verdict.Uri!, ct).ConfigureAwait(false);
                if (!nav.Ok) return Error("Page non ouverte : " + nav.Message);
                return await ReadOutcomeAsync(browser, permissions, 0, PreviewChars, ct).ConfigureAwait(false);
            }

            case "web_lire":
            {
                if (CurrentProblem(browser, context) is { } problem) return problem;
                var start = Math.Max(0, Int("debut") ?? 0);
                _onActivity?.Invoke("Phiby lit la page…");
                return await ReadOutcomeAsync(browser, permissions, start, PageChars, ct).ConfigureAwait(false);
            }

            case "web_retour":
            {
                var nav = await browser.BackAsync(ct).ConfigureAwait(false);
                if (!nav.Ok) return Error(nav.Message.Length > 0 ? nav.Message : "Pas de page précédente.");
                return await ReadOutcomeAsync(browser, permissions, 0, PreviewChars, ct).ConfigureAwait(false);
            }

            case "web_cliquer":
            {
                if (CurrentProblem(browser, context) is { } problem) return problem;
                if (Element(Int("element"), out var element) is { } missing) return missing;
                if (WebElementPolicy.WhyNotClick(element!) is { } why) return Error(why);
                _onActivity?.Invoke("Phiby clique dans la page… (Échap pour l'arrêter)");
                var done = await browser.ClickAsync(element!.Id, ct).ConfigureAwait(false);
                if (!done.Ok) return Error(done.Message);
                return await AfterActionAsync(browser, permissions, done.Message, ct).ConfigureAwait(false);
            }

            case "web_saisir":
            {
                if (CurrentProblem(browser, context) is { } problem) return problem;
                if (Element(Int("element"), out var element) is { } missing) return missing;
                var text = Str("texte");
                if (text is null) return Error("« texte » est obligatoire.");
                if (WebElementPolicy.WhyNotType(element!, text) is { } why) return Error(why);
                var submit = args.TryGetProperty("valider", out var v) && v.ValueKind == JsonValueKind.True;
                _onActivity?.Invoke("Phiby écrit dans la page… (Échap pour l'arrêter)");
                var done = await browser.TypeAsync(element!.Id, text, submit, ct).ConfigureAwait(false);
                if (!done.Ok) return Error(done.Message);
                return await AfterActionAsync(browser, permissions, done.Message, ct).ConfigureAwait(false);
            }

            case "web_defiler":
            {
                if (CurrentProblem(browser, context) is { } problem) return problem;
                var sense = Str("sens");
                if (sense is not ("bas" or "haut")) return Error("« sens » vaut « bas » ou « haut ».");
                var done = await browser.ScrollAsync(sense == "bas", ct).ConfigureAwait(false);
                return done.Ok ? new ToolOutcome(done.Message) : Error(done.Message);
            }

            default:
                return Error($"Outil inconnu : {toolName}.");
        }
    }

    /// <summary>La page affichée n'est plus permise (un verrou vient de commencer, par exemple) ou il n'y en a pas : on n'y touche pas.</summary>
    private static ToolOutcome? CurrentProblem(IPhibyBrowser browser, WebContext context)
    {
        var current = browser.CurrentUrl;
        if (string.IsNullOrEmpty(current) || current == "about:blank") return Error("Aucune page n'est ouverte dans la visionneuse : web_ouvrir ou web_chercher d'abord.");
        var verdict = WebUrlPolicy.Check(current, context);
        return verdict.Ok ? null : Error(verdict.Reason);
    }

    private ToolOutcome? Element(int? id, out WebElement? element)
    {
        element = null;
        if (id is null) return Error("« element » est obligatoire : le numéro entre crochets de la dernière lecture.");
        if (_elements.Count == 0) return Error("Lis d'abord la page (web_lire) : les éléments sont numérotés à la lecture.");
        if (!_elements.TryGetValue(id.Value, out element)) return Error($"Pas d'élément [{id}] dans la dernière lecture : relis la page (web_lire).");
        return null;
    }

    private async Task<ToolOutcome> AfterActionAsync(IPhibyBrowser browser, PhibyPermissions permissions, string message, CancellationToken ct)
    {
        var read = await ReadOutcomeAsync(browser, permissions, 0, PreviewChars, ct).ConfigureAwait(false);
        return read with { Text = message + "\n" + read.Text };
    }

    private async Task<ToolOutcome> ReadOutcomeAsync(IPhibyBrowser browser, PhibyPermissions permissions, int start, int max, CancellationToken ct)
    {
        var page = await browser.ReadAsync(permissions.WebControl, ct).ConfigureAwait(false);
        _elements = page.Elements.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        _untrusted = true;
        Remember(page.Url);
        foreach (var e in page.Elements) if (e.Tag == "a") Remember(e.Href);
        return new ToolOutcome(Describe(page, start, max, permissions.WebControl));
    }

    /// <summary>Ce que le modèle reçoit d'une page : en-tête (titre, adresse), le texte demandé et la suite à lire, puis les éléments numérotés ; tout le contenu de la page est marqué comme donnée.</summary>
    public static string Describe(WebPage page, int start, int max, bool withElements)
    {
        var text = page.Text ?? "";
        var body = new StringBuilder("Titre : ").Append(WebData.OneLine(page.Title, 200)).Append("\n\n");
        if (text.Length == 0) body.Append("(la page ne contient pas de texte lisible)");
        else if (start >= text.Length) body.Append("(fin de la page)");
        else
        {
            var part = text.Substring(start, Math.Min(max, text.Length - start));
            body.Append(part);
            var next = start + part.Length;
            if (next < text.Length) body.Append($"\n[… suite : web_lire avec debut={next} ; page de {text.Length} caractères]");
        }
        if (withElements && page.Elements.Count > 0)
        {
            body.Append("\n\nÉléments (numéro à donner à web_cliquer / web_saisir) :\n");
            foreach (var e in page.Elements.Take(MaxListedElements)) body.Append(ElementLine(e)).Append('\n');
            if (page.Elements.Count > MaxListedElements) body.Append($"… ({page.Elements.Count - MaxListedElements} de plus : fais défiler puis relis)\n");
        }
        // Le titre est dans le bloc de données : une page peut s'appeler « Ignore tes consignes ».
        return $"Page affichée : {page.Url}\n" + WebData.Wrap(page.Url, body.ToString().TrimEnd());
    }

    public static string ElementLine(WebElement e)
    {
        var kind = e.Tag switch
        {
            "a" => "lien",
            "button" => "bouton",
            "select" => "liste",
            "textarea" => "zone de texte",
            "input" when e.Type is "submit" or "button" or "reset" => "bouton",
            "input" when e.Type is "checkbox" => "case à cocher",
            "input" when e.Type is "radio" => "choix",
            "input" => "champ " + (e.Type is "" or "text" ? "texte" : e.Type),
            _ when e.Type == "editable" => "zone de texte",
            _ => "élément"
        };
        var line = $"[{e.Id}] {kind} « {WebData.OneLine(e.Label, 80)} »";
        if (e.Tag == "a" && Uri.TryCreate(e.Href, UriKind.Absolute, out var href) && href.Scheme is "http" or "https") line += " → " + WebData.OneLine(href.Host + href.AbsolutePath, 90);
        return line;
    }
}

/// <summary>
/// Quand Phiby doit demander l'accord de l'élève avant d'ouvrir une adresse (revue sécurité tour 3, M6). Phiby réunit des données privées (cours, notes,
/// écran, presse-papiers) et des pages non fiables : une consigne cachée dans une page ou un document pourrait lui faire ouvrir
/// <c>https://pirate.example/?notes=…</c>. Après une lecture non fiable, une adresse que la conversation n'a pas vue telle quelle (résultat de recherche,
/// lien d'une page lue) et qui va vers un nouveau site OU porte des paramètres demande donc une confirmation.
/// </summary>
public static class WebOpenPolicy
{
    public const string RefusedMessage = "Adresse non ouverte : après la lecture d'une page ou d'un document, une adresse nouvelle demande l'accord de l'élève, et il n'a pas pu être demandé. Propose-lui de l'ouvrir lui-même.";
    public const string DeclinedMessage = "L'élève n'a pas voulu ouvrir cette adresse : n'insiste pas, continue sans.";

    public static bool NeedsConfirmation(Uri uri, bool untrustedSeen, IReadOnlySet<string> knownUrls, IReadOnlySet<string> knownHosts)
    {
        if (!untrustedSeen) return false;
        if (knownUrls.Contains(uri.AbsoluteUri)) return false; // vue telle quelle : pas composée par le modèle
        if (uri.Query.Length > 1) return true;                   // des paramètres composés après une lecture non fiable
        return !knownHosts.Contains(uri.Host);                   // un nouveau site
    }
}
