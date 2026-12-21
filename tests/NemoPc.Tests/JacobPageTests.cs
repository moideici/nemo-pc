using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NemoPc.Core.Homework;

namespace NemoPc.Tests;

/// <summary>
/// Contrats entre la page de Jacob (Assets/Jacob, HTML/CSS/JS), la fenêtre WPF (hors du projet de tests) et le pont de NemoPc.Core : vérifiés sur les SOURCES, sans fenêtre ni WebView2.
/// </summary>
public class JacobPageTests
{
    private static string Read(string relative) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", relative.Replace('/', Path.DirectorySeparatorChar)));

    private static readonly string Js = Read("Assets/Jacob/jacob.js");
    private static readonly string Html = Read("Assets/Jacob/index.html");

    [Fact]
    public void La_page_n_envoie_que_des_messages_de_la_liste_blanche_du_pont()
    {
        var sent = Regex.Matches(Js, @"send\(""(\w+)""").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(sent);
        Assert.All(sent, type => Assert.Contains(type, JacobBridge.PageTypes));
        // Et le pont accepte chacun, avec des champs plausibles : aucun message de la page ne serait refusé par C#.
        var samples = new Dictionary<string, string>
        {
            ["select"] = """{"id":"a|b|1"}""", ["layout"] = """{"mode":"atelier"}""", ["status"] = """{"id":"a","status":"done"}""", ["stepToggle"] = """{"id":"a","index":0}""",
            ["stepAdd"] = """{"id":"a","label":"Relire","minutes":10}""", ["stepRemove"] = """{"id":"a","index":0}""", ["stepRename"] = """{"id":"a","index":0,"label":"Relire"}""", ["planAsk"] = """{"id":"a"}""",
            ["ladder"] = """{"id":"a","level":2}""", ["tried"] = """{"id":"a","value":true}""", ["attempt"] = """{"id":"a","text":"Mon essai"}""", ["resume"] = """{"id":"a"}""", ["chat"] = """{"id":"a","text":"Bonjour"}""", ["finish"] = """{"id":"a"}""", ["review"] = """{"id":"a"}""",
            ["resolve"] = """{"id":"a","index":1,"value":true}""", ["submit"] = """{"id":"a"}""", ["blocked"] = """{"id":"a"}""", ["right"] = """{"key":"screen","value":true}""", ["autoReview"] = """{"value":false}""",
            ["focus"] = """{"id":"a","seconds":60}""", ["move"] = """{"id":"a","dir":-1}""", ["openReview"] = """{"id":"a"}""", ["link"] = """{"url":"https://example.org"}""",
            ["assistant"] = """{"id":"claude-site"}"""
        };
        foreach (var type in JacobBridge.PageTypes)
        {
            var body = samples.TryGetValue(type, out var fields) ? fields.TrimStart('{').TrimEnd('}') : "";
            var json = "{\"v\":1,\"type\":\"" + type + "\"" + (body.Length > 0 ? "," + body : "") + "}";
            Assert.NotNull(JacobBridge.Parse(json));
        }
    }

    [Fact]
    public void La_page_ne_parle_a_aucun_reseau_et_n_execute_rien_venu_d_ailleurs()
    {
        Assert.Contains("Content-Security-Policy", Html);
        Assert.Contains("default-src 'none'", Html);
        Assert.Contains("connect-src 'none'", Html);
        Assert.Contains("script-src 'self'", Html);
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", Html); // aucun script en ligne
        Assert.DoesNotMatch(@"https?://", Js); // aucune adresse distante dans le script
        foreach (var banned in new[] { "fetch(", "XMLHttpRequest", "WebSocket", "eval(", "new Function", "document.write", "localStorage", "sessionStorage" })
            Assert.DoesNotContain(banned, Js);
        Assert.Contains("html: false", Js); // le Markdown des réponses de l'IA n'accepte pas de HTML brut
    }

    [Fact]
    public void Tout_texte_recu_est_echappe_avant_d_etre_mis_dans_la_page()
    {
        // Les valeurs de C# (consigne du prof, remarques, noms de fichiers, réponses de l'IA) ne passent jamais telles quelles dans innerHTML : esc(…) ou renderMarkdown(…).
        Assert.Contains("const esc = (t) =>", Js);
        foreach (var field in new[] { "h.text", "h.title", "x.why", "x.hint", "x.quote", "x.where", "a.label", "a.reason", "s.label", "s.detail", "g.label", "m.text", "r.message", "st.notice", "st.list.error", "j.text" })
            Assert.DoesNotMatch(@"\+\s*" + Regex.Escape(field) + @"\s*\+", Js); // jamais « + champ + » sans esc(…)
    }

    [Fact]
    public void Aucune_donnee_de_devoir_n_est_ecrite_en_dur_dans_la_page()
    {
        foreach (var sample in new[] { "Dérivées", "Exercices 12", "EcoleDirecte à 17", "Compte rendu", "burger", "croquis", "Princesse" })
            Assert.DoesNotContain(sample, Js, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DEMO", Js);
    }

    [Fact]
    public void Le_contexte_la_prochaine_etape_et_l_arret_sont_accessibles_sans_annonces_a_chaque_fragment()
    {
        Assert.DoesNotContain("Devoir choisi : ", Js);
        Assert.DoesNotContain("Lis la consigne, puis demande un indice", Js);
        Assert.Contains("Prochaine étape : ", Js);
        Assert.Contains("h.steps.find", Js);
        Assert.Contains("data-act=\"choose\"", Js);
        Assert.Contains("data-act=\"stop\"", Js);
        Assert.Contains("aria-current=", Js);
        Assert.Contains("id=\"work-heading\" tabindex=\"-1\"", Js);
        Assert.Contains("id=\"chat-status\" class=\"sr-only\" role=\"status\"", Js);
        Assert.DoesNotContain("id=\"msgs\" aria-live=", Js);
        Assert.Contains("S.drafts[S.draftId]", Js);
        Assert.Contains("st.busy.chatTaskId", Js);
    }

    [Fact]
    public void La_page_respecte_le_mode_reduire_les_animations()
    {
        Assert.Contains("body.classList.toggle(\"calm\"", Js);
        Assert.Contains(".calm *", Read("Assets/Jacob/jacob.css"));
        Assert.Contains("prefers-reduced-motion", Read("Assets/Jacob/jacob.css"));
    }

    [Fact]
    public void La_fenetre_ne_vole_jamais_le_focus_et_n_ecoute_que_sa_propre_page()
    {
        var src = Read("Jacob/JacobWindow.cs");
        Assert.Contains("ShowActivated = false;", src);
        Assert.Contains("SWP_NOACTIVATE", src);
        // Seul Place(activate: true) active la fenêtre : un geste de l'élève (raccourci, bouton, notification cliquée).
        Assert.Equal(1, src.Split("Activate();").Length - 1);
        Assert.Contains("if (activate)", src);
        // Les messages d'une autre origine sont ignorés, les liens http(s) seulement, et rien n'est écrit dans le journal du message.
        Assert.Contains("PageHost", src);
        Assert.Contains("JacobBridge.IsSafeLink", src);
        Assert.Contains("SetWindowDisplayAffinity", src); // exclue des captures d'écran envoyées au modèle
        Assert.DoesNotContain("Log.Info(raw", src);
        Assert.DoesNotContain("Log.Warn(raw", src);
        Assert.Contains("_bar.Release()", src); // le bord réservé est rendu au masquage
    }

    [Fact]
    public void Jacob_limite_les_ecritures_a_l_outil_texte_confirme_sans_pilotage_du_PC()
    {
        var controller = Read("Jacob/JacobController.cs");
        Assert.Contains("IPhibyApprover", controller);
        Assert.Contains("AppPaths.PhibyBackups", controller);
        Assert.DoesNotContain("WindowsInputControl", controller);
        Assert.DoesNotContain("IPhibyControl", controller);
        Assert.Contains("Rights.Edit", Read("Jacob/JacobSettingsUi.cs"));
        var assistant = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc.Core", "Homework", "JacobAssistant.cs"));
        Assert.DoesNotContain("control:", assistant);
        Assert.Contains("approver:", assistant);
    }

    [Fact]
    public void Jacob_se_retire_pendant_un_verrou_et_ne_notifie_jamais_pendant_un_verrou()
    {
        var src = Read("Jacob/JacobController.cs");
        Assert.Contains("_isLocked()", src);
        Assert.Contains("Pas pendant une séance verrouillée", src);
        Assert.Contains("HideAndRelease()", src);
        Assert.Contains("_engine.CancelAll(); // pas d'IA pendant un verrou", src);
        // Le raccourci de Jacob ne peut pas être celui de Phiby.
        Assert.Contains("est le même que celui de Phiby", src);
    }

    [Fact]
    public void L_outil_serveur_appele_pour_je_suis_bloque_est_celui_de_nemo_https_et_n_est_jamais_donne_au_modele()
    {
        var controller = Read("Jacob/JacobController.cs");
        Assert.Contains("\"devoirs_pistes_revision\"", controller);
        Assert.Contains("[\"subject\"]", controller);
        Assert.Contains("[\"notion\"]", controller);
        // Le modèle ne voit que les outils de lecture : l'outil d'écriture n'est appelé que par le code de Jacob.
        Assert.False(NemoPc.Core.Ai.PhibyPrompt.IsReadOnlyNemoTool("devoirs_pistes_revision"));
        Assert.True(NemoPc.Core.Ai.PhibyPrompt.IsReadOnlyNemoTool("list_homework"));
        var assistant = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc.Core", "Homework", "JacobAssistant.cs"));
        Assert.Contains("PhibyPrompt.IsReadOnlyNemoTool", assistant);
    }

    [Fact]
    public void Le_projet_embarque_la_page_et_les_fichiers_de_rendu_de_Phiby_sans_les_dupliquer()
    {
        var csproj = Read("NemoPc.csproj");
        Assert.Contains(@"Assets\Jacob\**\*", csproj);
        Assert.Contains(@"Link=""Assets\Jacob\vendor\markdown-katex.js""", csproj);
        Assert.Contains(@"Link=""Assets\Jacob\vendor\katex.min.css""", csproj);
        Assert.False(Directory.Exists(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", "Assets", "Jacob", "vendor")), "les fichiers de rendu sont ceux de Phiby, copiés à la construction");
        Assert.Contains("vendor/markdown-katex.js", Html);
    }
}
