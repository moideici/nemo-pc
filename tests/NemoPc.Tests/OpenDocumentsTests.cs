using System.IO.Compression;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class OpenDocumentTitleTests
{
    [Theory]
    [InlineData("Devoir-suites.docx - Word", "winword", "Devoir-suites.docx", "Word")]
    [InlineData("Devoir-suites - Word", "WINWORD.EXE", "Devoir-suites", "Word")]
    [InlineData("Devoir.docx  -  Mode de compatibilité - Word", "winword", "Devoir.docx", "Word")]
    [InlineData("Notes.docx [Lecture seule] - Word", "winword", "Notes.docx", "Word")]
    [InlineData("Notes.docx - Enregistré - Word", "winword", "Notes.docx", "Word")]
    [InlineData("Bilan.xlsx - Excel", "excel", "Bilan.xlsx", "Excel")]
    [InlineData("Expose.pptx - PowerPoint", "powerpnt", "Expose.pptx", "PowerPoint")]
    [InlineData("cours.pdf - SumatraPDF", "SumatraPDF", "cours.pdf", "SumatraPDF")]
    public void Lit_le_nom_du_fichier_dans_le_titre(string title, string process, string name, string app)
    {
        var parsed = OpenDocumentTitle.Parse(title, process);
        Assert.Equal((name, app), parsed);
    }

    [Theory]
    [InlineData("Facebook - Google Chrome", "chrome")]
    [InlineData("Mots de passe - KeePass", "keepass")]
    [InlineData("Document1 - Word", "winword")]
    [InlineData("Classeur2 - Excel", "excel")]
    [InlineData("Présentation1 - PowerPoint", "powerpnt")]
    [InlineData("", "winword")]
    [InlineData("a/b.docx - Word", "winword")]
    public void Ignore_les_applications_inconnues_et_les_fichiers_jamais_enregistres(string title, string process) =>
        Assert.Null(OpenDocumentTitle.Parse(title, process));

    [Fact]
    public void Retrouve_le_chemin_dans_les_fichiers_recents_avec_ou_sans_extension()
    {
        string[] recent = [@"C:\Users\x\Desktop\Autre.docx", @"C:\Users\x\Documents\Devoir-suites.docx", @"C:\Users\x\Old\Devoir-suites.docx"];
        Assert.Equal(@"C:\Users\x\Documents\Devoir-suites.docx", OpenDocumentTitle.Match("Devoir-suites", recent));
        Assert.Equal(@"C:\Users\x\Documents\Devoir-suites.docx", OpenDocumentTitle.Match("devoir-suites.DOCX", recent));
        Assert.Null(OpenDocumentTitle.Match("Inconnu", recent));
    }
}

public class OfficeTextTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nemo-office-" + Guid.NewGuid().ToString("N"));

    public OfficeTextTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private string Zip(string name, params (string Entry, string Xml)[] entries)
    {
        var path = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, xml) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(xml);
        }
        return path;
    }

    [Fact]
    public void Word_paragraphes_et_tabulations()
    {
        var path = Zip("a.docx", ("word/document.xml",
            """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Exercice 1</w:t></w:r></w:p><w:p><w:r><w:t>Calcule</w:t></w:r><w:r><w:tab/><w:t>Ec</w:t></w:r></w:p></w:body></w:document>"""));
        Assert.Equal("Exercice 1\nCalcule\tEc", OfficeText.Extract(path));
    }

    [Fact]
    public void PowerPoint_diapositives_dans_l_ordre()
    {
        var a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var path = Zip("a.pptx",
            ("ppt/slides/slide10.xml", $"<p xmlns:a=\"{a}\"><a:p><a:r><a:t>Dix</a:t></a:r></a:p></p>"),
            ("ppt/slides/slide2.xml", $"<p xmlns:a=\"{a}\"><a:p><a:r><a:t>Deux</a:t></a:r></a:p></p>"));
        var text = OfficeText.Extract(path)!;
        Assert.True(text.IndexOf("Deux", StringComparison.Ordinal) < text.IndexOf("Dix", StringComparison.Ordinal));
        Assert.Contains("— Diapositive 2 —", text);
    }

    [Fact]
    public void Excel_chaines_partagees_et_nombres()
    {
        var ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var path = Zip("a.xlsx",
            ("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>m (kg)</t></si><si><t>v (m/s)</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ns}\"><sheetData><row><c t=\"s\"><v>0</v></c><c t=\"s\"><v>1</v></c></row><row><c><v>1.2</v></c><c><v>3</v></c></row></sheetData></worksheet>"));
        Assert.Contains("m (kg)\tv (m/s)\n1.2\t3", OfficeText.Extract(path));
    }

    [Fact]
    public void Fichier_abime_ou_manquant_donne_null_jamais_une_exception()
    {
        var bad = Path.Combine(_dir, "bad.docx");
        File.WriteAllText(bad, "pas un zip");
        Assert.Null(OfficeText.Extract(bad));
        Assert.Null(OfficeText.Extract(Path.Combine(_dir, "absent.docx")));
    }

    [Fact]
    public void Le_fichier_ouvert_se_lit_meme_tenu_par_Word()
    {
        var path = Zip("tenu.docx", ("word/document.xml", """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Bonjour</w:t></w:r></w:p></w:body></w:document>"""));
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal("Bonjour", OfficeText.Extract(path));
    }
}

public class PhibyOpenFileToolTests
{
    private sealed class Env(OpenDocument? open) : IPhibyEnvironment
    {
        public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) => Task.FromResult<ImagePart?>(null);
        public string? ActiveWindowTitle() => null;
        public string? ClipboardText() => null;
        public OpenDocument? OpenDocument() => open;
    }

    [Fact]
    public async Task Lit_le_fichier_ouvert_avec_l_autorisation_seulement()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-open-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "Énoncé : Ec = 1/2 m v^2");
        try
        {
            var open = new OpenDocument("devoir.txt", path, "Bloc-notes");
            var denied = new PhibyTools(() => PhibyPermissions.None, () => "", new Env(open));
            Assert.True((await denied.CallAsync("lire_fichier_ouvert", "{}", CancellationToken.None)).IsError);

            var allowed = new PhibyTools(() => new PhibyPermissions(OpenFile: true), () => "", new Env(open));
            var read = await allowed.CallAsync("lire_fichier_ouvert", "{}", CancellationToken.None);
            Assert.False(read.IsError);
            Assert.Contains("Bloc-notes", read.Text);
            Assert.Contains("Ec = 1/2 m v^2", read.Text);

            var none = new PhibyTools(() => new PhibyPermissions(OpenFile: true), () => "", new Env(null));
            Assert.True((await none.CallAsync("lire_fichier_ouvert", "{}", CancellationToken.None)).IsError);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Le_dossier_supplementaire_est_lu_a_la_demande_et_reste_cloisonne()
    {
        var extra = Path.Combine(Path.GetTempPath(), "nemo-extra-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extra);
        File.WriteAllText(Path.Combine(extra, "fiche.txt"), "Théorème de l'énergie cinétique");
        try
        {
            var tools = new PhibyTools(() => new PhibyPermissions(Folder: true), () => "", new Env(null), extraFolder: () => extra);
            var listed = await tools.CallAsync("lister_dossier", """{"source":"supplementaire"}""", CancellationToken.None);
            Assert.Contains("fiche.txt", listed.Text);
            var read = await tools.CallAsync("lire_fichier", """{"source":"supplementaire","chemin":"fiche.txt"}""", CancellationToken.None);
            Assert.Contains("énergie cinétique", read.Text);
            Assert.True((await tools.CallAsync("lire_fichier", """{"source":"supplementaire","chemin":"../../Windows/win.ini"}""", CancellationToken.None)).IsError);
            Assert.True((await tools.CallAsync("lister_dossier", "{}", CancellationToken.None)).IsError); // le dossier de cours des réglages n'est pas choisi
        }
        finally { Directory.Delete(extra, true); }
    }
}
