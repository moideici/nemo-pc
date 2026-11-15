using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class KeyComboTests
{
    [Theory]
    [InlineData("ctrl+c", "c", 1)]
    [InlineData("Ctrl+Shift+T", "t", 2)]
    [InlineData("control+a", "a", 1)]
    [InlineData("enter", "enter", 0)]
    [InlineData("esc", "escape", 0)]
    [InlineData("alt+tab", "tab", 1)]
    [InlineData("f5", "f5", 0)]
    public void Raccourcis_autorises(string text, string key, int modifiers)
    {
        var combo = KeyCombo.Parse(text, out var problem);
        Assert.Null(problem);
        Assert.Equal(key, combo!.Value.Key);
        Assert.Equal(modifiers, combo.Value.Modifiers.Count);
    }

    [Theory]
    [InlineData("win+r")]
    [InlineData("windows")]
    [InlineData("meta+e")]
    [InlineData("alt+f4")]
    [InlineData("ctrl+alt+delete")]
    [InlineData("ctrl+shift+escape")]
    [InlineData("")]
    [InlineData("ctrl+")]
    [InlineData("hyper+x")]
    [InlineData("ctrl+nimporte")]
    public void Raccourcis_dangereux_ou_inconnus_refuses(string text)
    {
        Assert.Null(KeyCombo.Parse(text, out var problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }
}

public class ControlPlanTests
{
    private static string Plan(params string[] actions) => "{\"actions\":[" + string.Join(",", actions) + "]}";

    [Fact]
    public void Enchainement_de_plusieurs_actions_en_un_message()
    {
        var plan = ControlPlan.Parse(Plan(
            """{"type":"move","x":100,"y":200}""", """{"type":"click","x":100,"y":200}""", """{"type":"move","x":400,"y":300}""",
            """{"type":"double_click","x":400,"y":300}""", """{"type":"type","text":"Bonjour"}""", """{"type":"key","keys":"ctrl+s"}""", """{"type":"wait","ms":99999}"""), out var problem);
        Assert.Null(problem);
        Assert.Equal(["move", "click", "move", "double_click", "type", "key", "wait"], plan!.Select(a => a.Type).ToArray());
        Assert.Equal(ControlPlan.MaxWaitMs, plan![^1].Ms);               // une pause est plafonnée
    }

    [Theory]
    [InlineData("pas du json")]
    [InlineData("{}")]
    [InlineData("""{"actions":[]}""")]
    [InlineData("""{"actions":[{"type":"explose"}]}""")]
    [InlineData("""{"actions":[{"type":"click"}]}""")]
    [InlineData("""{"actions":[{"type":"drag","x":1,"y":1}]}""")]
    [InlineData("""{"actions":[{"type":"type"}]}""")]
    [InlineData("""{"actions":[{"type":"key","keys":"win+r"}]}""")]
    [InlineData("""{"actions":[{"type":"key","keys":"alt+f4"}]}""")]
    [InlineData("""{"actions":["click"]}""")]
    public void Actions_mal_formees_ou_dangereuses_refusees_en_bloc(string json)
    {
        Assert.Null(ControlPlan.Parse(json, out var problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Fact]
    public void Jamais_plus_de_vingt_actions_ni_de_texte_geant()
    {
        var many = Enumerable.Range(0, ControlPlan.MaxActions + 1).Select(_ => """{"type":"wait","ms":10}""").ToArray();
        Assert.Null(ControlPlan.Parse(Plan(many), out var tooMany));
        Assert.Contains("maximum", tooMany);
        var okay = Enumerable.Range(0, ControlPlan.MaxActions).Select(_ => """{"type":"wait","ms":10}""").ToArray();
        Assert.NotNull(ControlPlan.Parse(Plan(okay), out _));
        var longText = new string('a', ControlPlan.MaxTextLength + 1);
        Assert.Null(ControlPlan.Parse(Plan("{\"type\":\"type\",\"text\":\"" + longText + "\"}"), out var tooLong));
        Assert.Contains("trop long", tooLong);
    }

    [Fact]
    public void Les_coordonnees_de_l_image_deviennent_des_pixels_d_ecran_et_hors_image_est_refuse()
    {
        // capture réduite à 50 % d'un écran 1920x1080 dont l'origine est (100, 50) sur le bureau
        var geometry = new CaptureGeometry(100, 50, 1920, 1080, 0.5);
        var plan = ControlPlan.Parse(Plan("""{"type":"click","x":480,"y":270}""", """{"type":"drag","x":10,"y":20,"to_x":100,"to_y":200}""", """{"type":"key","keys":"enter"}"""), out _);
        var screen = ControlPlan.ToScreen(plan!, geometry, out var problem);
        Assert.Null(problem);
        Assert.Equal((100 + 960, 50 + 540), (screen![0].X, screen[0].Y));
        Assert.Equal((100 + 20, 50 + 40, 100 + 200, 50 + 400), (screen[1].X, screen[1].Y, screen[1].ToX, screen[1].ToY));
        Assert.Equal("key", screen[2].Type);
        var outside = ControlPlan.Parse(Plan("""{"type":"click","x":5000,"y":10}"""), out _);
        Assert.Null(ControlPlan.ToScreen(outside!, geometry, out var outsideProblem));
        Assert.Contains("hors de l'image", outsideProblem);
    }
}

public class PhibyActionToolsTests : IDisposable
{
    private sealed class Env : IPhibyEnvironment
    {
        public string? Title = "Cahier de maths - Edge";
        public int Captures;
        public CaptureGeometry? Geometry = new(0, 0, 1000, 1000, 1.0);
        public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) { Captures++; return Task.FromResult<ImagePart?>(new ImagePart("image/png", "AAA")); }
        public string? ActiveWindowTitle() => Title;
        public string? ClipboardText() => null;
        public OpenDocument? OpenDocument() => null;
        public CaptureGeometry? LastCapture => Geometry;
    }

    private sealed class Control : IPhibyControl
    {
        public List<ControlAction> Ran = [];
        public Task<ControlOutcome> RunAsync(IReadOnlyList<ControlAction> actions, CancellationToken ct) { Ran.AddRange(actions); return Task.FromResult(new ControlOutcome(true, $"{actions.Count} actions faites.", actions.Count)); }
    }

    private sealed class Approver(bool answer) : IPhibyApprover
    {
        public List<FileEditRequest> Asked = [];
        public Task<bool> ApproveAsync(FileEditRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(answer); }
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nemo-act-" + Guid.NewGuid().ToString("N"));
    private readonly string _backups = Path.Combine(Path.GetTempPath(), "nemo-bak-" + Guid.NewGuid().ToString("N"));

    public PhibyActionToolsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Directory.Delete(_root, true);
        if (Directory.Exists(_backups)) Directory.Delete(_backups, true);
    }

    private static readonly string Click = """{"actions":[{"type":"click","x":300,"y":300},{"type":"type","text":"salut"}]}""";

    private PhibyTools Tools(PhibyPermissions permissions, Env? env = null, Control? control = null, Approver? approver = null, Func<int, int, bool>? own = null) =>
        new(() => permissions, () => _root, env ?? new Env(), control: control, isOwnWindow: own, approver: approver, backupFolder: () => _backups);

    [Fact]
    public async Task Le_controle_est_refuse_sans_l_autorisation_et_sans_voir_l_ecran()
    {
        var control = new Control();
        Assert.True((await Tools(new PhibyPermissions(Screen: true), control: control).CallAsync("controle_pc", Click, default)).IsError);
        var noScreen = await Tools(new PhibyPermissions(Control: true), control: control).CallAsync("controle_pc", Click, default);
        Assert.True(noScreen.IsError);
        Assert.Contains("Mon écran", noScreen.Text);
        Assert.Empty(control.Ran);
    }

    [Fact]
    public async Task Enchainement_execute_en_un_appel_puis_capture_du_resultat()
    {
        var control = new Control();
        var env = new Env();
        var outcome = await Tools(new PhibyPermissions(Screen: true, Control: true), env, control).CallAsync("controle_pc", Click, default);
        Assert.False(outcome.IsError);
        Assert.Equal(["click", "type"], control.Ran.Select(a => a.Type).ToArray());
        Assert.NotNull(outcome.Image);                                    // le modèle voit le résultat
    }

    [Fact]
    public async Task Garde_fous_du_controle_fenetre_sensible_panneau_de_phiby_pas_de_capture_actions_dangereuses()
    {
        var control = new Control();
        var all = new PhibyPermissions(Screen: true, Control: true);
        Assert.True((await Tools(all, new Env { Title = "Coffre - KeePass" }, control).CallAsync("controle_pc", Click, default)).IsError);
        Assert.True((await Tools(all, new Env { Geometry = null }, control).CallAsync("controle_pc", Click, default)).IsError);
        var own = await Tools(all, control: control, own: (x, y) => x > 250).CallAsync("controle_pc", Click, default);
        Assert.True(own.IsError);
        Assert.Contains("panneau de Phiby", own.Text);
        Assert.True((await Tools(all, control: control).CallAsync("controle_pc", """{"actions":[{"type":"key","keys":"win+r"}]}""", default)).IsError);
        Assert.True((await Tools(all, control: control).CallAsync("controle_pc", """{"actions":[{"type":"click","x":99999,"y":1}]}""", default)).IsError);
        Assert.Empty(control.Ran);                                        // aucune de ces tentatives n'a touché au PC
    }

    private static readonly PhibyPermissions CanEdit = new(Folder: true, Edit: true);

    [Fact]
    public async Task Modification_refusee_par_l_eleve_n_ecrit_rien()
    {
        var file = Path.Combine(_root, "cours.md");
        File.WriteAllText(file, "x = 1");
        var approver = new Approver(false);
        var outcome = await Tools(CanEdit, approver: approver).CallAsync("modifier_fichier", """{"chemin":"cours.md","remplacer":"x = 1","par":"x = 2"}""", default);
        Assert.True(outcome.IsError);
        Assert.Contains("refusé", outcome.Text);
        Assert.Equal("x = 1", File.ReadAllText(file));
        Assert.Single(approver.Asked);
        Assert.Contains("Avant", approver.Asked[0].Preview);
    }

    [Fact]
    public async Task Modification_autorisee_ecrit_et_sauvegarde_l_ancienne_version()
    {
        var file = Path.Combine(_root, "cours.md");
        File.WriteAllText(file, "x = 1\ny = 2");
        var outcome = await Tools(CanEdit, approver: new Approver(true)).CallAsync("modifier_fichier", """{"chemin":"cours.md","remplacer":"x = 1","par":"x = 5"}""", default);
        Assert.False(outcome.IsError);
        Assert.Equal("x = 5\ny = 2", File.ReadAllText(file));
        Assert.Equal("x = 1\ny = 2", File.ReadAllText(Directory.GetFiles(_backups).Single()));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task Creation_de_fichier_et_sous_dossier_apres_accord()
    {
        var outcome = await Tools(CanEdit, approver: new Approver(true)).CallAsync("modifier_fichier", """{"chemin":"maths/fiche.txt","contenu":"Ec = 1/2 m v^2"}""", default);
        Assert.False(outcome.IsError);
        Assert.Equal("Ec = 1/2 m v^2", File.ReadAllText(Path.Combine(_root, "maths", "fiche.txt")));
    }

    [Theory]
    [InlineData("""{"chemin":"../dehors.txt","contenu":"x"}""")]
    [InlineData("""{"chemin":"..\\..\\Windows\\win.ini","contenu":"x"}""")]
    [InlineData("""{"chemin":"outil.exe","contenu":"x"}""")]
    [InlineData("""{"chemin":"lance.ps1","contenu":"x"}""")]
    [InlineData("""{"chemin":"lance.bat","contenu":"x"}""")]
    [InlineData("""{"chemin":"devoir.docx","contenu":"x"}""")]
    [InlineData("""{"chemin":"cours.md","remplacer":"absent","par":"x"}""")]
    [InlineData("""{"chemin":"cours.md","remplacer":"","par":"x"}""")]
    [InlineData("""{"chemin":"cours.md"}""")]
    [InlineData("""{"chemin":"nouveau.md","remplacer":"a","par":"b"}""")]
    public async Task Ecritures_hors_cadre_refusees_sans_meme_demander_l_accord(string args)
    {
        File.WriteAllText(Path.Combine(_root, "cours.md"), "contenu");
        var approver = new Approver(true);
        var outcome = await Tools(CanEdit, approver: approver).CallAsync("modifier_fichier", args, default);
        Assert.True(outcome.IsError);
        Assert.Empty(approver.Asked);
        Assert.Equal("contenu", File.ReadAllText(Path.Combine(_root, "cours.md")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "dehors.txt")));
    }

    [Fact]
    public async Task Un_passage_present_deux_fois_est_refuse_et_sans_autorisation_ou_sans_demandeur_rien_ne_part()
    {
        File.WriteAllText(Path.Combine(_root, "a.md"), "x x");
        var approver = new Approver(true);
        Assert.True((await Tools(CanEdit, approver: approver).CallAsync("modifier_fichier", """{"chemin":"a.md","remplacer":"x","par":"y"}""", default)).IsError);
        Assert.True((await Tools(new PhibyPermissions(Folder: true), approver: approver).CallAsync("modifier_fichier", """{"chemin":"a.md","contenu":"y"}""", default)).IsError);
        Assert.True((await Tools(CanEdit, approver: null).CallAsync("modifier_fichier", """{"chemin":"a.md","contenu":"y"}""", default)).IsError);
        Assert.Empty(approver.Asked);
        Assert.Equal("x x", File.ReadAllText(Path.Combine(_root, "a.md")));
    }

    [Fact]
    public async Task Fichier_trop_gros_ou_contenu_geant_refuses()
    {
        File.WriteAllText(Path.Combine(_root, "gros.txt"), new string('a', PhibyTools.MaxEditedFileBytes + 10));
        var approver = new Approver(true);
        Assert.True((await Tools(CanEdit, approver: approver).CallAsync("modifier_fichier", """{"chemin":"gros.txt","remplacer":"a","par":"b"}""", default)).IsError);
        var huge = System.Text.Json.JsonSerializer.Serialize(new { chemin = "n.txt", contenu = new string('b', PhibyTools.MaxNewContentChars + 1) });
        Assert.True((await Tools(CanEdit, approver: approver).CallAsync("modifier_fichier", huge, default)).IsError);
        Assert.Empty(approver.Asked);
    }
}

public class PhibySuggestionsToolTests
{
    private sealed class Env : IPhibyEnvironment
    {
        public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) => Task.FromResult<ImagePart?>(null);
        public string? ActiveWindowTitle() => null;
        public string? ClipboardText() => null;
        public OpenDocument? OpenDocument() => null;
    }

    [Fact]
    public async Task Phiby_masque_et_reaffiche_les_boutons_de_suite_sans_aucune_autorisation()
    {
        var seen = new List<bool>();
        var tools = new PhibyTools(() => PhibyPermissions.None, () => "", new Env(), onSuggestions: seen.Add);
        Assert.True(tools.Owns("suggestions"));
        Assert.False((await tools.CallAsync("suggestions", """{"afficher":false}""", default)).IsError);
        Assert.False((await tools.CallAsync("suggestions", """{"afficher":true}""", default)).IsError);
        Assert.Equal([false, true], seen);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"afficher":"non"}""")]
    [InlineData("""{"afficher":null}""")]
    public async Task Argument_invalide_ne_change_rien(string args)
    {
        var seen = new List<bool>();
        var tools = new PhibyTools(() => PhibyPermissions.None, () => "", new Env(), onSuggestions: seen.Add);
        Assert.True((await tools.CallAsync("suggestions", args, default)).IsError);
        Assert.Empty(seen);
    }

    [Fact]
    public void La_consigne_dit_de_les_masquer_des_le_premier_message_hors_exercice_et_l_etape_se_lit()
    {
        var prompt = PhibyPrompt.Build(TeachingStyle.Balanced, PhibyPermissions.None, false, null, DateTimeOffset.Now);
        Assert.Contains("suggestions", prompt);
        Assert.Contains("DÈS ton premier message", prompt);
        Assert.Equal("Masque les boutons de suite", ToolStepDescriber.Describe("suggestions", """{"afficher":false}""").Label);
        Assert.Equal("Affiche les boutons de suite", ToolStepDescriber.Describe("suggestions", """{"afficher":true}""").Label);
    }
}
