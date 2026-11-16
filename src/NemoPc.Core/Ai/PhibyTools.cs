using System.Text;
using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>Ce que l'application sait faire sur la machine pour Phiby (Windows : capture, presse-papiers, fenêtre). Abstrait pour les tests.</summary>
public interface IPhibyEnvironment
{
    /// <summary>Capture de l'écran (PNG réduit), ou null si impossible.</summary>
    Task<ImagePart?> CaptureScreenAsync(CancellationToken ct);
    string? ActiveWindowTitle();
    string? ClipboardText();
    /// <summary>Le fichier ouvert dans l'application de la fenêtre active (Word, Excel, PowerPoint, un lecteur de PDF), ou null s'il n'y en a pas de reconnaissable.</summary>
    OpenDocument? OpenDocument();
    /// <summary>Où est la dernière capture sur le bureau (pour convertir les coordonnées lues sur l'image), ou null si rien n'a été capturé.</summary>
    CaptureGeometry? LastCapture => null;
}

/// <summary>Une modification de fichier proposée par Phiby, montrée à l'élève dans la conversation (« Autoriser » ou « Refuser »).</summary>
public sealed record FileEditRequest(string Path, string Kind, string Preview);

/// <summary>Un test proposé par Phiby (outil « proposer_test ») : les thèmes et les réglages qu'il suggère ; l'élève vérifie puis lance.</summary>
public sealed record TestOffer(string Topic, int? Questions, int? Minutes, string? Form, string? Level);

/// <summary>Demande l'accord de l'élève, dans la conversation, AVANT toute écriture. Sans accord (ou sans réponse), rien n'est écrit.</summary>
public interface IPhibyApprover
{
    Task<bool> ApproveAsync(FileEditRequest request, CancellationToken ct);
}

/// <summary>
/// Les outils LOCAUX de Phiby : écran, fenêtre active, presse-papiers, un dossier de cours, le fichier ouvert — en LECTURE ; et, seulement avec les autorisations
/// « Contrôler mon PC » (souris et clavier) et « Modifier mes fichiers » (chaque modification demande l'accord de l'élève dans la conversation), des actions. Chaque outil
/// vérifie l'autorisation AU MOMENT de l'appel (<paramref name="permissions"/> est relue à chaque fois : l'élève peut les changer en cours de conversation) ; refusé, il
/// explique au modèle comment demander à l'élève de l'activer. Garde-fous : fenêtres sensibles refusées, panneau de Phiby jamais visé, raccourcis dangereux interdits,
/// écriture limitée aux dossiers autorisés et aux fichiers texte, sauvegarde avant chaque modification.
/// </summary>
public sealed class PhibyTools : IToolSource
{
    public const int MaxFileBytes = 2 * 1024 * 1024;
    /// <summary>Un PDF est envoyé tel quel au modèle (qui le lit lui-même) : plus gros qu'un fichier texte, mais borné.</summary>
    public const int MaxPdfBytes = 8 * 1024 * 1024;
    public const int PageChars = 30_000;
    public const int MaxListed = 200;
    public const int MaxSearchResults = 30;
    private const int MaxFilesScanned = 3000;

    public static readonly string[] DefaultSensitiveTitles =
        ["keepass", "bitwarden", "1password", "lastpass", "dashlane", "mot de passe", "password", "paiement", "carte bancaire"];

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".xhtml", ".tex", ".rtf", ".py", ".js", ".ts", ".cs", ".java", ".c", ".cpp", ".h",
        ".css", ".sql", ".yml", ".yaml", ".ini", ".log", ".r", ".m", ".ipynb"
    };

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp"
    };

    private readonly Func<PhibyPermissions> _permissions;
    private readonly Func<string> _folder;
    private readonly Func<string> _extraFolder;
    private readonly IPhibyEnvironment _env;
    private readonly Func<IReadOnlyList<string>> _sensitiveTitles;
    private readonly Action<string>? _onSensitive;
    private readonly IPhibyControl? _control;
    private readonly Func<int, int, bool>? _isOwnWindow;
    private readonly IPhibyApprover? _approver;
    private readonly Func<string>? _backupFolder;
    private readonly Action<bool>? _onSuggestions;
    private readonly Action<TestOffer>? _onTestOffer;

    public PhibyTools(Func<PhibyPermissions> permissions, Func<string> coursesFolder, IPhibyEnvironment env,
        Func<IReadOnlyList<string>>? sensitiveTitles = null, Action<string>? onActivity = null, Func<string>? extraFolder = null,
        IPhibyControl? control = null, Func<int, int, bool>? isOwnWindow = null, IPhibyApprover? approver = null, Func<string>? backupFolder = null,
        Action<bool>? onSuggestions = null, Action<TestOffer>? onTestOffer = null)
    {
        _permissions = permissions;
        _folder = coursesFolder;
        _control = control;
        _isOwnWindow = isOwnWindow;
        _approver = approver;
        _backupFolder = backupFolder;
        _onSuggestions = onSuggestions;
        _onTestOffer = onTestOffer;
        _extraFolder = extraFolder ?? (() => "");
        _env = env;
        _sensitiveTitles = sensitiveTitles ?? (() => DefaultSensitiveTitles);
        _onSensitive = onActivity;
    }

    private const string NoArgs = """{"type":"object","properties":{}}""";

    public IReadOnlyList<LlmTool> Tools { get; } =
    [
        new("suggestions", "Affiche ou masque les trois boutons de suite (« Un indice », « Étape par étape », « Donne-moi la solution ») sous tes réponses. Masque-les dès ton premier message si la conversation n'est pas un exercice (culture, discussion, conseil) ; réaffiche-les quand l'élève travaille un exercice. Tu peux changer à tout moment. Aucune autorisation nécessaire.",
            """{"type":"object","properties":{"afficher":{"type":"boolean","description":"true = afficher les boutons, false = les masquer"}},"required":["afficher"]}"""),
        new("proposer_test", "Ouvre chez l'élève l'écran de réglage d'un TEST dans le panneau (questions en haut, conversation en bas), déjà rempli avec les thèmes demandés ; l'élève n'a plus qu'à cliquer sur « Lancer le test », et le panneau fabrique puis corrige le test lui-même. " +
            "Appelle-le dès que l'élève veut un test, un contrôle, un quiz ou s'entraîner sur plusieurs thèmes. N'écris JAMAIS le test dans la conversation. Aucune autorisation nécessaire.",
            """{"type":"object","properties":{"themes":{"type":"string","description":"Tout ce que le test doit couvrir, ex. « diagrammes SysML, chaînes d'énergie et d'information, pont diviseur de tension »"},"matiere":{"type":"string","description":"La matière, ex. SI"},"questions":{"type":"integer","description":"Nombre de questions (3 à 30)"},"minutes":{"type":"integer","description":"Durée en minutes (0 = sans minuteur, 60 au plus)"},"forme":{"type":"string","enum":["qcm","libre","mixte"]},"niveau":{"type":"string","enum":["facile","controle","difficile"]}},"required":["themes"]}"""),
        new("capture_ecran", "Capture l'écran de l'élève (ce qu'il regarde en ce moment : exercice, cours, code, page web). Nécessite l'autorisation « Écran ».", NoArgs),
        new("fenetre_active", "Donne le titre de la fenêtre que l'élève utilise en ce moment. Nécessite l'autorisation « Écran ».", NoArgs),
        new("presse_papiers", "Lit le texte que l'élève a copié (énoncé, extrait de cours…). Nécessite l'autorisation « Presse-papiers ».", NoArgs),
        new("lister_dossier", "Liste le contenu d'un dossier de cours de l'élève (sous le dossier autorisé). Sans chemin : la racine. Nécessite l'autorisation « Dossier ».",
            """{"type":"object","properties":{"chemin":{"type":"string","description":"Chemin relatif au dossier de cours, ex. maths/chapitre-3"},"source":{"type":"string","enum":["cours","supplementaire"],"description":"Quel dossier : « cours » (défaut) ou le dossier supplémentaire que l'élève a ajouté à cette conversation"}}}"""),
        new("chercher_dans_dossier", "Cherche un mot dans les NOMS de fichiers puis dans le CONTENU des fichiers texte du dossier de cours (les cours sont parfois mal rangés). Nécessite l'autorisation « Dossier ».",
            """{"type":"object","properties":{"requete":{"type":"string","description":"Mot ou expression à chercher"},"source":{"type":"string","enum":["cours","supplementaire"],"description":"Quel dossier : « cours » (défaut) ou le dossier supplémentaire"}},"required":["requete"]}"""),
        new("lire_fichier", "Lit un fichier du dossier de cours : texte, Word, PowerPoint, Excel, LibreOffice (.odt, .ods, .odp), livre .epub, page web (.html, .mhtml), .rtf, carnet .ipynb (par pages de 30 000 caractères, paramètre « debut »), image ou PDF (même scanné). Nécessite l'autorisation « Dossier ».",
            """{"type":"object","properties":{"chemin":{"type":"string","description":"Chemin relatif au dossier de cours"},"debut":{"type":"integer","description":"Position du premier caractère à lire (pagination)"},"source":{"type":"string","enum":["cours","supplementaire"],"description":"Quel dossier : « cours » (défaut) ou le dossier supplémentaire"},"brut":{"type":"boolean","description":"html, rtf, ipynb : true = la source telle quelle (avant de la modifier), au lieu du texte lisible"}},"required":["chemin"]}"""),
        new("lire_fichier_ouvert", "Lit le fichier que l'élève a ouvert en ce moment dans Word, Excel, PowerPoint ou un lecteur de PDF (devoir, cours, copie). Nécessite l'autorisation « Fichier ouvert ».",
            """{"type":"object","properties":{"debut":{"type":"integer","description":"Position du premier caractère à lire (pagination)"}}}"""),
        new("controle_pc", "Contrôle la souris et le clavier de l'élève pour agir à sa place (cliquer, taper, raccourcis) : UNE liste d'actions exécutées à la suite, puis une capture du résultat. " +
            "Toujours capture_ecran d'abord : les coordonnées x et y sont celles de CETTE image. Maximum 20 actions. Nécessite les autorisations « Contrôler mon PC » et « Mon écran ». " +
            "Jamais de mot de passe ; jamais envoyer, supprimer, acheter ou fermer sans enregistrer sans que l'élève l'ait demandé clairement.",
            """{"type":"object","properties":{"actions":{"type":"array","maxItems":20,"items":{"type":"object","properties":{"type":{"type":"string","enum":["move","click","double_click","right_click","drag","scroll","type","key","wait"]},"x":{"type":"integer"},"y":{"type":"integer"},"to_x":{"type":"integer","description":"drag : point d'arrivée"},"to_y":{"type":"integer"},"text":{"type":"string","description":"type : le texte à taper (500 caractères au plus)"},"keys":{"type":"string","description":"key : un raccourci, ex. ctrl+c, enter, alt+tab (jamais la touche Windows ni Alt+F4)"},"amount":{"type":"integer","description":"scroll : crans de molette, négatif pour descendre"},"ms":{"type":"integer","description":"wait : millisecondes (3000 au plus)"}},"required":["type"]}}},"required":["actions"]}"""),
        new("modifier_fichier", "Modifie ou crée un fichier TEXTE dans le dossier de cours (ou le dossier supplémentaire). L'élève voit la modification dans la conversation et doit l'AUTORISER à chaque fois ; une sauvegarde est gardée. " +
            "Pour changer un passage : « remplacer » (le texte exact, présent UNE seule fois) et « par ». Pour créer ou réécrire un fichier : « contenu ». Nécessite l'autorisation « Modifier mes fichiers ».",
            """{"type":"object","properties":{"chemin":{"type":"string","description":"Chemin relatif au dossier"},"source":{"type":"string","enum":["cours","supplementaire"]},"remplacer":{"type":"string","description":"Le passage exact à remplacer (une seule occurrence)"},"par":{"type":"string","description":"Le nouveau texte"},"contenu":{"type":"string","description":"Tout le contenu (création ou réécriture complète)"}},"required":["chemin"]}""")
    ];

    public bool Owns(string toolName) => Tools.Any(t => t.Name == toolName);

    private static ToolOutcome Refused(string what, string box) =>
        new($"L'élève n'a pas autorisé {what}. Dis-lui de cocher « {box} » dans le menu « + » du panneau Phiby si tu en as besoin, puis continue sans.", IsError: true);

    public async Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        var permissions = _permissions();
        using var args = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        string? Arg(string name) => args.RootElement.ValueKind == JsonValueKind.Object && args.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        switch (toolName)
        {
            case "suggestions":
                if (!args.RootElement.TryGetProperty("afficher", out var show) || show.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return new ToolOutcome("« afficher » doit valoir true ou false.", IsError: true);
                _onSuggestions?.Invoke(show.GetBoolean());
                return new ToolOutcome(show.GetBoolean() ? "Boutons de suite affichés." : "Boutons de suite masqués.");

            case "proposer_test":
            {
                var themes = Arg("themes")?.Trim();
                if (string.IsNullOrEmpty(themes)) return new ToolOutcome("« themes » est obligatoire : ce que le test doit couvrir.", IsError: true);
                int? Int(string name) => args.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
                var subject = Arg("matiere")?.Trim();
                var topic = string.IsNullOrEmpty(subject) ? themes : subject + " : " + themes;
                _onTestOffer?.Invoke(new TestOffer(topic, Int("questions"), Int("minutes"), Arg("forme"), Arg("niveau")));
                return new ToolOutcome("L'écran de réglage du test est ouvert chez l'élève, rempli avec ces thèmes. Dis-lui en une phrase de vérifier le réglage puis de cliquer sur « Lancer le test ». N'écris pas le test toi-même.");
            }

            case "capture_ecran":
                if (!permissions.Screen) return Refused("l'accès à son écran", "Écran");
                if (SensitiveWindow() is { } sensitive)
                    return new ToolOutcome($"La fenêtre active (« {sensitive} ») semble sensible : pas de capture. Demande à l'élève de te copier ou décrire ce dont tu as besoin.", IsError: true);
                _onSensitive?.Invoke("Phiby regarde ton écran…");
                var image = await _env.CaptureScreenAsync(ct).ConfigureAwait(false);
                return image is null ? new ToolOutcome("La capture d'écran a échoué.", IsError: true) : new ToolOutcome("Capture de l'écran de l'élève jointe.", Image: image);

            case "fenetre_active":
                if (!permissions.Screen) return Refused("l'accès à son écran", "Écran");
                return new ToolOutcome(_env.ActiveWindowTitle() is { Length: > 0 } title ? title : "(aucune fenêtre trouvée)");

            case "presse_papiers":
                if (!permissions.Clipboard) return Refused("l'accès à son presse-papiers", "Presse-papiers");
                var clip = _env.ClipboardText();
                return string.IsNullOrEmpty(clip) ? new ToolOutcome("Le presse-papiers ne contient pas de texte.") : new ToolOutcome(Cut(clip, PageChars));

            case "lister_dossier":
                if (!permissions.Folder) return Refused("l'accès à son dossier de cours", "Dossier");
                return List(RootFor(Arg("source")), Arg("chemin"));

            case "chercher_dans_dossier":
                if (!permissions.Folder) return Refused("l'accès à son dossier de cours", "Dossier");
                return Search(RootFor(Arg("source")), Arg("requete"), ct);

            case "lire_fichier":
                if (!permissions.Folder) return Refused("l'accès à son dossier de cours", "Dossier");
                var start = args.RootElement.TryGetProperty("debut", out var d) && d.ValueKind == JsonValueKind.Number ? Math.Max(0, d.GetInt32()) : 0;
                var raw = args.RootElement.TryGetProperty("brut", out var b) && b.ValueKind == JsonValueKind.True;
                return Read(RootFor(Arg("source")), Arg("chemin"), start, raw);

            case "controle_pc":
            {
                if (!permissions.Control) return Refused("de contrôler son PC (souris et clavier)", "Contrôler mon PC");
                if (!permissions.Screen) return new ToolOutcome("Le contrôle du PC demande aussi de voir l'écran : dis à l'élève de cocher « Mon écran » dans le menu « + ».", IsError: true);
                if (_control is null) return new ToolOutcome("Le contrôle du PC n'est pas disponible ici.", IsError: true);
                if (SensitiveWindow() is { } sensitiveWindow)
                    return new ToolOutcome($"La fenêtre active (« {sensitiveWindow} ») semble sensible : aucune action. Demande à l'élève de le faire lui-même.", IsError: true);
                var plan = ControlPlan.Parse(argumentsJson, out var planProblem);
                if (plan is null) return new ToolOutcome("Actions refusées : " + planProblem, IsError: true);
                if (_env.LastCapture is not { } geometry) return new ToolOutcome("Fais d'abord capture_ecran : les coordonnées se lisent sur cette image.", IsError: true);
                var onScreen = ControlPlan.ToScreen(plan, geometry, out var pointProblem);
                if (onScreen is null) return new ToolOutcome("Actions refusées : " + pointProblem, IsError: true);
                if (_isOwnWindow is not null && onScreen.Any(a => a.Type is "move" or "click" or "double_click" or "right_click" or "scroll" or "drag" && (_isOwnWindow(a.X, a.Y) || (a.Type == "drag" && _isOwnWindow(a.ToX, a.ToY)))))
                    return new ToolOutcome("Un point visé tombe sur le panneau de Phiby lui-même : vise l'autre côté de l'écran.", IsError: true);
                _onSensitive?.Invoke("Phiby contrôle ton PC… (touche Échap pour l'arrêter)");
                var done = await _control.RunAsync(onScreen, ct).ConfigureAwait(false);
                await Task.Delay(450, ct).ConfigureAwait(false);
                var after = await _env.CaptureScreenAsync(ct).ConfigureAwait(false);
                return new ToolOutcome(done.Message, !done.Ok, after);
            }

            case "modifier_fichier":
                if (!permissions.Edit) return Refused("de modifier ses fichiers", "Modifier mes fichiers");
                return await EditFileAsync(RootFor(Arg("source")), Arg("chemin"), Arg("remplacer"), Arg("par"), Arg("contenu"), ct).ConfigureAwait(false);

            case "lire_fichier_ouvert":
                if (!permissions.OpenFile) return Refused("l'accès au fichier qu'il a ouvert", "Fichier ouvert");
                if (_env.OpenDocument() is not { } open)
                    return new ToolOutcome("Aucun fichier reconnaissable n'est ouvert dans la fenêtre active (Word, Excel, PowerPoint ou PDF enregistré). Demande à l'élève de l'enregistrer, ou de copier le passage utile.", IsError: true);
                var from = args.RootElement.TryGetProperty("debut", out var df) && df.ValueKind == JsonValueKind.Number ? Math.Max(0, df.GetInt32()) : 0;
                return ReadFile(open.Path, from, $"Fichier ouvert dans {open.App} : « {open.Name} »\n\n");

            default:
                return new ToolOutcome($"Outil inconnu : {toolName}.", IsError: true);
        }
    }

    private string? SensitiveWindow()
    {
        var title = _env.ActiveWindowTitle();
        if (string.IsNullOrWhiteSpace(title)) return null;
        return _sensitiveTitles().Any(k => !string.IsNullOrWhiteSpace(k) && title.Contains(k, StringComparison.OrdinalIgnoreCase)) ? title : null;
    }

    public const int MaxEditedFileBytes = 512 * 1024;
    public const int MaxNewContentChars = 200_000;

    /// <summary>Jamais écrits, même dans le dossier autorisé : des programmes et des scripts qui s'exécuteraient ensuite sans que l'élève s'en rende compte.</summary>
    private static readonly HashSet<string> NeverWritten = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".com", ".ps1", ".psm1", ".vbs", ".vbe", ".wsf", ".msi", ".lnk", ".scr", ".sys", ".reg", ".jar", ".hta", ".cpl", ".url", ".sh"
    };

    /// <summary>
    /// Modifie (ou crée) un fichier TEXTE sous le dossier autorisé, après l'accord de l'élève dans la conversation. Un fichier texte seulement (jamais un programme ni un script),
    /// 512 Ko au plus, un passage à remplacer qui n'existe qu'UNE fois, une sauvegarde de l'ancienne version, une écriture atomique. Sans demandeur d'accord : rien n'est écrit.
    /// </summary>
    private async Task<ToolOutcome> EditFileAsync(string root, string? relative, string? find, string? replacement, string? content, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root)) return NoFolder();
        if (_approver is null) return new ToolOutcome("La modification de fichiers n'est pas disponible ici (aucun moyen de demander l'accord de l'élève).", IsError: true);
        if (string.IsNullOrWhiteSpace(relative)) return new ToolOutcome("« chemin » est requis.", IsError: true);
        if (SafePath.Resolve(root, relative) is not { } path) return new ToolOutcome("Chemin hors du dossier autorisé : refusé.", IsError: true);
        var extension = Path.GetExtension(path);
        if (NeverWritten.Contains(extension)) return new ToolOutcome($"Un fichier « {extension} » est un programme ou un script : jamais écrit par Phiby.", IsError: true);
        if (!TextExtensions.Contains(extension)) return new ToolOutcome($"Seuls les fichiers texte se modifient (« {extension} » ne l'est pas : Word, PDF, images ne sont pas modifiables).", IsError: true);
        if (File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly)) != 0)
            return new ToolOutcome("Ce fichier est caché, système ou en lecture seule : refusé.", IsError: true);

        var exists = File.Exists(path);
        string before = "", after;
        string kind;
        if (find is not null)
        {
            if (!exists) return new ToolOutcome("Ce fichier n'existe pas : donne « contenu » pour le créer.", IsError: true);
            if (find.Length == 0) return new ToolOutcome("« remplacer » ne peut pas être vide.", IsError: true);
            if (new FileInfo(path).Length > MaxEditedFileBytes) return new ToolOutcome($"Fichier trop gros pour être modifié (limite {MaxEditedFileBytes / 1024} Ko).", IsError: true);
            before = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var first = before.IndexOf(find, StringComparison.Ordinal);
            if (first < 0) return new ToolOutcome("Le passage à remplacer n'a pas été trouvé tel quel (relis le fichier d'abord).", IsError: true);
            if (before.IndexOf(find, first + find.Length, StringComparison.Ordinal) >= 0) return new ToolOutcome("Le passage à remplacer existe plusieurs fois : donne-en un plus long, pour qu'il soit unique.", IsError: true);
            after = before[..first] + (replacement ?? "") + before[(first + find.Length)..];
            kind = "Remplacer un passage";
        }
        else if (content is not null)
        {
            if (exists && new FileInfo(path).Length > MaxEditedFileBytes) return new ToolOutcome($"Fichier trop gros pour être réécrit (limite {MaxEditedFileBytes / 1024} Ko).", IsError: true);
            if (exists) before = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            after = content;
            kind = exists ? "Réécrire tout le fichier" : "Créer le fichier";
        }
        else return new ToolOutcome("Donne « remplacer » et « par » (changer un passage) ou « contenu » (créer ou réécrire).", IsError: true);
        if (after.Length > MaxNewContentChars) return new ToolOutcome($"Contenu trop long (limite {MaxNewContentChars} caractères).", IsError: true);
        if (before == after) return new ToolOutcome("Rien à changer : le fichier a déjà ce contenu.");

        var shown = SafePath.Relative(root, path);
        var approved = await _approver.ApproveAsync(new FileEditRequest(shown, kind, EditPreview(find ?? before, find is null ? after : replacement ?? "", find is null)), ct).ConfigureAwait(false);
        if (!approved) return new ToolOutcome("L'élève a refusé cette modification : ne la refais pas, propose autre chose ou demande-lui ce qu'il veut.", IsError: true);

        try
        {
            if (exists && _backupFolder?.Invoke() is { Length: > 0 } backups)
            {
                Directory.CreateDirectory(backups);
                File.Copy(path, Path.Combine(backups, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileName(path)}"), overwrite: true);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".phiby.tmp";
            await File.WriteAllTextAsync(temp, after, new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ToolOutcome("Écriture impossible : " + ex.Message, IsError: true);
        }
        return new ToolOutcome($"« {shown} » modifié ({kind.ToLowerInvariant()}).{(exists ? " L'ancienne version est sauvegardée." : "")}");
    }

    /// <summary>Ce que l'élève lit avant d'autoriser : l'ancien passage puis le nouveau (ou le début du nouveau contenu), coupés pour tenir dans la conversation.</summary>
    internal static string EditPreview(string old, string @new, bool wholeFile)
    {
        static string Clip(string text) => text.Length <= 900 ? text : text[..900] + "\n[… coupé]";
        return wholeFile ? "Nouveau contenu :\n" + Clip(@new) : "Avant :\n" + Clip(old) + "\n\nAprès :\n" + Clip(@new);
    }

    private ToolOutcome NoFolder() => new("Aucun dossier de cours n'est choisi (Phiby → réglages → Dossier de cours).", IsError: true);

    /// <summary>Le dossier visé par l'outil : celui des réglages, ou le dossier supplémentaire ajouté à la conversation (« supplementaire »).</summary>
    private string RootFor(string? source) => string.Equals(source, "supplementaire", StringComparison.OrdinalIgnoreCase) ? _extraFolder() : _folder();

    private ToolOutcome List(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(root)) return NoFolder();
        if (SafePath.Resolve(root, relative) is not { } path || !Directory.Exists(path))
            return new ToolOutcome("Dossier introuvable ou hors du dossier de cours autorisé.", IsError: true);
        var lines = new List<string>();
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path).OrderBy(e => !Directory.Exists(e)).ThenBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                if ((File.GetAttributes(entry) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                lines.Add(Directory.Exists(entry)
                    ? SafePath.Relative(root, entry) + "/"
                    : $"{SafePath.Relative(root, entry)}  ({new FileInfo(entry).Length / 1024 + 1} Ko)");
                if (lines.Count >= MaxListed) { lines.Add($"… (liste coupée à {MaxListed} entrées)"); break; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ToolOutcome("Impossible de lire ce dossier : " + ex.Message, IsError: true);
        }
        return new ToolOutcome(lines.Count == 0 ? "(dossier vide)" : string.Join('\n', lines));
    }

    private ToolOutcome Search(string root, string? query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root)) return NoFolder();
        if (string.IsNullOrWhiteSpace(query)) return new ToolOutcome("Donne un mot à chercher.", IsError: true);
        if (SafePath.Resolve(root, ".") is not { } top) return new ToolOutcome("Le dossier de cours est introuvable.", IsError: true);
        var byName = new List<string>();
        var byContent = new List<string>();
        var scanned = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(top, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint }))
            {
                ct.ThrowIfCancellationRequested();
                if (++scanned > MaxFilesScanned) break;
                var relative = SafePath.Relative(root, file);
                if (relative.Contains(query, StringComparison.OrdinalIgnoreCase)) { if (byName.Count < MaxSearchResults) byName.Add(relative); continue; }
                if (byContent.Count >= MaxSearchResults || !TextExtensions.Contains(Path.GetExtension(file)) || new FileInfo(file).Length > 1_000_000) continue;
                var text = File.ReadAllText(file);
                var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                var from = Math.Max(0, at - 60);
                byContent.Add($"{relative} : …{text.Substring(from, Math.Min(text.Length - from, 160)).ReplaceLineEndings(" ")}…");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ToolOutcome("Recherche interrompue : " + ex.Message, IsError: true);
        }
        if (byName.Count == 0 && byContent.Count == 0) return new ToolOutcome($"Rien trouvé pour « {query} » ({scanned} fichiers regardés).");
        var result = new StringBuilder();
        if (byName.Count > 0) result.AppendLine("Dans les noms de fichiers :").AppendLine(string.Join('\n', byName));
        if (byContent.Count > 0) result.AppendLine("Dans le contenu :").AppendLine(string.Join('\n', byContent));
        return new ToolOutcome(result.ToString().TrimEnd());
    }

    private ToolOutcome Read(string root, string? relative, int start, bool raw = false)
    {
        if (string.IsNullOrWhiteSpace(root)) return NoFolder();
        if (SafePath.Resolve(root, relative) is not { } path || !File.Exists(path))
            return new ToolOutcome("Fichier introuvable ou hors du dossier de cours autorisé.", IsError: true);
        return ReadFile(path, start, "", raw);
    }

    /// <summary>Lit un fichier DÉJÀ autorisé (dans le dossier de cours, ou le fichier ouvert) : PDF et images joints, Office et texte par pages.</summary>
    private ToolOutcome ReadFile(string path, int start, string header, bool raw = false)
    {
        if (!File.Exists(path)) return new ToolOutcome("Fichier introuvable.", IsError: true);
        var info = new FileInfo(path);
        if (info.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (info.Length > MaxPdfBytes) return new ToolOutcome($"PDF trop gros ({info.Length / 1024 / 1024} Mo, limite {MaxPdfBytes / 1024 / 1024} Mo).", IsError: true);
            try { return new ToolOutcome($"PDF « {info.Name} » joint.", Image: new ImagePart("application/pdf", Convert.ToBase64String(File.ReadAllBytes(path)))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new ToolOutcome("Lecture impossible : " + ex.Message, IsError: true); }
        }
        var rich = DocumentText.Handles(path) && !(raw && DocumentText.AlsoPlainText.Contains(info.Extension, StringComparer.OrdinalIgnoreCase));
        if (OfficeText.IsOffice(path) || rich)
        {
            if (info.Length > 25 * 1024 * 1024) return new ToolOutcome($"Fichier trop gros ({info.Length / 1024 / 1024} Mo).", IsError: true);
            var office = rich ? DocumentText.Extract(path) : OfficeText.Extract(path);
            if (office is null) return new ToolOutcome("Ce fichier n'est pas lisible (protégé, abîmé ou verrouillé). Demande à l'élève de copier le passage utile.", IsError: true);
            if (office.Length == 0) return new ToolOutcome(header + "(le fichier ne contient pas de texte)");
            if (start >= office.Length) return new ToolOutcome("(fin du fichier)");
            var part = office.Substring(start, Math.Min(PageChars, office.Length - start));
            var next = start + part.Length;
            return new ToolOutcome(header + (next < office.Length ? $"{part}\n\n[… suite : rappelle l'outil avec debut={next} ; fichier de {office.Length} caractères]" : part));
        }
        if (info.Length > MaxFileBytes) return new ToolOutcome($"Fichier trop gros ({info.Length / 1024} Ko, limite {MaxFileBytes / 1024} Ko).", IsError: true);
        var extension = info.Extension;
        try
        {
            if (ImageTypes.TryGetValue(extension, out var mime))
                return new ToolOutcome($"Image « {info.Name} » jointe.", Image: new ImagePart(mime, Convert.ToBase64String(File.ReadAllBytes(path))));
            if (DocumentText.LegacyOffice.Contains(extension, StringComparer.OrdinalIgnoreCase))
                return new ToolOutcome($"« {extension} » est un ancien format binaire, pas lisible ici. Demande à l'élève de l'enregistrer en .docx, .xlsx, .pptx ou PDF (Fichier → Enregistrer sous), ou de copier le passage utile.", IsError: true);
            if (!TextExtensions.Contains(extension))
                return new ToolOutcome($"Format « {extension} » pas pris en charge (texte, Office, LibreOffice, epub, html, rtf, PDF et images). Demande à l'élève de copier le passage utile : tu peux le lire avec le presse-papiers.", IsError: true);
            var text = File.ReadAllText(path);
            if (start >= text.Length) return new ToolOutcome("(fin du fichier)");
            var page = text.Substring(start, Math.Min(PageChars, text.Length - start));
            var end = start + page.Length;
            return new ToolOutcome(header + (end < text.Length ? $"{page}\n\n[… suite : rappelle l'outil avec debut={end} ; fichier de {text.Length} caractères]" : page));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ToolOutcome("Lecture impossible : " + ex.Message, IsError: true);
        }
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "\n[… coupé]";
}
