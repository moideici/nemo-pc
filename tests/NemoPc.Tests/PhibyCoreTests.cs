using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nemo-cours-" + Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public string Write(string relative, string content)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }
}

public class SafePathTests
{
    [Fact]
    public void Chemins_valides_sous_la_racine()
    {
        using var root = new TempFolder();
        root.Write("maths/ch1.md", "x");
        Assert.Equal(System.IO.Path.GetFullPath(root.Path), SafePath.Resolve(root.Path, null));
        Assert.Equal(System.IO.Path.Combine(System.IO.Path.GetFullPath(root.Path), "maths", "ch1.md"), SafePath.Resolve(root.Path, "maths/ch1.md"));
        Assert.Equal("maths/ch1.md", SafePath.Relative(root.Path, SafePath.Resolve(root.Path, "maths\\ch1.md")!));
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("maths/../../secret.txt")]
    [InlineData("C:\\Windows\\System32\\drivers\\etc\\hosts")]
    [InlineData("\\\\serveur\\partage\\x")]
    public void Sorties_du_dossier_refusees(string requested)
    {
        using var root = new TempFolder();
        Assert.Null(SafePath.Resolve(root.Path, requested));
    }

    [Fact]
    public void Un_dossier_voisin_au_meme_prefixe_n_est_pas_dedans()
    {
        using var root = new TempFolder();
        var sibling = root.Path + "-prive";
        Directory.CreateDirectory(sibling);
        try { Assert.Null(SafePath.Resolve(root.Path, "../" + System.IO.Path.GetFileName(sibling))); }
        finally { Directory.Delete(sibling); }
    }

    [Fact]
    public void Racine_absente_ou_vide_refuse_tout()
    {
        Assert.Null(SafePath.Resolve("", "a"));
        Assert.Null(SafePath.Resolve(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "n-existe-pas-" + Guid.NewGuid()), "a"));
    }

    [Fact]
    public void Jonction_vers_l_exterieur_refusee()
    {
        using var root = new TempFolder();
        using var outside = new TempFolder();
        outside.Write("secret.txt", "mot de passe");
        var link = System.IO.Path.Combine(root.Path, "lien");
        try { Directory.CreateSymbolicLink(link, outside.Path); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; } // création de lien non permise ici : rien à vérifier
        Assert.Null(SafePath.Resolve(root.Path, "lien/secret.txt"));
    }
}

public class PhibyToolsTests
{
    private sealed class FakeEnv : IPhibyEnvironment
    {
        public string? Title = "Cahier de maths - Edge";
        public string? Clip = "Résoudre x^2 = 4";
        public int Captures;
        public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) { Captures++; return Task.FromResult<ImagePart?>(new ImagePart("image/png", "AAA")); }
        public string? ActiveWindowTitle() => Title;
        public string? ClipboardText() => Clip;
        public OpenDocument? Open;
        public OpenDocument? OpenDocument() => Open;
    }

    private static PhibyTools Tools(string folder, PhibyPermissions permissions, FakeEnv? env = null, Action<string>? activity = null) =>
        new(() => permissions, () => folder, env ?? new FakeEnv(), onActivity: activity);

    private static readonly PhibyPermissions All = new(true, true, true, true);

    [Theory]
    [InlineData("capture_ecran")]
    [InlineData("fenetre_active")]
    [InlineData("presse_papiers")]
    [InlineData("lister_dossier")]
    [InlineData("chercher_dans_dossier")]
    [InlineData("lire_fichier")]
    [InlineData("lire_fichier_ouvert")]
    public async Task Refuse_sans_autorisation_et_dit_quelle_case_cocher(string tool)
    {
        using var root = new TempFolder();
        var env = new FakeEnv();
        var outcome = await Tools(root.Path, PhibyPermissions.None, env).CallAsync(tool, """{"requete":"x","chemin":"a"}""", CancellationToken.None);
        Assert.True(outcome.IsError);
        Assert.Contains("cocher", outcome.Text);
        Assert.Equal(0, env.Captures);
    }

    [Fact]
    public async Task Autorisations_relues_a_chaque_appel()
    {
        var permissions = PhibyPermissions.None;
        var tools = new PhibyTools(() => permissions, () => "", new FakeEnv());
        Assert.True((await tools.CallAsync("presse_papiers", "{}", CancellationToken.None)).IsError);
        permissions = permissions with { Clipboard = true };
        Assert.Equal("Résoudre x^2 = 4", (await tools.CallAsync("presse_papiers", "{}", CancellationToken.None)).Text);
    }

    [Fact]
    public async Task Capture_renvoie_l_image_et_previent_l_interface()
    {
        using var root = new TempFolder();
        var activity = new List<string>();
        var outcome = await Tools(root.Path, All, activity: activity.Add).CallAsync("capture_ecran", "{}", CancellationToken.None);
        Assert.NotNull(outcome.Image);
        Assert.Single(activity); // l'indicateur « Phiby regarde ton écran » s'allume
    }

    [Theory]
    [InlineData("Bitwarden - Coffre")]
    [InlineData("Mon MOT DE PASSE.txt - Bloc-notes")]
    public async Task Fenetre_sensible_jamais_capturee(string title)
    {
        using var root = new TempFolder();
        var env = new FakeEnv { Title = title };
        var outcome = await Tools(root.Path, All, env).CallAsync("capture_ecran", "{}", CancellationToken.None);
        Assert.True(outcome.IsError);
        Assert.Null(outcome.Image);
        Assert.Equal(0, env.Captures);
    }

    [Fact]
    public async Task Liste_cherche_et_lit_dans_le_dossier()
    {
        using var root = new TempFolder();
        root.Write("maths/derivees.md", "La dérivée de x^2 est 2x. Théorème de Pythagore ailleurs.");
        root.Write("divers/vrac.txt", "notes en vrac : le théorème de Thalès se démontre ainsi");
        root.Write("histoire/1789.md", "Révolution française");
        var tools = Tools(root.Path, All);

        var list = await tools.CallAsync("lister_dossier", "{}", CancellationToken.None);
        Assert.Contains("maths/", list.Text);
        Assert.Contains("histoire/", list.Text);

        var found = await tools.CallAsync("chercher_dans_dossier", """{"requete":"thalès"}""", CancellationToken.None);
        Assert.Contains("divers/vrac.txt", found.Text);                                   // trouvé dans le CONTENU d'un fichier mal rangé
        var byName = await tools.CallAsync("chercher_dans_dossier", """{"requete":"1789"}""", CancellationToken.None);
        Assert.Contains("histoire/1789.md", byName.Text);                                 // trouvé dans le NOM

        var read = await tools.CallAsync("lire_fichier", """{"chemin":"maths/derivees.md"}""", CancellationToken.None);
        Assert.Contains("2x", read.Text);
    }

    [Fact]
    public async Task Lecture_hors_du_dossier_impossible()
    {
        using var root = new TempFolder();
        using var elsewhere = new TempFolder();
        var secret = elsewhere.Write("secret.txt", "x");
        var tools = Tools(root.Path, All);
        Assert.True((await tools.CallAsync("lire_fichier", """{"chemin":"../secret.txt"}""", CancellationToken.None)).IsError);
        Assert.True((await tools.CallAsync("lire_fichier", System.Text.Json.JsonSerializer.Serialize(new { chemin = secret }), CancellationToken.None)).IsError);
        Assert.True((await tools.CallAsync("lister_dossier", """{"chemin":".."}""", CancellationToken.None)).IsError);
    }

    [Fact]
    public async Task Gros_fichiers_pagines_formats_inconnus_expliques_images_jointes()
    {
        using var root = new TempFolder();
        root.Write("long.txt", new string('a', PhibyTools.PageChars + 500));
        root.Write("cours.pdf", "%PDF");
        File.WriteAllBytes(System.IO.Path.Combine(root.Path, "schema.png"), [1, 2, 3]);
        var tools = Tools(root.Path, All);

        var first = await tools.CallAsync("lire_fichier", """{"chemin":"long.txt"}""", CancellationToken.None);
        Assert.Contains($"debut={PhibyTools.PageChars}", first.Text);
        var second = await tools.CallAsync("lire_fichier", $$"""{"chemin":"long.txt","debut":{{PhibyTools.PageChars}}}""", CancellationToken.None);
        Assert.Equal(500, second.Text.Length);
        Assert.DoesNotContain("suite", second.Text);

        var pdf = await tools.CallAsync("lire_fichier", """{"chemin":"cours.pdf"}""", CancellationToken.None);
        Assert.False(pdf.IsError);
        Assert.Equal("application/pdf", pdf.Image!.MimeType); // joint tel quel : le modèle le lit

        root.Write("archive.zip", "PK");
        var zip = await tools.CallAsync("lire_fichier", """{"chemin":"archive.zip"}""", CancellationToken.None);
        Assert.True(zip.IsError);
        Assert.Contains("presse-papiers", zip.Text);

        var image = await tools.CallAsync("lire_fichier", """{"chemin":"schema.png"}""", CancellationToken.None);
        Assert.Equal("image/png", image.Image!.MimeType);
    }

    [Fact]
    public async Task Sans_dossier_choisi_le_dit()
    {
        var outcome = await Tools("", All).CallAsync("lister_dossier", "{}", CancellationToken.None);
        Assert.True(outcome.IsError);
        Assert.Contains("dossier de cours", outcome.Text);
    }

    [Fact]
    public void Les_outils_sont_en_lecture_seule()
    {
        var names = Tools("", All).Tools.Select(t => t.Name).ToArray();
        Assert.DoesNotContain(names, n => n.Contains("ecrire") || n.Contains("supprimer") || n.Contains("lancer") || n.Contains("cliquer") || n.Contains("taper"));
    }
}

public class PhibyPromptTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 17, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Entre_deux_par_defaut_guide_sauf_si_l_eleve_force()
    {
        var text = PhibyPrompt.Build(TeachingStyle.Balanced, new PhibyPermissions(), false, null, Now);
        Assert.Contains("étape par étape", text);
        Assert.Contains("force", text);
        Assert.Contains("donne-la tout de suite", text);
    }

    [Fact]
    public void Trois_methodes_distinctes()
    {
        var rules = new[] { TeachingStyle.Guide, TeachingStyle.Balanced, TeachingStyle.Direct }.Select(PhibyPrompt.StyleRules).ToArray();
        Assert.Equal(3, rules.Distinct().Count());
        Assert.Contains("Ne donne jamais la réponse finale", rules[0]);
        Assert.Contains("directement", rules[2]);
    }

    [Fact]
    public void Autorisations_annoncees_a_l_instant()
    {
        var none = PhibyPrompt.Build(TeachingStyle.Balanced, PhibyPermissions.None, false, null, Now);
        Assert.Contains("aucune", none);
        var all = PhibyPrompt.Build(TeachingStyle.Balanced, new PhibyPermissions(true, true, true, true), true, "Léa", Now, "Physique-Chimie");
        Assert.Contains("capture_ecran", all);
        Assert.Contains("lire_fichier", all);
        Assert.Contains("Léa", all);
        Assert.Contains("Physique-Chimie", all);
        Assert.Contains("mercredi 21 octobre 2026", all);
    }

    [Theory]
    [InlineData("read_class_course", true)]
    [InlineData("list_homework", true)]
    [InlineData("search_manual", true)]
    [InlineData("get_grades", true)]
    [InlineData("publish_session", false)]
    [InlineData("publish_exercise", false)]
    [InlineData("update_progression", false)]
    [InlineData("declare_exam", false)]
    [InlineData("create_session", false)]
    public void Phiby_ne_recoit_que_des_outils_de_lecture(string tool, bool allowed) =>
        Assert.Equal(allowed, PhibyPrompt.IsReadOnlyNemoTool(tool));
}

public class PhibyChatTests
{
    private sealed class EchoClient : ILlmClient
    {
        public bool Fail;
        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            if (Fail) throw new LlmException("réseau coupé");
            yield return new TextDelta("réponse");
            yield return new DoneEvent();
        }
    }

    [Fact]
    public async Task Echec_ne_laisse_pas_l_historique_a_moitie_ecrit()
    {
        var chat = new PhibyChat([]);
        var client = new EchoClient();
        await chat.AskAsync(client, new ModelEffort("m", "auto"), "s", "q1", _ => { }, CancellationToken.None);
        Assert.Equal(2, chat.History.Count);
        client.Fail = true;
        await Assert.ThrowsAsync<LlmException>(() => chat.AskAsync(client, new ModelEffort("m", "auto"), "s", "q2", _ => { }, CancellationToken.None));
        Assert.Equal(2, chat.History.Count); // q2 retirée : on peut la reposer
        client.Fail = false;
        await chat.AskAsync(client, new ModelEffort("m", "auto"), "s", "q2", _ => { }, CancellationToken.None);
        Assert.Equal(4, chat.History.Count);
    }

    [Fact]
    public void Seules_les_deux_dernieres_images_restent()
    {
        var history = new List<LlmMessage>();
        for (var i = 0; i < 4; i++) history.Add(LlmMessage.User([new TextPart($"q{i}"), new ImagePart("image/png", "AAA" + i)]));
        PhibyChat.Prune(history);
        Assert.Equal(2, history.SelectMany(m => m.Parts).OfType<ImagePart>().Count());
        Assert.IsType<ImagePart>(history[3].Parts[1]);
        Assert.IsType<TextPart>(history[0].Parts[1]);
    }

    [Fact]
    public void Historique_trop_long_perd_ses_plus_vieux_echanges_sans_couper_un_outil()
    {
        var history = new List<LlmMessage>
        {
            LlmMessage.User(new string('a', 100_000)),
            LlmMessage.Assistant([new ToolCallPart("c1", "x", "{}")]),
            LlmMessage.User([new ToolResultPart("c1", "x", new string('b', 100_000))]),
            LlmMessage.Assistant([new TextPart("ok")]),
            LlmMessage.User("question récente"),
            LlmMessage.Assistant([new TextPart("réponse")])
        };
        PhibyChat.Prune(history);
        Assert.Equal("question récente", ((TextPart)history[0].Parts[0]).Text); // on repart d'une vraie question, jamais d'un résultat d'outil
        Assert.Equal(2, history.Count);
    }
}

public class GatedToolSourceTests
{
    private sealed class Inner : IToolSource
    {
        public int Calls;
        public IReadOnlyList<LlmTool> Tools { get; } = [new LlmTool("read_class_course", "", """{"type":"object"}""")];
        public bool Owns(string toolName) => toolName == "read_class_course";
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) { Calls++; return Task.FromResult(new ToolOutcome("cours")); }
    }

    [Fact]
    public async Task Eteinte_n_expose_rien_et_refuse_les_appels_puis_se_rallume_a_chaud()
    {
        var on = false;
        var inner = new Inner();
        var gated = new GatedToolSource(inner, () => on);
        Assert.Empty(gated.Tools);
        var refused = await gated.CallAsync("read_class_course", "{}", CancellationToken.None);
        Assert.True(refused.IsError);
        Assert.Equal(0, inner.Calls);
        on = true;
        Assert.Single(gated.Tools);
        Assert.Equal("cours", (await gated.CallAsync("read_class_course", "{}", CancellationToken.None)).Text);
    }
}
