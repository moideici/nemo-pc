using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NemoPc.Core.Ai;

/// <summary>
/// Le texte des formats « riches » que Phiby lit en plus d'Office : LibreOffice (.odt, .ods, .odp), livres (.epub), pages web (.html, .mhtml), .rtf, carnets
/// Jupyter (.ipynb). Aucune bibliothèque ni programme installé : des archives ZIP de XML, du HTML et du texte, lus avec ce que .NET fournit. Lecture seule,
/// bornée (taille, nombre d'entrées). Pur : testable sans Windows.
/// </summary>
public static class DocumentText
{
    public static readonly string[] Extensions = [".odt", ".ods", ".odp", ".epub", ".html", ".htm", ".xhtml", ".mhtml", ".mht", ".rtf", ".ipynb"];

    /// <summary>Les formats dont le texte brut est aussi utile (pour les modifier) : <c>lire_fichier</c> avec brut=true les rend tels quels.</summary>
    public static readonly string[] AlsoPlainText = [".html", ".htm", ".xhtml", ".rtf", ".ipynb"];

    /// <summary>Formats anciens (binaires) : on dit quoi faire plutôt que de renvoyer du charabia.</summary>
    public static readonly string[] LegacyOffice = [".doc", ".xls", ".ppt", ".odg", ".pages", ".key", ".numbers"];

    public const int MaxChars = 2_000_000;
    private const int MaxEntries = 2_000;
    private const int MaxRepeat = 50;

    public static bool Handles(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Le texte du fichier, ou null s'il n'est pas lisible (abîmé, protégé, verrouillé).</summary>
    public static string? Extract(string path)
    {
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var text = extension switch
            {
                ".odt" or ".ods" or ".odp" => OpenDocument(stream),
                ".epub" => Epub(stream),
                ".html" or ".htm" or ".xhtml" => Html.ToText(ReadAll(stream)),
                ".mhtml" or ".mht" => Mhtml(ReadAll(stream)),
                ".rtf" => Rtf.ToText(ReadAll(stream, Encoding.Latin1)),
                ".ipynb" => Notebook(ReadAll(stream)),
                _ => null
            };
            return text is null ? null : text.Length > MaxChars ? text[..MaxChars] : text;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException or JsonException or FormatException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static string ReadAll(Stream stream, Encoding? fallback = null)
    {
        using var reader = new StreamReader(stream, fallback ?? Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ OpenDocument (LibreOffice)

    private static readonly XNamespace OdText = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace OdTable = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace OdDraw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace OdOffice = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";

    public static string OpenDocument(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.GetEntry("content.xml") ?? throw new InvalidDataException("content.xml absent");
        XDocument doc;
        using (var s = entry.Open()) doc = XDocument.Load(s);
        var body = doc.Root?.Element(OdOffice + "body");
        if (body is null) return "";
        var text = new StringBuilder();
        if (body.Element(OdOffice + "spreadsheet") is { } sheet)
        {
            foreach (var table in sheet.Elements(OdTable + "table"))
            {
                text.Append("— Feuille ").Append((string?)table.Attribute(OdTable + "name") ?? "").Append(" —\n");
                foreach (var row in table.Descendants(OdTable + "table-row"))
                {
                    var cells = new List<string>();
                    foreach (var cell in row.Elements().Where(e => e.Name == OdTable + "table-cell" || e.Name == OdTable + "covered-table-cell"))
                    {
                        var value = string.Join(" ", cell.Elements(OdText + "p").Select(Paragraph));
                        var repeat = int.TryParse((string?)cell.Attribute(OdTable + "number-columns-repeated"), out var r) ? Math.Clamp(r, 1, MaxRepeat) : 1;
                        // Une cellule vide répétée 16 000 fois (fin de ligne) ne doit pas fabriquer 16 000 tabulations.
                        if (value.Length == 0 && repeat > 1) repeat = 1;
                        for (var i = 0; i < repeat; i++) cells.Add(value);
                    }
                    while (cells.Count > 0 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
                    if (cells.Count > 0) text.Append(string.Join('\t', cells)).Append('\n');
                }
                text.Append('\n');
            }
        }
        else if (body.Element(OdOffice + "presentation") is { } presentation)
        {
            var n = 0;
            foreach (var page in presentation.Elements(OdDraw + "page"))
            {
                text.Append("— Diapositive ").Append(++n).Append(" —\n");
                foreach (var p in page.Descendants().Where(e => e.Name == OdText + "p" || e.Name == OdText + "h"))
                {
                    var line = Paragraph(p);
                    if (line.Length > 0) text.Append(line).Append('\n');
                }
                text.Append('\n');
            }
        }
        else
        {
            foreach (var block in body.Descendants().Where(e => e.Name == OdText + "p" || e.Name == OdText + "h"))
            {
                if (block.Ancestors().Any(a => a.Name == OdText + "p" || a.Name == OdText + "h")) continue; // notes de bas de page : déjà dans leur paragraphe
                var line = Paragraph(block);
                var inList = block.Ancestors(OdText + "list-item").Any();
                if (block.Name == OdText + "h") text.Append('\n');
                text.Append(inList ? "• " : "").Append(line).Append('\n');
            }
        }
        return text.ToString().Trim();
    }

    /// <summary>Le texte d'un paragraphe OpenDocument : espaces multiples (text:s), tabulations, retours à la ligne.</summary>
    private static string Paragraph(XElement p)
    {
        var text = new StringBuilder();
        void Walk(XElement e)
        {
            foreach (var node in e.Nodes())
            {
                if (node is XText t) text.Append(t.Value);
                else if (node is XElement child)
                {
                    if (child.Name == OdText + "s") text.Append(' ', Math.Clamp(int.TryParse((string?)child.Attribute(OdText + "c"), out var c) ? c : 1, 1, 20));
                    else if (child.Name == OdText + "tab") text.Append('\t');
                    else if (child.Name == OdText + "line-break") text.Append('\n');
                    else if (child.Name == OdText + "note") { /* la note est lue avec son texte : on la met entre crochets */ text.Append(" [").Append(child.Value.Trim()).Append(']'); }
                    else Walk(child);
                }
            }
        }
        Walk(p);
        return text.ToString().Trim();
    }

    // ------------------------------------------------------------------ EPUB

    private static readonly XNamespace Container = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";

    public static string Epub(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("trop d'entrées");
        XDocument Load(string name)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException(name + " absent");
            using var s = entry.Open();
            return XDocument.Load(s);
        }
        var opfPath = (string?)Load("META-INF/container.xml").Descendants(Container + "rootfile").FirstOrDefault()?.Attribute("full-path")
                      ?? throw new InvalidDataException("rootfile absent");
        var opf = Load(opfPath);
        var folder = opfPath.Contains('/') ? opfPath[..(opfPath.LastIndexOf('/') + 1)] : "";
        var manifest = opf.Descendants(Opf + "item")
            .Where(i => i.Attribute("id") is not null && i.Attribute("href") is not null)
            .GroupBy(i => (string)i.Attribute("id")!).ToDictionary(g => g.Key, g => (string)g.First().Attribute("href")!);
        var title = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim();
        var text = new StringBuilder();
        if (!string.IsNullOrEmpty(title)) text.Append(title).Append("\n\n");
        var chapter = 0;
        foreach (var itemref in opf.Descendants(Opf + "itemref"))
        {
            if ((string?)itemref.Attribute("idref") is not { } id || !manifest.TryGetValue(id, out var href)) continue;
            var path = NormalizeZipPath(folder + Uri.UnescapeDataString(href.Split('#')[0]));
            var entry = zip.GetEntry(path);
            if (entry is null) continue;
            string html;
            using (var s = entry.Open()) html = ReadAll(s);
            var part = Html.ToText(html);
            if (part.Length == 0) continue;
            text.Append("— Partie ").Append(++chapter).Append(" —\n").Append(part).Append("\n\n");
            if (text.Length > MaxChars) break;
        }
        return text.ToString().Trim();
    }

    /// <summary>« OEBPS/text/../images/a.xhtml » → « OEBPS/images/a.xhtml » ; jamais au-dessus de la racine de l'archive.</summary>
    internal static string NormalizeZipPath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }

    // ------------------------------------------------------------------ MHTML (page web enregistrée)

    public static string Mhtml(string raw)
    {
        var boundary = Regex.Match(raw, "boundary=\"?([^\";\\r\\n]+)\"?", RegexOptions.IgnoreCase);
        if (!boundary.Success) return Html.ToText(raw);
        var parts = raw.Split("--" + boundary.Groups[1].Value.Trim());
        foreach (var part in parts)
        {
            var split = Regex.Match(part, @"\r?\n\r?\n");
            if (!split.Success) continue;
            var headers = part[..split.Index];
            if (!Regex.IsMatch(headers, @"content-type:\s*text/html", RegexOptions.IgnoreCase)) continue;
            var body = part[(split.Index + split.Length)..];
            var charset = Regex.Match(headers, "charset=\"?([A-Za-z0-9_\\-]+)", RegexOptions.IgnoreCase) is { Success: true } c ? c.Groups[1].Value : "utf-8";
            Encoding encoding;
            try { encoding = Encoding.GetEncoding(charset); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                // windows-1252 n'est pas fourni par .NET sans le paquet des pages de code : Latin-1 en est très proche.
                encoding = charset.Contains("125", StringComparison.Ordinal) || charset.StartsWith("iso-8859", StringComparison.OrdinalIgnoreCase) ? Encoding.Latin1 : Encoding.UTF8;
            }
            var transfer = Regex.Match(headers, @"content-transfer-encoding:\s*([\w-]+)", RegexOptions.IgnoreCase) is { Success: true } t ? t.Groups[1].Value.ToLowerInvariant() : "";
            var html = transfer switch
            {
                "quoted-printable" => encoding.GetString(QuotedPrintable(body)),
                "base64" => encoding.GetString(Convert.FromBase64String(Regex.Replace(body, @"\s+", ""))),
                _ => body
            };
            return Html.ToText(html);
        }
        return "";
    }

    /// <summary>Décode le « quoted-printable » (=C3=A9, et « = » en fin de ligne qui recolle les lignes coupées). Les octets sont pris tels quels (Latin-1).</summary>
    internal static byte[] QuotedPrintable(string text)
    {
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '=' && i + 1 < text.Length)
            {
                if (text[i + 1] == '\n') { i += 1; continue; }
                if (text[i + 1] == '\r' && i + 2 < text.Length && text[i + 2] == '\n') { i += 2; continue; }
                if (i + 2 < text.Length && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
                {
                    bytes.Add(Convert.ToByte(text.Substring(i + 1, 2), 16));
                    i += 2;
                    continue;
                }
            }
            bytes.Add(c < 256 ? (byte)c : (byte)'?');
        }
        return bytes.ToArray();
    }

    // ------------------------------------------------------------------ Jupyter

    public static string Notebook(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("cells", out var cells) || cells.ValueKind != JsonValueKind.Array) return "";
        var text = new StringBuilder();
        foreach (var cell in cells.EnumerateArray())
        {
            if (cell.ValueKind != JsonValueKind.Object) continue;
            var kind = cell.TryGetProperty("cell_type", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : "";
            var source = cell.TryGetProperty("source", out var s)
                ? s.ValueKind == JsonValueKind.Array ? string.Concat(s.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()))
                : s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : ""
                : "";
            if (source.Trim().Length == 0) continue;
            text.Append(kind == "code" ? "```python\n" + source.TrimEnd() + "\n```" : source.TrimEnd()).Append("\n\n");
        }
        return text.ToString().Trim();
    }
}

/// <summary>Le texte lisible d'une page HTML : sans scripts, styles, menus ni formulaires ; titres et paragraphes sur leur ligne, listes à puces, entités décodées.</summary>
public static class Html
{
    private static readonly Regex Dropped = new(@"<(script|style|noscript|template|svg|head|iframe|object|canvas|nav|select)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Comments = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Blocks = new(@"<\s*/?\s*(p|div|section|article|header|footer|aside|main|h[1-6]|table|tr|ul|ol|dl|dt|dd|blockquote|pre|figure|figcaption|hr|address|form|fieldset)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Breaks = new(@"<\s*br\s*/?\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Items = new(@"<\s*li\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Cells = new(@"<\s*/\s*(td|th)\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tags = new(@"<[^>]*>", RegexOptions.Compiled);

    public static string ToText(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var s = Comments.Replace(html, " ");
        s = Dropped.Replace(s, " ");
        s = Breaks.Replace(s, "\n");
        s = Items.Replace(s, "\n• ");
        s = Cells.Replace(s, "\t");
        s = Blocks.Replace(s, "\n");
        s = Tags.Replace(s, "");
        s = WebUtility.HtmlDecode(s).Replace(' ', ' ');
        var lines = s.Split('\n').Select(l => Regex.Replace(l, @"[ \t\r\f\v]+", m => m.Value.Contains('\t') ? "\t" : " ").Trim());
        var text = new StringBuilder();
        var blank = 0;
        foreach (var line in lines)
        {
            if (line.Length == 0 || line == "•") { if (++blank == 1 && text.Length > 0) text.Append('\n'); continue; }
            blank = 0;
            text.Append(line).Append('\n');
        }
        return text.ToString().Trim();
    }
}

/// <summary>
/// Un lecteur RTF minimal mais sûr : paragraphes, tabulations, caractères \'hh (page de code 1252) et \uN, groupes de description ignorés (polices, couleurs,
/// styles, images, infos, et toute destination « \* » inconnue). Jamais d'objet incorporé exécuté : on ne fait que lire le texte.
/// </summary>
public static class Rtf
{
    private static readonly HashSet<string> SkippedDestinations =
    [
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer", "headerl", "headerr", "footerl", "footerr", "xmlnstbl", "listtable",
        "listoverridetable", "rsidtbl", "generator", "themedata", "colorschememapping", "datastore", "latentstyles", "filetbl", "revtbl", "fldinst", "bkmkstart", "bkmkend"
    ];

    public static string ToText(string rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "";
        var cp1252 = CodePage1252();
        var text = new StringBuilder();
        var stack = new Stack<(bool Skip, int Uc)>();
        var skip = false;
        var uc = 1;      // nombre de caractères de repli après un \uN
        var pendingSkip = 0;
        for (var i = 0; i < rtf.Length; i++)
        {
            var c = rtf[i];
            switch (c)
            {
                case '{':
                    stack.Push((skip, uc));
                    if (stack.Count > 200) return text.ToString().Trim(); // fichier piégé
                    continue;
                case '}':
                    if (stack.Count > 0) (skip, uc) = stack.Pop();
                    continue;
                case '\r' or '\n':
                    continue;
                case '\\':
                {
                    if (i + 1 >= rtf.Length) break;
                    var next = rtf[i + 1];
                    if (next is '\\' or '{' or '}') { i++; if (!skip) Emit(next); continue; }
                    if (next == '\'' && i + 3 < rtf.Length)
                    {
                        var hex = rtf.Substring(i + 2, 2);
                        i += 3;
                        if (pendingSkip > 0) { pendingSkip--; continue; }
                        if (!skip && byte.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var b)) Emit(cp1252[b]);
                        continue;
                    }
                    if (next == '*') { i++; skip = true; continue; }
                    if (next == '~') { i++; if (!skip) Emit(' '); continue; }
                    if (next == '-' || next == '_') { i++; continue; }
                    if (next is '\r' or '\n') { i++; if (!skip) Emit('\n'); continue; }
                    // mot de contrôle : lettres, puis un nombre facultatif, puis un espace facultatif
                    var j = i + 1;
                    while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
                    var word = rtf[(i + 1)..j];
                    var k = j;
                    if (k < rtf.Length && (rtf[k] == '-' || char.IsAsciiDigit(rtf[k]))) { k++; while (k < rtf.Length && char.IsAsciiDigit(rtf[k])) k++; }
                    var hasNumber = int.TryParse(rtf[j..k], out var number);
                    if (k < rtf.Length && rtf[k] == ' ') k++;
                    i = k - 1;
                    if (word.Length == 0) continue;
                    if (SkippedDestinations.Contains(word)) { skip = true; continue; }
                    if (skip) continue;
                    switch (word)
                    {
                        case "par" or "line" or "sect" or "page": Emit('\n'); break;
                        case "tab" or "cell": Emit('\t'); break;
                        case "row": Emit('\n'); break;
                        case "emdash": Emit('—'); break;
                        case "endash": Emit('–'); break;
                        case "bullet": Emit('•'); break;
                        case "lquote": Emit('‘'); break;
                        case "rquote": Emit('’'); break;
                        case "ldblquote": Emit('“'); break;
                        case "rdblquote": Emit('”'); break;
                        case "uc" when hasNumber: uc = Math.Clamp(number, 0, 4); break;
                        case "u" when hasNumber:
                            Emit((char)(number < 0 ? number + 65536 : number));
                            pendingSkip = uc;
                            break;
                    }
                    continue;
                }
            }
            if (pendingSkip > 0) { pendingSkip--; continue; }
            if (!skip) Emit(c);
        }
        return Regex.Replace(text.ToString(), @"[ \t]+\n", "\n").Replace("\n\n\n", "\n\n").Trim();

        void Emit(char ch) => text.Append(ch);
    }

    private static char[] CodePage1252()
    {
        // Les 32 caractères propres à Windows-1252 (0x80–0x9F) ; le reste est identique à Latin-1. Pas besoin du fournisseur de pages de code.
        const string high = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008DŽ\u008F\u0090‘’“”•–—˜™š›œ\u009DžŸ";
        var map = new char[256];
        for (var i = 0; i < 256; i++) map[i] = (char)i;
        for (var i = 0; i < 32; i++) map[0x80 + i] = high[i];
        return map;
    }
}
