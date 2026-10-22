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
}

/// <summary>
/// Les outils LOCAUX de Phiby : écran, fenêtre active, presse-papiers, et UN dossier de cours. Chaque outil vérifie l'autorisation AU MOMENT de l'appel
/// (<paramref name="permissions"/> est relue à chaque fois : l'élève peut les changer en cours de conversation) ; refusé, il explique au modèle
/// comment demander à l'élève de l'activer. Lecture seule : aucun outil n'écrit, ne clique, ne tape ni ne lance rien.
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
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".tex", ".rtf", ".py", ".js", ".ts", ".cs", ".java", ".c", ".cpp", ".h",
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

    public PhibyTools(Func<PhibyPermissions> permissions, Func<string> coursesFolder, IPhibyEnvironment env,
        Func<IReadOnlyList<string>>? sensitiveTitles = null, Action<string>? onActivity = null, Func<string>? extraFolder = null)
    {
        _permissions = permissions;
        _folder = coursesFolder;
        _extraFolder = extraFolder ?? (() => "");
        _env = env;
        _sensitiveTitles = sensitiveTitles ?? (() => DefaultSensitiveTitles);
        _onSensitive = onActivity;
    }

    private const string NoArgs = """{"type":"object","properties":{}}""";

    public IReadOnlyList<LlmTool> Tools { get; } =
    [
        new("capture_ecran", "Capture l'écran de l'élève (ce qu'il regarde en ce moment : exercice, cours, code, page web). Nécessite l'autorisation « Écran ».", NoArgs),
        new("fenetre_active", "Donne le titre de la fenêtre que l'élève utilise en ce moment. Nécessite l'autorisation « Écran ».", NoArgs),
        new("presse_papiers", "Lit le texte que l'élève a copié (énoncé, extrait de cours…). Nécessite l'autorisation « Presse-papiers ».", NoArgs),
        new("lister_dossier", "Liste le contenu d'un dossier de cours de l'élève (sous le dossier autorisé). Sans chemin : la racine. Nécessite l'autorisation « Dossier ».",
            """{"type":"object","properties":{"chemin":{"type":"string","description":"Chemin relatif au dossier de cours, ex. maths/chapitre-3"},"source":{"type":"string","enum":["cours","supplementaire"],"description":"Quel dossier : « cours » (défaut) ou le dossier supplémentaire que l'élève a ajouté à cette conversation"}}}"""),
        new("chercher_dans_dossier", "Cherche un mot dans les NOMS de fichiers puis dans le CONTENU des fichiers texte du dossier de cours (les cours sont parfois mal rangés). Nécessite l'autorisation « Dossier ».",
            """{"type":"object","properties":{"requete":{"type":"string","description":"Mot ou expression à chercher"},"source":{"type":"string","enum":["cours","supplementaire"],"description":"Quel dossier : « cours » (défaut) ou le dossier supplémentaire"}},"required":["requete"]}"""),
        new("lire_fichier", "Lit un fichier du dossier de cours : texte, Word, PowerPoint, Excel (par pages de 30 000 caractères, paramètre « debut »), image ou PDF. Nécessite l'autorisation « Dossier ».",
            """{"type":"object","properties":{"chemin":{"type":"string","description":"Chemin relatif au dossier de cours"},"debut":{"type":"integer","description":"Position du premier caractère à lire (pagination)"},"source":{"type":"string","enum":["cours","supplementaire"],"description":"Quel dossier : « cours » (défaut) ou le dossier supplémentaire"}},"required":["chemin"]}"""),
        new("lire_fichier_ouvert", "Lit le fichier que l'élève a ouvert en ce moment dans Word, Excel, PowerPoint ou un lecteur de PDF (devoir, cours, copie). Nécessite l'autorisation « Fichier ouvert ».",
            """{"type":"object","properties":{"debut":{"type":"integer","description":"Position du premier caractère à lire (pagination)"}}}""")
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
                return Read(RootFor(Arg("source")), Arg("chemin"), start);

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

    private ToolOutcome Read(string root, string? relative, int start)
    {
        if (string.IsNullOrWhiteSpace(root)) return NoFolder();
        if (SafePath.Resolve(root, relative) is not { } path || !File.Exists(path))
            return new ToolOutcome("Fichier introuvable ou hors du dossier de cours autorisé.", IsError: true);
        return ReadFile(path, start, "");
    }

    /// <summary>Lit un fichier DÉJÀ autorisé (dans le dossier de cours, ou le fichier ouvert) : PDF et images joints, Office et texte par pages.</summary>
    private ToolOutcome ReadFile(string path, int start, string header)
    {
        if (!File.Exists(path)) return new ToolOutcome("Fichier introuvable.", IsError: true);
        var info = new FileInfo(path);
        if (info.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (info.Length > MaxPdfBytes) return new ToolOutcome($"PDF trop gros ({info.Length / 1024 / 1024} Mo, limite {MaxPdfBytes / 1024 / 1024} Mo).", IsError: true);
            try { return new ToolOutcome($"PDF « {info.Name} » joint.", Image: new ImagePart("application/pdf", Convert.ToBase64String(File.ReadAllBytes(path)))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new ToolOutcome("Lecture impossible : " + ex.Message, IsError: true); }
        }
        if (OfficeText.IsOffice(path))
        {
            if (info.Length > 25 * 1024 * 1024) return new ToolOutcome($"Fichier trop gros ({info.Length / 1024 / 1024} Mo).", IsError: true);
            var office = OfficeText.Extract(path);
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
            if (!TextExtensions.Contains(extension))
                return new ToolOutcome($"Format « {extension} » pas encore pris en charge (texte et images seulement). Demande à l'élève de copier le passage utile : tu peux le lire avec le presse-papiers.", IsError: true);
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
