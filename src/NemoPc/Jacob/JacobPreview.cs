using System.Windows;
using Microsoft.Web.WebView2.Core;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework;
using NemoPc.Core.Layout;

namespace NemoPc.Jacob;

/// <summary>
/// Aperçu de développement (<c>--preview jacob</c>, build Debug seulement : voir DevFlags) : la VRAIE page de Jacob dans sa fenêtre, alimentée par le VRAI moteur mais avec des devoirs d'exemple, un
/// faux assistant aux réponses écrites d'avance et un faux hôte. Aucun serveur Nemo, aucun fournisseur d'IA, aucun bord réservé, aucun fichier de l'élève touché (dossier temporaire).
/// NEMO_PREVIEW_JACOB = quart (défaut) | moitie | atelier ; NEMO_PREVIEW_JACOB_TAB = liste | devoir | jacob ; NEMO_PREVIEW_JACOB_REVIEW=1 pour montrer une relecture ; --theme dark ; --shot fichier.png.
/// </summary>
internal static class JacobPreview
{
    private const string Sample = """
        {"homework":[
         {"date":"{D1}","matiere":"Maths","idDevoir":101,"text":"Dérivées de produits et de quotients : exercices 12 et 14 page 87. Détailler les calculs.","attachments":[{"name":"Fiche dérivées.pdf","sizeBytes":12000},{"name":"Manuel p. 87"}]},
         {"date":"{D3}","matiere":"Physique-Chimie","idDevoir":102,"text":"Rédiger le compte rendu du TP énergie mécanique : objectif, protocole, résultats (tableau et graphique), conclusion en 5 lignes.","attachments":["Données TP.xlsx"]},
         {"date":"{D2}","matiere":"Anglais","idDevoir":103,"isTest":true,"text":"Apprendre le vocabulaire « burger culture » pour le contrôle de vendredi."},
         {"date":"{D20}","matiere":"Histoire-Géo","idDevoir":104,"text":"Croquis de synthèse sur la France de 1830 à 1848."},
         {"date":"{D0}","matiere":"SVT","idDevoir":105,"done":true,"text":"Fiche sur les enzymes."}
        ]}
        """;

    public static async Task RunAsync(string? shotPath)
    {
        var mode = PanelModes.Parse(Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB")) ?? PanelMode.Quarter;
        var width = mode switch { PanelMode.Workshop => 1600, PanelMode.Half => 960, _ => 480 };
        var window = new JacobWindow();
        window.Show();
        await window.InitializeAsync();
        await window.Ready;
        // Une fenêtre ordinaire posée à gauche de l'écran principal : jamais de barre d'application, jamais au bord réservé.
        var scale = PhibyWindow.ScaleOf(System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0]);
        var rect = new PixelRect(40, 40, (int)(width * scale), (int)(940 * scale));
        window.Place(new PanelPlan(mode, "preview", rect, Reserve: false), activate: false);

        var today = DateOnly.FromDateTime(DateTime.Now);
        var json = Sample.Replace("{D0}", today.ToString("yyyy-MM-dd")).Replace("{D1}", today.AddDays(1).ToString("yyyy-MM-dd")).Replace("{D2}", today.AddDays(2).ToString("yyyy-MM-dd"))
            .Replace("{D3}", today.AddDays(3).ToString("yyyy-MM-dd")).Replace("{D20}", today.AddDays(20).ToString("yyyy-MM-dd"));
        var dir = Path.Combine(Path.GetTempPath(), "nemo-jacob-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new HomeworkStore(Path.Combine(dir, "jacob-devoirs.json"));
        var prefs = new JacobPrefs { Rights = new JacobRights(Screen: true, OpenFile: true, Courses: true) };
        var assistant = new PreviewAssistant();
        var engine = new JacobEngine(new HomeworkService(new PreviewSource(json), store), store, () => assistant, () => prefs, change => prefs = change(prefs).Normalized(), new PreviewHost(), () => DateTimeOffset.Now,
            (_, _, _, _) => Task.FromResult<string?>(null), () => [], () => "Léa", () => new JacobLayoutInfo(PanelModes.Id(mode), true, true, "Aperçu : le bord n'est pas réservé."), () => new JacobLook(Charte.IsDark, "#2563EB", !Motion.Enabled), () => "Ctrl+Alt+J");
        engine.Changed += () => window.Dispatcher.BeginInvoke(() => window.PushJson(JacobStateBuilder.Serialize(engine.BuildState())));
        engine.ChatChanged += _ => window.Dispatcher.BeginInvoke(() => window.PushJson(JacobStateBuilder.Serialize(engine.BuildState())));
        window.CommandReceived += command => _ = engine.HandleAsync(command);
        await engine.RefreshAsync(force: true);
        window.PushJson(JacobStateBuilder.Serialize(engine.BuildState()));

        if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB_REVIEW") == "1")
        {
            var first = engine.View().Entries.First(e => e.Item.Subject == "Maths").Item.Id;
            await engine.HandleAsync(new JacobCommand.Select(first));
            await engine.HandleAsync(new JacobCommand.PlanAsk(first));
            await engine.HandleAsync(new JacobCommand.Ladder(first, 0));
            await engine.HandleAsync(new JacobCommand.Review(first));
            for (var i = 0; i < 100 && engine.ReviewRunning(first); i++) await Task.Delay(50);
        }
        if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB_TAB") is { Length: > 0 } tab)
            await window.RunScriptAsync($"document.querySelector('[data-act=\"tab\"][data-t=\"{tab}\"]')?.click()");
        // Pour capturer un menu ou une section repliée : NEMO_PREVIEW_JACOB_CLICK = la valeur d'un data-act à cliquer (« menu », « more »).
        if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB_CLICK") is { Length: > 0 } act && act.All(char.IsAsciiLetter))
        {
            await Task.Delay(300);
            await window.RunScriptAsync($"document.querySelector('[data-act=\"{act}\"]')?.click()");
        }
        // Essai du VRAI placement (Debug seulement) : NEMO_PREVIEW_JACOB_DOCK=secondes → plan réel de PanelLayout, vraie réservation du bord (barre d'application), rapport des zones de travail
        // avant / pendant / après dans NEMO_PREVIEW_JACOB_REPORT et capture de l'écran principal dans NEMO_PREVIEW_JACOB_SCREEN ; le bord est TOUJOURS rendu à la fin (finally).
        if (int.TryParse(Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB_DOCK"), out var dockSeconds))
        {
            var report = new System.Text.StringBuilder();
            static string Areas() => string.Join(" | ", System.Windows.Forms.Screen.AllScreens.Select(s => $"{s.DeviceName} écran={s.Bounds} travail={s.WorkingArea}{(s.Primary ? " (principal)" : "")}"));
            report.AppendLine("avant   : " + Areas());
            try
            {
                var screens = JacobScreens.Current(null);
                var plan = PanelLayout.Plan(screens, mode, null);
                report.AppendLine("plan    : " + (plan is null ? "aucun" : $"{plan.Mode} écran={plan.ScreenId} rect={plan.Rect} réserve={plan.Reserve}"));
                if (plan is not null)
                {
                    window.Place(plan, activate: false);
                    await Task.Delay(1500);
                    report.AppendLine("pendant : " + Areas());
                    report.AppendLine($"fenêtre : réservé={window.Reserved?.ToString() ?? "non"} réserve={window.Reserving}");
                    if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB_SCREEN") is { Length: > 0 } screenPath)
                    {
                        var b = (System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0]).Bounds;
                        using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, System.Drawing.Point.Empty, b.Size);
                        bmp.Save(screenPath, System.Drawing.Imaging.ImageFormat.Png);
                        report.AppendLine("capture : " + screenPath);
                    }
                    await Task.Delay(Math.Max(0, dockSeconds) * 1000);
                }
            }
            finally
            {
                window.HideAndRelease();
                await Task.Delay(800);
                report.AppendLine("après   : " + Areas());
                if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_JACOB_REPORT") is { Length: > 0 } reportPath) File.WriteAllText(reportPath, report.ToString());
                Application.Current.Shutdown();
            }
            return;
        }
        if (shotPath is null) return;

        await Task.Delay(900);
        await window.CaptureAsync(shotPath);
        Log.Info("Capture de l'aperçu de Jacob écrite : " + shotPath);
        Application.Current.Shutdown();
    }

    private sealed class PreviewSource(string json) : IHomeworkSource
    {
        public Task<string> ReadHomeworkAsync(CancellationToken ct) => Task.FromResult(json);
    }

    private sealed class PreviewHost : IJacobHost
    {
        public bool IsLocked => false;
        public bool WindowFocused => true;
        public void NotifyReview(ReviewNotice.Message message, string taskId) { }
        public void FocusReview(string taskId) { }
    }

    private sealed class PreviewAssistant : IJacobAssistant
    {
        public AssistantStatus Status() => new("native", "Phiby · OpenAI (aperçu)", AssistantKind.Native, true, null);

        public Task AskAsync(JacobAsk ask, Action<AgentEvent> report, CancellationToken ct)
        {
            report(new AgentToolStarted("lire_fichier_ouvert", "{}"));
            report(new AgentText("Regarde la fonction de l'exercice 12 : est-ce un produit $u \\times v$ ? Quels sont $u$ et $v$ ?\n\nÉcris-les avant de **dériver**."));
            return Task.CompletedTask;
        }

        public Task<string> CompleteAsync(string system, string question, CancellationToken ct) =>
            Task.FromResult("""{"steps":[{"label":"Relire la dérivée d'un produit","minutes":5},{"label":"Exercice 12 (a, b, c)","minutes":12},{"label":"Exercice 14","minutes":13}]}""");

        public Task<ReviewOutcome> ReviewAsync(ReviewRequest request, Action<string>? progress, CancellationToken ct)
        {
            var sources = new[] { new ReviewSource("devoir", "Consigne EcoleDirecte", "read", request.Item.Subject), new ReviewSource("fichier", "Fichier ouvert", "read", "Exercices p87.docx"), new ReviewSource("ecran", "Écran", "read"), new ReviewSource("dossier", "Cours et manuel de référence", "denied") };
            var parse = ReviewParser.Parse("""
                {"criteria":["Exercice 12","Exercice 14"],"remarks":[
                 {"kind":"fix","where":"Exercice 12 b) · ligne 3","quote":"f′(x) = u′v − uv′","why":"C'est la formule d'un quotient ; pour un produit, le signe est « + ».","hint":"Reprends la règle du produit."},
                 {"kind":"imp","where":"Exercice 14","why":"Les calculs sont justes mais non détaillés comme demandé.","hint":"Écris u, v, u′, v′ avant d'assembler."},
                 {"kind":"good","where":"Exercice 12 a)","why":"Résultat juste et rédigé."}]}
                """, sources, "OpenAI (aperçu)", DateTimeOffset.Now);
            return Task.FromResult(new ReviewOutcome(parse.Result, null, null, "OpenAI (aperçu)"));
        }

        public void ResetConversation(string taskId) { }
    }
}
