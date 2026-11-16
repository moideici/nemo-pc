using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NemoPc.Core.Ai;

/// <summary>Le fichier que l'élève a ouvert dans l'application de la fenêtre active (Word, PowerPoint, Excel, un lecteur de PDF…).</summary>
public sealed record OpenDocument(string Name, string Path, string App);

/// <summary>
/// Reconnaît, d'après le titre d'une fenêtre, QUEL fichier y est ouvert. Seules les applications de bureautique et de lecture sont reconnues : Phiby ne devine
/// jamais le fichier d'un navigateur, d'une messagerie ou d'un gestionnaire de mots de passe. Texte pur : testable sans Windows.
/// </summary>
public static class OpenDocumentTitle
{
    private static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["winword"] = "Word", ["excel"] = "Excel", ["powerpnt"] = "PowerPoint", ["acrord32"] = "Adobe Reader", ["acrobat"] = "Adobe Acrobat",
        ["sumatrapdf"] = "SumatraPDF", ["soffice"] = "LibreOffice", ["swriter"] = "LibreOffice Writer", ["notepad"] = "Bloc-notes"
    };

    private static readonly Regex Brackets = new(@"\s*[\[\(][^\]\)]*[\]\)]\s*$", RegexOptions.Compiled);

    /// <summary>Le nom de fichier lu dans le titre (« Devoir.docx - Word » donne « Devoir.docx »), ou null si le processus n'est pas reconnu ou le titre ne nomme aucun fichier.</summary>
    public static (string Name, string App)? Parse(string? title, string? processName)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(processName)) return null;
        var process = System.IO.Path.GetFileNameWithoutExtension(processName.Trim());
        if (!Apps.TryGetValue(process, out var app)) return null;
        // « Nom.docx - Mode de compatibilité - Word », « Nom.docx [Lecture seule] - Word », « Nom - Excel »
        var name = title.Split(" - ", StringSplitOptions.TrimEntries)[0];
        for (var previous = ""; previous != name;) { previous = name; name = Brackets.Replace(name, "").Trim(); }
        name = name.Trim('*', ' ');
        if (name.Length == 0 || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return null;
        // « Document1 », « Classeur1 », « Présentation1 » : jamais enregistrés, rien à lire sur le disque.
        if (Regex.IsMatch(name, @"^(Document|Classeur|Pr[ée]sentation|Book|Presentation|Sans titre|Untitled)\s?\d*$", RegexOptions.IgnoreCase)) return null;
        return (name, app);
    }

    /// <summary>
    /// Choisit, parmi les chemins récents, celui qui correspond au nom lu dans le titre : même nom (avec ou sans extension, Word cache souvent « .docx »).
    /// Plusieurs candidats : le premier de la liste, déjà triée du plus récent au plus ancien par l'appelant.
    /// </summary>
    public static string? Match(string name, IEnumerable<string> recentPaths)
    {
        var withExtension = System.IO.Path.HasExtension(name);
        foreach (var path in recentPaths)
        {
            var file = System.IO.Path.GetFileName(path);
            if (string.Equals(file, name, StringComparison.OrdinalIgnoreCase)) return path;
            if (!withExtension && string.Equals(System.IO.Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase)) return path;
        }
        return null;
    }
}

/// <summary>Le texte des fichiers Office (.docx, .pptx, .xlsx), sans aucun programme installé : ce sont des archives ZIP de XML. Lecture seule.</summary>
public static class OfficeText
{
    /// <summary>Les variantes à macros (.docm, .xlsm, .pptm) et le modèle Word (.dotx) ont le même XML : lu pareil, les macros ne sont jamais exécutées.</summary>
    public static readonly string[] Extensions = [".docx", ".pptx", ".xlsx", ".docm", ".dotx", ".pptm", ".xlsm"];

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static bool IsOffice(string path) => Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Le texte du fichier, ou null s'il n'est pas lisible (corrompu, protégé par mot de passe, verrouillé).</summary>
    public static string? Extract(string path)
    {
        try
        {
            // FileShare.ReadWrite : Word garde le fichier ouvert, on le lit quand même.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            return System.IO.Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".docx" or ".docm" or ".dotx" => Docx(zip),
                ".pptx" or ".pptm" => Pptx(zip),
                ".xlsx" or ".xlsm" => Xlsx(zip),
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    private static XDocument? Load(ZipArchive zip, string entry)
    {
        var e = zip.GetEntry(entry);
        if (e is null) return null;
        using var s = e.Open();
        return XDocument.Load(s);
    }

    private static string Docx(ZipArchive zip)
    {
        var doc = Load(zip, "word/document.xml");
        if (doc is null) return "";
        var text = new StringBuilder();
        foreach (var paragraph in doc.Descendants(W + "p"))
        {
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == W + "t") text.Append(node.Value);
                else if (node.Name == W + "tab") text.Append('\t');
                else if (node.Name == W + "br") text.Append('\n');
            }
            text.Append('\n');
        }
        return text.ToString().Trim();
    }

    private static string Pptx(ZipArchive zip)
    {
        var slides = zip.Entries
            .Select(e => (Entry: e, Match: Regex.Match(e.FullName, @"^ppt/slides/slide(\d+)\.xml$")))
            .Where(x => x.Match.Success)
            .OrderBy(x => int.Parse(x.Match.Groups[1].Value))
            .ToList();
        var text = new StringBuilder();
        foreach (var (entry, match) in slides)
        {
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            text.Append("— Diapositive ").Append(match.Groups[1].Value).Append(" —\n");
            foreach (var paragraph in doc.Descendants(A + "p"))
            {
                var line = string.Concat(paragraph.Descendants(A + "t").Select(t => t.Value));
                if (line.Length > 0) text.Append(line).Append('\n');
            }
            text.Append('\n');
        }
        return text.ToString().Trim();
    }

    private static string Xlsx(ZipArchive zip)
    {
        var shared = new List<string>();
        if (Load(zip, "xl/sharedStrings.xml") is { } strings)
            foreach (var si in strings.Descendants(S + "si")) shared.Add(string.Concat(si.Descendants(S + "t").Select(t => t.Value)));
        var sheets = zip.Entries
            .Select(e => (Entry: e, Match: Regex.Match(e.FullName, @"^xl/worksheets/sheet(\d+)\.xml$")))
            .Where(x => x.Match.Success)
            .OrderBy(x => int.Parse(x.Match.Groups[1].Value))
            .ToList();
        var text = new StringBuilder();
        foreach (var (entry, match) in sheets)
        {
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            text.Append("— Feuille ").Append(match.Groups[1].Value).Append(" —\n");
            foreach (var row in doc.Descendants(S + "row"))
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements(S + "c"))
                {
                    var raw = cell.Element(S + "v")?.Value ?? string.Concat(cell.Descendants(S + "t").Select(t => t.Value));
                    var isShared = (string?)cell.Attribute("t") == "s" && int.TryParse(raw, out var index) && index >= 0 && index < shared.Count;
                    cells.Add(isShared ? shared[int.Parse(raw)] : raw);
                }
                if (cells.Any(c => c.Length > 0)) text.Append(string.Join('\t', cells)).Append('\n');
            }
            text.Append('\n');
        }
        return text.ToString().Trim();
    }
}
