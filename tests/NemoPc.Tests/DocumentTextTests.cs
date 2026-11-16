using System.IO.Compression;
using System.Text;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class DocumentTextTests
{
    private static void Zip(string path, params (string Name, string Content)[] entries)
    {
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    private const string OdNs = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" " +
                                "xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\"";

    [Fact]
    public void Odt_titres_paragraphes_listes_et_espaces()
    {
        using var root = new TempFolder();
        var path = System.IO.Path.Combine(root.Path, "cours.odt");
        Zip(path, ("content.xml", $"""
            <office:document-content {OdNs}><office:body><office:text>
              <text:h>Les suites</text:h>
              <text:p>Une suite<text:s text:c="2"/>arithmétique<text:tab/>u<text:line-break/>fin<text:note><text:note-body><text:p>note 1</text:p></text:note-body></text:note></text:p>
              <text:list><text:list-item><text:p>premier terme</text:p></text:list-item><text:list-item><text:p>raison</text:p></text:list-item></text:list>
            </office:text></office:body></office:document-content>
            """));
        var text = DocumentText.Extract(path)!;
        Assert.StartsWith("Les suites", text);
        Assert.Contains("Une suite  arithmétique\tu\nfin [note 1]", text);
        Assert.Contains("• premier terme\n• raison", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "note 1"));
    }

    [Fact]
    public void Ods_cellules_repetees_bornees()
    {
        using var root = new TempFolder();
        var path = System.IO.Path.Combine(root.Path, "notes.ods");
        Zip(path, ("content.xml", $"""
            <office:document-content {OdNs}><office:body><office:spreadsheet>
              <table:table table:name="Trimestre 1">
                <table:table-row><table:table-cell><text:p>Maths</text:p></table:table-cell><table:table-cell table:number-columns-repeated="2"><text:p>14</text:p></table:table-cell><table:table-cell table:number-columns-repeated="16000"/></table:table-row>
              </table:table>
            </office:spreadsheet></office:body></office:document-content>
            """));
        Assert.Equal("— Feuille Trimestre 1 —\nMaths\t14\t14", DocumentText.Extract(path));
    }

    [Fact]
    public void Odp_diapositives_numerotees()
    {
        using var root = new TempFolder();
        var path = System.IO.Path.Combine(root.Path, "expose.odp");
        Zip(path, ("content.xml", $"""
            <office:document-content {OdNs}><office:body><office:presentation>
              <draw:page><draw:frame><draw:text-box><text:p>Introduction</text:p></draw:text-box></draw:frame></draw:page>
              <draw:page><draw:frame><draw:text-box><text:p>Conclusion</text:p></draw:text-box></draw:frame></draw:page>
            </office:presentation></office:body></office:document-content>
            """));
        Assert.Equal("— Diapositive 1 —\nIntroduction\n\n— Diapositive 2 —\nConclusion", DocumentText.Extract(path));
    }

    [Fact]
    public void Epub_dans_l_ordre_de_lecture()
    {
        using var root = new TempFolder();
        var path = System.IO.Path.Combine(root.Path, "livre.epub");
        Zip(path,
            ("mimetype", "application/epub+zip"),
            ("META-INF/container.xml", """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
            ("OEBPS/content.opf", """
                <package xmlns="http://www.idpf.org/2007/opf"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Candide</dc:title></metadata>
                <manifest><item id="c2" href="text/ch2.xhtml"/><item id="c1" href="text/ch%201.xhtml"/></manifest>
                <spine><itemref idref="c1"/><itemref idref="c2"/><itemref idref="absent"/></spine></package>
                """),
            ("OEBPS/text/ch 1.xhtml", "<html><head><title>x</title><style>p{}</style></head><body><h1>Chapitre 1</h1><p>Il y avait en Westphalie&#8230;</p></body></html>"),
            ("OEBPS/text/ch2.xhtml", "<html><body><p>Chapitre 2</p><script>alert(1)</script></body></html>"));
        var text = DocumentText.Extract(path)!;
        Assert.StartsWith("Candide", text);
        Assert.True(text.IndexOf("Chapitre 1", StringComparison.Ordinal) < text.IndexOf("Chapitre 2", StringComparison.Ordinal));
        Assert.Contains("Il y avait en Westphalie…", text);
        Assert.DoesNotContain("alert", text);
        Assert.DoesNotContain("p{}", text);
    }

    [Fact]
    public void Chemins_d_archive_ne_remontent_jamais_au_dessus_de_la_racine()
    {
        Assert.Equal("OEBPS/images/a.xhtml", DocumentText.NormalizeZipPath("OEBPS/text/../images/./a.xhtml"));
        Assert.Equal("a.xhtml", DocumentText.NormalizeZipPath("../../a.xhtml"));
    }

    [Fact]
    public void Html_lisible_sans_scripts_ni_menus()
    {
        var text = Html.ToText("""
            <html><head><title>T</title></head><body><nav><a href="/">Accueil</a></nav>
            <h2>Le th&eacute;or&egrave;me</h2><p>Dans un triangle<br>rectangle&nbsp;:</p><ul><li>a</li><li>b</li></ul>
            <table><tr><td>x</td><td>y</td></tr></table><!-- caché --><script>var s = "<p>non</p>";</script></body></html>
            """);
        Assert.Equal("Le théorème\n\nDans un triangle\nrectangle :\n\n• a\n• b\n\nx\ty", text);
    }

    [Fact]
    public void Mhtml_quoted_printable_decode()
    {
        using var root = new TempFolder();
        var path = root.Write("page.mhtml", "From: <Saved by Blink>\r\nMIME-Version: 1.0\r\nContent-Type: multipart/related; type=\"text/html\"; boundary=\"----MultipartBoundary--abc\"\r\n\r\n" +
            "------MultipartBoundary--abc\r\nContent-Type: text/html\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n" +
            "<html><body><p>Le th=C3=A9or=C3=A8me de Pythag=\r\nore</p></body></html>\r\n" +
            "------MultipartBoundary--abc\r\nContent-Type: image/png\r\nContent-Transfer-Encoding: base64\r\n\r\niVBORw0KGgo=\r\n------MultipartBoundary--abc--\r\n");
        Assert.Equal("Le théorème de Pythagore", DocumentText.Extract(path));
    }

    [Fact]
    public void Rtf_texte_accents_et_groupes_ignores()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Calibri;}}{\colortbl;\red0\green0\blue0;}{\*\generator Riched20;}" +
                           @"\pard\f0\fs22 Le th\'e9or\'e8me\par Deuxi\u232?me ligne\tab fin\par{\*\unknown cach\'e9}{\pict 0123abcd}\'80 \{ok\}}";
        Assert.Equal("Le théorème\nDeuxième ligne\tfin\n€ {ok}", Rtf.ToText(rtf));
    }

    [Fact]
    public void Notebook_cellules_dans_l_ordre()
    {
        using var root = new TempFolder();
        var path = root.Write("tp.ipynb", """{"cells":[{"cell_type":"markdown","source":["# TP 1\n","Les listes"]},{"cell_type":"code","source":"print(1)\n","outputs":[]},{"cell_type":"code","source":[]}]}""");
        Assert.Equal("# TP 1\nLes listes\n\n```python\nprint(1)\n```", DocumentText.Extract(path));
    }

    [Fact]
    public void Fichier_abime_rend_null()
    {
        using var root = new TempFolder();
        Assert.Null(DocumentText.Extract(root.Write("faux.odt", "pas une archive")));
        Assert.Null(DocumentText.Extract(root.Write("faux.ipynb", "{pas du json")));
    }

    [Fact]
    public async Task Lire_fichier_utilise_les_nouveaux_formats_et_brut_rend_la_source()
    {
        using var root = new TempFolder();
        root.Write("page.html", "<html><body><h1>Atome</h1><script>x()</script></body></html>");
        root.Write("vieux.doc", "binaire");
        var tools = new PhibyTools(() => new PhibyPermissions(Folder: true), () => root.Path, new NoEnv());
        var read = await tools.CallAsync("lire_fichier", """{"chemin":"page.html"}""", default);
        Assert.Equal("Atome", read.Text);
        var raw = await tools.CallAsync("lire_fichier", """{"chemin":"page.html","brut":true}""", default);
        Assert.Contains("<script>", raw.Text);
        var legacy = await tools.CallAsync("lire_fichier", """{"chemin":"vieux.doc"}""", default);
        Assert.True(legacy.IsError);
        Assert.Contains(".docx", legacy.Text);
    }

    [Fact]
    public void Variantes_office_a_macros_lues_comme_office()
    {
        using var root = new TempFolder();
        var path = System.IO.Path.Combine(root.Path, "devoir.docm");
        Zip(path, ("word/document.xml", """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Bonjour</w:t></w:r></w:p></w:body></w:document>"""));
        Assert.True(OfficeText.IsOffice(path));
        Assert.Equal("Bonjour", OfficeText.Extract(path));
    }

    private sealed class NoEnv : IPhibyEnvironment
    {
        public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) => Task.FromResult<ImagePart?>(null);
        public string? ActiveWindowTitle() => null;
        public string? ClipboardText() => null;
        public OpenDocument? OpenDocument() => null;
    }
}
