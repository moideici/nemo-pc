using NemoPc.Core.Ai;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NemoPc.Locking;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Mode « aperçu » (développement) : affiche une fenêtre à la charte, SANS verrou ni effet de bord, et peut en écrire une
/// capture PNG puis quitter. --preview settings|resume|confirm|cover|lockbar|home|tray  [--theme dark|light]  [--shot fichier.png]
/// </summary>
internal static class UiPreview
{
    public static async Task RunAsync(string name, string? shotPath)
    {
        // NEMO_PREVIEW_THEME=neon : montre l'aperçu avec un thème d'écran (voir NativeThemes) ; NEMO_PREVIEW_STREAK=30 : série de jours simulée.
        if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_THEME") is { Length: > 0 } themeId) Charte.ApplyTheme(NemoPc.Core.Startup.NativeThemes.ById(themeId));
        // NEMO_PREVIEW_TODAY=2026-12-24 : simule la date (fête en cours) ; NEMO_PREVIEW_DECOR=14,3 : progression du décor (bonnes réponses, exercices) pour cette fête.
        if (DateOnly.TryParse(Environment.GetEnvironmentVariable("NEMO_PREVIEW_TODAY"), out var fakeToday))
        {
            AppThemes.Today = () => fakeToday;
            if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_DECOR")?.Split(',') is [var a, var e] && int.TryParse(a, out var answers) && int.TryParse(e, out var exercises) && AppThemes.ActiveFestive is { } festive)
                LocalPrefs.Update(p => p with { Decor = new Dictionary<string, NemoPc.Core.Startup.DecorProgress> { [NemoPc.Core.Startup.DecorProgress.Key(festive.Id, fakeToday.Year)] = new(answers, exercises) } });
        }
        if (name == "tray")
        {
            await ShowTrayMenuAsync(shotPath);
            return;
        }
        if (name == "phibyplace")
        {
            await RunPhibyPlacementAsync();
            return;
        }
        if (name == "phibyweb")
        {
            await RunPhibyWebAsync(shotPath);
            return;
        }
        if (name == "jacob")
        {
            await Jacob.JacobPreview.RunAsync(shotPath);
            return;
        }
        if (name == "phiby")
        {
            await RunPhibyAsync(shotPath);
            return;
        }
        Window window = name switch
        {
            "settings" => new SettingsWindow(new NemoPc.Core.Storage.AppConfig("https://nemo.moidei.ci", "nm_demo_token")),
            "resume" => new ResumeChoiceWindow("Ta séance de révision (17:25)"),
            "cover" => new CoverWindow(Forms.Screen.PrimaryScreen!),
            "lockbar" => BuildLockBar(),
            "fin" => BuildEnd(),
            "generation" => BuildGeneration(),
            "home" => BuildHome(),
            "splash" => new SplashWindow(),
            "overlay" => BuildOverlay(),
            "intro" => SessionIntroWindow.ForPreview(full: false),
            "introfull" => SessionIntroWindow.ForPreview(full: true),
            "toast" => FocusToast.ForPreview(school: true, ending: false),
            "toastend" => FocusToast.ForPreview(school: false, ending: true),
            "apparence" => BuildPage("Aperçu — apparence", AppearanceSettingsUi.Build(() => { })),
            "blocage" => BuildPage("Aperçu — blocage des séances", HomeWindow.SessionLockPanel(() => Environment.GetEnvironmentVariable("NEMO_PREVIEW_LOCK") == "on", _ => Task.FromResult<(bool, string?)>((true, null)))),
            "phibypage" => BuildPage("Aperçu — page Phiby", AiSettingsUi.PhibyPage(() => { }, () => { })),
            "ia" => BuildPage("Aperçu — réglages IA", BuildIaSettings()),
            "migration" => new MigrationWindow(),
            _ => BuildConfirm()
        };
        if (window is CoverWindow)
        {
            // Aperçu en fenêtre ordinaire : le vrai recouvrement est sans bordure, toujours au premier plan et plein écran.
            window.Topmost = false;
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            window.Width = 1100;
            window.Height = 650;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Closing += (_, e) => e.Cancel = false;
            ((CoverWindow)window).AllowClose = true;
            ((CoverWindow)window).ApplyState("Maths", "Second degré", 5, 1, 4);
        }
        window.Show();
        if (shotPath is null) return;

        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        // NEMO_PREVIEW_DELAY=1400 : capture une animation à mi-course (démarrage, départ de session, mode concentration).
        await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("NEMO_PREVIEW_DELAY"), out var delay) ? delay : 500);
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var w = (int)Math.Ceiling(root.ActualWidth);
        var h = (int)Math.Ceiling(root.ActualHeight);
        var bmp = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
        bg.Transform = new ScaleTransform(2, 2);
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(shotPath)) enc.Save(fs);
        Log.Info("Capture d'aperçu écrite : " + shotPath);
        Application.Current.Shutdown();
    }

    /// <summary>L'accueil « Mon espace » avec des chiffres d'exemple (aucun serveur, aucun effet de bord).</summary>
    private static Window BuildHome()
    {
        var today = DateTime.Today;
        var activity = Enumerable.Range(0, 14).Select(i => new NemoPc.Core.Api.ActivityDay(today.AddDays(i - 13).ToString("yyyy-MM-dd"), new[] { 0, 1, 0, 0, 2, 1, 1, 0, 3, 1, 1, 2, 1, 2 }[i])).ToList();
        var demo = new NemoPc.Core.Api.Overview(
            "Léa", new NemoPc.Core.Api.WeekSummary(8, 38, 0.74, 0.62, 15, 7, "Maths", "SVT", null), 8, activity,
            [
                new("Maths", 4, 0.8, "up", [0.4, 0.6, 0.8], 4, DateTimeOffset.Now.ToString("o")),
                new("Français", 1, 0.5, "down", [0.7, 0.5], 2, DateTimeOffset.Now.AddDays(-1).ToString("o")),
                new("SVT", 2, 0.2, "down", [0.4, 0.2], 3, DateTimeOffset.Now.AddDays(-2).ToString("o")),
                new("Histoire-Géo", 3, 1.0, "new", [1.0], 1, DateTimeOffset.Now.AddDays(-5).ToString("o")),
                new("Anglais", 0, null, "none", [], 0, null)
            ],
            5, new NemoPc.Core.Api.NextSession(DateTimeOffset.Now.AddMinutes(95), DateTimeOffset.Now.AddMinutes(120), "17:00", "17:25", 25, "Maths", false),
            new NemoPc.Core.Api.NextExam("SVT", "2026-10-22", 7, "dans 7 jours", true), []);
        var dashboard = new HomeDashboard(demo, new HomeActions((_, _, _) => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, () => { }, _ => { }, _ => { }, OpenJacob: () => { }), new HomeState(), () => "Prochaine séance", () => false,
            [new NemoPc.Core.Api.TaughtItem("Maths", DateTime.Today.ToString("yyyy-MM-dd"), true, "Le discriminant : exercices 12 à 15 p.84"), new NemoPc.Core.Api.TaughtItem("SVT", DateTime.Today.ToString("yyyy-MM-dd"), true, "Les enzymes digestives")]);
        var w = new Window { Title = "Aperçu — accueil", Width = 1000, Height = 1500, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Charte.StyleWindow(w);
        w.Background = Charte.PageBrush;
        var scroll = new ScrollViewer { Content = new Border { Padding = new Thickness(28, 24, 28, 24), Child = dashboard.Build() }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // NEMO_PREVIEW_SCROLL=900 : montre le bas de l'accueil dans la capture.
        if (double.TryParse(Environment.GetEnvironmentVariable("NEMO_PREVIEW_SCROLL"), out var offset)) w.Loaded += (_, _) => scroll.ScrollToVerticalOffset(offset);
        w.Content = scroll;
        return w;
    }

    /// <summary>Ouvre le panneau sur CHAQUE écran et vérifie qu'il y tient (position, largeur, hauteur) : un rapport dans le journal, aucun effet de bord.</summary>
    private static async Task RunPhibyPlacementAsync()
    {
        var w = new PhibyWindow { ShowActivated = false };
        w.Show();
        await w.InitializeAsync();
        await w.Ready;
        foreach (var screen in Forms.Screen.AllScreens)
        {
            await w.PlaceOnAsync(screen);
            await Task.Delay(700);
            var r = w.ActualRect();
            var work = screen.WorkingArea;
            var inside = r.Left >= work.Left && r.Right <= work.Right && r.Top >= work.Top && r.Bottom <= work.Bottom;
            Log.Info($"PLACEMENT écran {screen.DeviceName} zone utile {work.Left},{work.Top} {work.Width}x{work.Height} → fenêtre {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top} ({(double)(r.Right - r.Left) / work.Width:P0} de la largeur) : {(inside ? "DANS l'écran" : "DÉPASSE")}");
        }
        Application.Current.Shutdown();
    }

    /// <summary>Le panneau Phiby avec une conversation d'exemple (aucun fournisseur appelé) : la page est capturée par WebView2, pas par WPF.</summary>
    private static async Task RunPhibyAsync(string? shotPath)
    {
        var w = new PhibyWindow { Width = 420, Height = 940, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowActivated = false };
        w.Show();
        await w.InitializeAsync();
        await w.Ready;
        w.PushInit(new NemoPc.Core.Ai.PhibyPrefs { Permissions = new NemoPc.Core.Ai.PhibyPermissions(true, true, false, true) }.Normalized(), "Ctrl+Alt+P");
        await Task.Delay(500);
        if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_EMPTY") != "1")
        {
            await w.RunScriptAsync("window.__phibyDebug.addUser(" + System.Text.Json.JsonSerializer.Serialize("Je n'arrive pas à résoudre x² - 5x + 6 = 0, tu peux m'aider ?") + ")");
            w.BeginAssistant();
            w.AppendAssistant("""
                Bien sûr ! C'est une équation du **second degré**. On repère $a$, $b$ et $c$ :

                - $a = 1$
                - $b = -5$
                - $c = 6$

                Le discriminant vaut :

                $$\Delta = b^2 - 4ac = (-5)^2 - 4 \times 1 \times 6$$

                | Cas | Solutions |
                |---|---|
                | $\Delta > 0$ | deux solutions |
                | $\Delta = 0$ | une solution |

                > À toi : calcule $\Delta$ et dis-moi ce que tu trouves.

                ```python
                d = b**2 - 4*a*c
                ```
                """);
            w.EndAssistant();
            await w.RunScriptAsync("window.__phibyDebug.addUser(" + System.Text.Json.JsonSerializer.Serialize("Δ = 25 - 24 = 1") + ")");
            w.BeginAssistant();
            w.AppendAssistant("Exactement. Comme $\\Delta > 0$, il y a **deux solutions**. Quelle formule te donne la première ?");
            w.SetActivity("Phiby regarde ton écran…");
        }
        var subject = Environment.GetEnvironmentVariable("NEMO_PREVIEW_SUBJECT");
        if (!string.IsNullOrEmpty(subject)) await w.RunScriptAsync("window.__phibyDebug.setSubject(" + System.Text.Json.JsonSerializer.Serialize(subject) + ")");
        w.PushOpenDocument(new NemoPc.Core.Ai.OpenDocument("Devoir-suites.docx", "", "Word"));
        w.PushExtraFolder(Environment.GetEnvironmentVariable("NEMO_PREVIEW_EXTRA"));
        var testMode = Environment.GetEnvironmentVariable("NEMO_PREVIEW_TEST");
        if (!string.IsNullOrEmpty(testMode))
        {
            if (testMode != "config") w.Width = 760;
            await Task.Delay(300);
            await w.RunScriptAsync("window.__phibyDebug.runCommand('teste-moi')");
            if (testMode != "config")
            {
                await w.RunScriptAsync("window.__phibyDebug.click('t-go')");
                await w.RunScriptAsync("""
                    window.__phibyDebug.handle({ type: "testQuestions", title: "Énergie cinétique", questions: [
                      { kind: "qcm", prompt: "Quelle est l'expression de l'énergie cinétique ?", data: [], choices: ["½ m v²", "m v", "m g h", "m / v"], unit: "", unitChoices: [] },
                      { kind: "numeric", prompt: "Un chariot roule sans frottements. Calcule son énergie cinétique.", data: ["m = 1,2 kg", "v = 3 m/s"], choices: [], unit: "", unitChoices: ["J", "kJ", "W", "N"] },
                      { kind: "open", prompt: "Énonce le théorème de l'énergie cinétique.", data: [], choices: [], unit: "", unitChoices: [] },
                      { kind: "qcm", prompt: "Si la vitesse double, l'énergie cinétique…", data: [], choices: ["double", "est multipliée par 4", "ne change pas"], unit: "", unitChoices: [] }] });
                    """);
                await Task.Delay(300);
                await w.RunScriptAsync("document.querySelectorAll('.opt-q')[0].click(); document.querySelector('.tvalid').click();");
                await w.RunScriptAsync("window.__phibyDebug.handle({ type: 'testResult', index: 0, ok: true, correct: '½ m v²', comment: 'Définition du cours.' })");
                await w.RunScriptAsync("document.querySelector('#t-answer .tvalid').click()");
                await Task.Delay(300);
                await w.RunScriptAsync("document.querySelector('.tfield input').value = '5,4'; document.querySelector('.tfield input').dispatchEvent(new Event('input')); var u=document.querySelector('.tfield select'); u.value='kJ'; u.dispatchEvent(new Event('change')); document.querySelector('.tvalid').click();");
                await w.RunScriptAsync("window.__phibyDebug.handle({ type: 'testResult', index: 1, ok: false, correct: '5,4 J', comment: 'Bonne valeur, mais pas la bonne unité.' })");
                if (testMode == "report")
                {
                    await w.RunScriptAsync("document.getElementById('t-quit').click()");
                }
                else
                {
                    await w.RunScriptAsync("window.__phibyDebug.addUser('/indice'); document.getElementById('t-streak')");
                    w.BeginAssistant();
                    w.AppendAssistant("Pense à ce que tu as converti : l'énergie s'exprime en **joules** quand m est en kg et v en m/s.");
                    w.EndAssistant();
                }
            }
        }
        await Task.Delay(300); // les messages vers la page arrivent après le script qui suit : on leur laisse le temps
        switch (Environment.GetEnvironmentVariable("NEMO_PREVIEW_MENU"))
        {
            case "plus": await w.RunScriptAsync("document.getElementById('btn-plus').click()"); break;
            case "slash": await w.RunScriptAsync("(function(){var i=document.getElementById('input');i.value='/';i.dispatchEvent(new Event('input'));})()"); break;
            case "subject": await w.RunScriptAsync("document.getElementById('subject-btn').click()"); break;
            case "model": await w.RunScriptAsync("document.getElementById('sel-model').click()"); break;
            case "steps":
                await w.RunScriptAsync("(function(){var h=window.__phibyDebug.handle;h({type:'step',id:1,label:'Lit le fichier',detail:'maths/suites.md',kind:'read'});h({type:'stepDone',id:1,ok:true});h({type:'step',id:2,label:'Regarde ecran',detail:'',kind:'screen'});h({type:'stepDone',id:2,ok:true});h({type:'step',id:3,label:'Édite le fichier',detail:'maths/suites.md',kind:'edit'});h({type:'stepDone',id:3,ok:true});h({type:'step',id:4,label:'Contrôle le PC',detail:'3/7 · Ctrl+S',kind:'control'});h({type:'working',kind:'control'});document.getElementById('chat').scrollTop=1e6;})()");
                break;
            case "approve": Log.Info("APPROVE " + await w.RunScriptAsync("(function(){try{window.__phibyDebug.handle({ type: 'approve', id: 'x1', path: 'maths/suites.md', kind: 'Remplacer un passage', preview: 'Avant : 3. Apres : 2.' });return document.querySelectorAll('.approval').length}catch(e){return String(e)}})()")); break;
        }
        await Task.Delay(900);
        if (shotPath is null) return;
        await w.CaptureAsync(shotPath);
        Log.Info("Capture d'aperçu écrite : " + shotPath);
        Application.Current.Shutdown();
    }

    /// <summary>
    /// La visionneuse web de Phiby, pilotée comme le ferait l'agent : ouvrir une page publique, la lire (texte et éléments numérotés), écrire dans sa recherche
    /// sans valider, montrer le bandeau et le journal. NEMO_PREVIEW_SEARCH=1 : lance aussi une recherche et note le nombre de résultats lus. Profil privé, rien de gardé.
    /// </summary>
    private static async Task RunPhibyWebAsync(string? shotPath)
    {
        var log = new NemoPc.Core.Ai.WebVisitLog();
        var browser = new PhibyBrowserWindow(log, () => NemoPc.Core.Ai.WebContext.Free, () => null) { Topmost = true, AllowClose = true };
        var ct = CancellationToken.None;
        try
        {
            if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_SEARCH") == "1")
            {
                var results = NemoPc.Core.Ai.WebSearch.ResultsUrl("atome définition", null);
                var nav = await browser.NavigateAsync(new Uri(results), ct);
                var hits = NemoPc.Core.Ai.WebSearch.Clean(await browser.ReadSearchResultsAsync(ct), nav.Url, NemoPc.Core.Ai.WebContext.Free);
                Log.Info($"PHIBYWEB recherche ok={nav.Ok} {nav.Message} résultats={hits.Count} premier={(hits.Count > 0 ? hits[0].Url : "-")}");
            }
            var page = await browser.NavigateAsync(new Uri(Environment.GetEnvironmentVariable("NEMO_PREVIEW_URL") ?? "https://fr.wikipedia.org/wiki/Atome"), ct);
            Log.Info($"PHIBYWEB ouverture ok={page.Ok} titre={page.Title} {page.Message}");
            var read = await browser.ReadAsync(true, ct);
            Log.Info($"PHIBYWEB lecture : {read.Text.Length} caractères, {read.Elements.Count} éléments ; début : {NemoPc.Core.Ai.WebData.OneLine(read.Text, 160)}");
            foreach (var e in read.Elements.Take(12)) Log.Info("PHIBYWEB " + NemoPc.Core.Ai.PhibyWebTools.ElementLine(e));
            var field = read.Elements.FirstOrDefault(e => e.Tag == "input" && e.Type is "search" or "text" && NemoPc.Core.Ai.WebElementPolicy.WhyNotType(e, "Thalès") is null);
            if (field is not null) Log.Info("PHIBYWEB saisie : " + (await browser.TypeAsync(field.Id, "Thalès", false, ct)).Message);
            Log.Info("PHIBYWEB défilement : " + (await browser.ScrollAsync(true, ct)).Message);
            var link = read.Elements.FirstOrDefault(e => e.Tag == "a" && e.Href.Contains("/wiki/", StringComparison.Ordinal) && !e.Href.Contains("Atome", StringComparison.Ordinal) && e.Label.Length > 4);
            if (link is not null)
            {
                var click = await browser.ClickAsync(link.Id, ct);
                Log.Info($"PHIBYWEB clic sur « {link.Label} » : {click.Message} → {browser.CurrentUrl}");
                Log.Info("PHIBYWEB retour : " + (await browser.BackAsync(ct)).Url);
            }
            var blocked = await browser.NavigateAsync(new Uri("http://192.168.1.1/"), ct);
            Log.Info($"PHIBYWEB réseau local : ok={blocked.Ok} {blocked.Message}");
        }
        catch (Exception ex)
        {
            Log.Error("PHIBYWEB échec", ex);
        }
        browser.SetActing(true);
        browser.ShowJournalForPreview();
        await Task.Delay(1200);
        if (shotPath is not null)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(browser).Handle;
            NativeMethods.GetWindowRect(handle, out var r);
            using var bmp = new System.Drawing.Bitmap(r.Right - r.Left, r.Bottom - r.Top);
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
            bmp.Save(shotPath, System.Drawing.Imaging.ImageFormat.Png);
            Log.Info("Capture d'aperçu écrite : " + shotPath);
            browser.Close();
            Application.Current.Shutdown();
        }
    }

    /// <summary>La bande « Phiby contrôle ton PC » en direct : un clic, un raccourci, du texte (aperçu seulement).</summary>
    private static Window BuildOverlay()
    {
        var bounds = Forms.Screen.PrimaryScreen!.Bounds;
        var overlay = new ControlOverlay(new NemoPc.Core.Ai.CaptureGeometry(bounds.Left, bounds.Top, bounds.Width, bounds.Height, 1.0));
        overlay.Loaded += async (_, _) =>
        {
            try { await Task.Delay(1); } catch { }
            Log.Info("OVERLAY chargé");
            overlay.Open();
            var r = new NemoPc.Core.Ai.CaptureGeometry(0, 0, 1, 1, 1);
            Log.Info("OVERLAY ouvert " + overlay.IsVisible + " " + overlay.ActualWidth + "x" + overlay.ActualHeight + " opacité " + overlay.Opacity);
            await Task.Delay(300);
            overlay.Show(new NemoPc.Core.Ai.ControlAction("click", bounds.Width / 2, bounds.Height / 2), 1, 3);
            await Task.Delay(900);
            overlay.Show(new NemoPc.Core.Ai.ControlAction("type", Text: "Bonjour Phiby"), 2, 3);
            await Task.Delay(900);
            overlay.Show(new NemoPc.Core.Ai.ControlAction("key", Keys: "ctrl+shift+s"), 3, 3);
        };
        return overlay;
    }

    /// <summary>Une page de réglages dans une fenêtre ordinaire (aperçu seulement).</summary>
    private static Window BuildPage(string title, UIElement content)
    {
        var w = new Window { Title = title, Width = 900, Height = 1700, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Charte.StyleWindow(w);
        w.Background = Charte.PageBrush;
        var page = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        page.Children.Add(content);
        w.Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return w;
    }

    private static UIElement BuildIaSettings()
    {
        // Des comptes d'exemple (le coffre de l'aperçu est un dossier jetable) : deux ChatGPT dont un épuisé, une clé Gemini à reconnecter.
        var perso = new NemoPc.Core.Ai.AiAccount("p1", NemoPc.Core.Ai.AiProviders.OpenAi, "Perso");
        var famille = new NemoPc.Core.Ai.AiAccount("p2", NemoPc.Core.Ai.AiProviders.OpenAi, "Famille");
        var gemini = new NemoPc.Core.Ai.AiAccount("g1", NemoPc.Core.Ai.AiProviders.Gemini, "Clé école");
        AiRuntime.Vault.Set(perso.SecretName, "x");
        AiRuntime.Vault.Set(famille.SecretName, "x");
        AiRuntime.Load(NemoPc.Core.Ai.AiPrefs.Default.WithAccount(perso).WithAccount(famille).WithAccount(gemini) with { SessionProvider = NemoPc.Core.Ai.AiProviders.OpenAi });
        AiRuntime.Cooldowns.Cool("p1", TimeSpan.FromMinutes(25));
        var all = new StackPanel();
        if (AiSettingsUi.MigrationCard(new Window(), () => { }) is { } card) all.Children.Add(card);
        all.Children.Add(AiSettingsUi.SessionProviderCard());
        all.Children.Add(AiSettingsUi.ProvidersSection(new Window(), () => { }));
        return all;
    }

    private static Window BuildConfirm()
    {
        var w = new Window { Title = "Aperçu", Width = 520, Height = 280, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Charte.StyleWindow(w);
        w.Background = Charte.GridBrush();
        var s = new StackPanel { Margin = new Thickness(24) };
        s.Children.Add(Charte.Title("Fermer Nemo ?", 22));
        s.Children.Add(new Border { Height = 12 });
        s.Children.Add(Charte.Body14("La construction avec Claude est encore en cours : fermer maintenant l'abandonne."));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        row.Children.Add(Charte.MakeButton("Fermer", ButtonKind.Primary));
        row.Children.Add(Charte.MakeButton("Rester"));
        var disabled = Charte.MakeButton("Hors ligne");
        disabled.IsEnabled = false;
        row.Children.Add(disabled);
        row.Children.Add(Charte.MakeButton("Séance complète", ButtonKind.Reward));
        s.Children.Add(row);
        var status = new Border { Margin = new Thickness(0, 14, 3, 0) };
        Charte.SetStatus(status, StatusKind.Error, "Ce jeton n'est pas (ou plus) valable. Relie plutôt ce PC avec le code du site.");
        s.Children.Add(status);
        w.Content = s;
        return w;
    }

    /// <summary>L'écran d'attente de génération (journal en direct + choix du fournisseur) avec de faux comptes. NEMO_PREVIEW_CHOICE=open déplie le choix ; le clic simulé sur une ligne doit lever <see cref="LockWindow.ProviderSwitchRequested"/>.</summary>
    private static Window BuildGeneration()
    {
        var w = new LockWindow(locked: false, "Séance de révision") { Width = 1100, Height = 700, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        w.ProviderSwitchRequested += id => Log.Info($"GENERATION : choix « {id} » -> événement reçu");
        w.SetGenerationSource(() => (AiProviders.OpenAi, "OpenAI"));
        w.GenerationOptionsOverride = () =>
        [
            new("openai", "OpenAI", "gpt-6-luna", false, true, null, true),
            new("gemini", "Gemini", "Gemini 2.5 Flash", false, true, null, false),
            new("nvidia", "NVIDIA", "nemotron-3.5-super", false, true, null, false),
            new("claude-api", "Claude (clé d'API)", "Sonnet 5.5", false, false, "clé d'API pas enregistrée", false),
            new("claude-web", "Claude (site)", null, true, true, null, false),
            new("chatgpt-web", "ChatGPT (site)", null, true, true, null, false)
        ];
        w.Loaded += (_, _) =>
        {
            var ticket = w.ShowGenerationWaiting();
            var feed = new NemoPc.Core.Ai.GenerationFeed();
            feed.Note(NemoPc.Core.Ai.FeedKind.Info, "OpenAI · gpt-6-luna · effort medium");
            feed.Add(new NemoPc.Core.Ai.AgentModelStarted("gpt-6-luna"));
            feed.Add(new NemoPc.Core.Ai.AgentModelFinished("gpt-6-luna", true));
            feed.Add(new NemoPc.Core.Ai.AgentToolStarted("prepare_full_session", "{}"));
            feed.Add(new NemoPc.Core.Ai.AgentToolFinished("prepare_full_session", true, ""));
            feed.Add(new NemoPc.Core.Ai.AgentToolStarted("publish_session", "{\"dryRun\":true}"));
            feed.Add(new NemoPc.Core.Ai.AgentToolFinished("publish_session", false, "", "{\"dryRun\":true}"));
            feed.Note(NemoPc.Core.Ai.FeedKind.Switch, "OpenAI : panne passagère — nouvel essai dans 6 s");
            feed.Add(new NemoPc.Core.Ai.AgentToolStarted("publish_session", "{}"));

            w.PreviewGeneration(ticket, feed.Render());
            if (Environment.GetEnvironmentVariable("NEMO_PREVIEW_CHOICE") == "open") w.Dispatcher.BeginInvoke(new Action(w.OpenGenerationChoice), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        return w;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    /// <summary>La fin d'une séance finie ailleurs : fenêtre ordinaire (plus de verrou), bandeau de fin, rien ne se ferme.</summary>
    private static Window BuildEnd()
    {
        var w = new LockWindow(locked: true, "Séance de révision") { Width = 1400, Height = 400, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        w.Loaded += (_, _) =>
        {
            w.EnterResultsMode("Séance finie sur un autre appareil : le PC est libéré, ta page reste ouverte.");
            w.WindowState = WindowState.Normal;
        };
        return w;
    }

    private static Window BuildLockBar()
    {
        var w = new LockWindow(locked: false, "Séance de révision", previewBar: true)
        {
            Width = 1400,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        w.SetCountdown(TimeSpan.FromSeconds(1342), DateTimeOffset.Now.AddSeconds(1342));
        w.ShowNotice("Claude prépare ta séance…", BuildProgressNotice.RetryLabel, true);
        w.OnStage("Maths", "Second degré", announce: false, gameBar: false);
        foreach (var ok in new[] { true, false, true, true, true }) w.OnAnswer(ok, ok ? 0 : 0);
        w.OnAnswer(true, 4);
        return w;
    }

    /// <summary>Menu de la zone de notification : affiché hors tray (même police/moteur de rendu que le vrai) puis capturé à l'écran.</summary>
    private static async Task ShowTrayMenuAsync(string? shotPath)
    {
        var menu = new Forms.ContextMenuStrip { Font = TrayTheme.MenuFont(), Renderer = TrayTheme.Renderer(), ShowImageMargin = false, ShowCheckMargin = true };
        // Même rangement que le vrai menu (TrayController) : ouvrir, l'état, Réviser / Planning / Assistant, Réglages, Quitter.
        menu.Items.Add(new Forms.ToolStripMenuItem("Ouvrir Nemo") { Font = new System.Drawing.Font(TrayTheme.MenuFont(), System.Drawing.FontStyle.Bold) });
        menu.Items.Add(new Forms.ToolStripMenuItem("Ouvrir Phiby   (Ctrl+Alt+P)"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Prochaine séance : Maths à 17:30") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripMenuItem("Connecté au serveur") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripSeparator());
        var free = new Forms.ToolStripMenuItem("Réviser");
        free.DropDownItems.Add("Commencer ma séance");
        menu.Items.Add(free);
        menu.Items.Add(new Forms.ToolStripMenuItem("Planning"));
        menu.Items.Add(new Forms.ToolStripMenuItem("Assistant : Claude"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Réglages"));
        menu.Items.Add(new Forms.ToolStripMenuItem("Quitter"));
        menu.Show(new System.Drawing.Point(200, 200));
        menu.Items[6].Select();
        await Task.Delay(600);
        if (shotPath is not null)
        {
            var b = menu.Bounds;
            using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, System.Drawing.Point.Empty, b.Size);
            bmp.Save(shotPath, System.Drawing.Imaging.ImageFormat.Png);
        }
        menu.Close();
        Application.Current.Shutdown();
    }
}
