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
        if (name == "tray")
        {
            await ShowTrayMenuAsync(shotPath);
            return;
        }
        Window window = name switch
        {
            "settings" => new SettingsWindow(new NemoPc.Core.Storage.AppConfig("https://nemo.moidei.ci", "nm_demo_token")),
            "resume" => new ResumeChoiceWindow("Ta session de révision (17:25)"),
            "cover" => new CoverWindow(Forms.Screen.PrimaryScreen!),
            "lockbar" => BuildLockBar(),
            "home" => BuildHome(),
            "phiby" => BuildPhiby(),
            "phibypage" => BuildPage("Aperçu — page Phiby", AiSettingsUi.PhibyPage(() => { }, () => { })),
            "ia" => BuildPage("Aperçu — réglages IA", BuildIaSettings()),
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
        await Task.Delay(500);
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
        var dashboard = new HomeDashboard(demo, new HomeActions((_, _, _) => { }, () => { }, () => { }, () => { }, () => { }, _ => { }), new HomeState(), () => "Prochaine session", () => false,
            [new NemoPc.Core.Api.TaughtItem("Maths", DateTime.Today.ToString("yyyy-MM-dd"), true, "Le discriminant : exercices 12 à 15 p.84"), new NemoPc.Core.Api.TaughtItem("SVT", DateTime.Today.ToString("yyyy-MM-dd"), true, "Les enzymes digestives")]);
        var w = new Window { Title = "Aperçu — accueil", Width = 1000, Height = 1500, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Charte.StyleWindow(w);
        w.Background = Charte.BgBrush;
        var scroll = new ScrollViewer { Content = new Border { Padding = new Thickness(28, 24, 28, 24), Child = dashboard.Build() }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // NEMO_PREVIEW_SCROLL=900 : montre le bas de l'accueil dans la capture.
        if (double.TryParse(Environment.GetEnvironmentVariable("NEMO_PREVIEW_SCROLL"), out var offset)) w.Loaded += (_, _) => scroll.ScrollToVerticalOffset(offset);
        w.Content = scroll;
        return w;
    }

    /// <summary>Le panneau Phiby avec une conversation d'exemple (aucun fournisseur appelé).</summary>
    private static Window BuildPhiby()
    {
        var w = new PhibyWindow { Width = 380, Height = 900, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowActivated = false };
        w.Load(new NemoPc.Core.Ai.PhibyPrefs { Permissions = new NemoPc.Core.Ai.PhibyPermissions(true, true, false, true) }.Normalized());
        w.AddUser("Je n'arrive pas à résoudre x² - 5x + 6 = 0, tu peux m'aider ?");
        w.BeginAssistant();
        w.AppendAssistant("Bien sûr ! C'est une équation du **second degré**. On commence par repérer a, b et c.\n\n- a = 1\n- b = -5\n- c = 6\n\nÀ toi : combien vaut le discriminant `Δ = b² - 4ac` ?");
        w.EndAssistant();
        w.AddUser("Δ = 25 - 24 = 1");
        w.BeginAssistant();
        w.AppendAssistant("Exactement. Comme Δ > 0, il y a **deux solutions**. Quelle formule te donne la première ?");
        w.EndAssistant();
        w.SetActivity("Phiby regarde ton écran…");
        return w;
    }

    /// <summary>Une page de réglages dans une fenêtre ordinaire (aperçu seulement).</summary>
    private static Window BuildPage(string title, UIElement content)
    {
        var w = new Window { Title = title, Width = 900, Height = 1700, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Charte.StyleWindow(w);
        w.Background = Charte.BgBrush;
        var page = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        page.Children.Add(content);
        w.Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return w;
    }

    private static UIElement BuildIaSettings()
    {
        var all = new StackPanel();
        all.Children.Add(AiSettingsUi.SessionProviderCard(() => { }));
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
        row.Children.Add(Charte.MakeButton("Session complète", ButtonKind.Reward));
        s.Children.Add(row);
        var status = new Border { Margin = new Thickness(0, 14, 3, 0) };
        Charte.SetStatus(status, StatusKind.Error, "Jeton refusé (401).");
        s.Children.Add(status);
        w.Content = s;
        return w;
    }

    private static Window BuildLockBar()
    {
        var w = new LockWindow(locked: false, "Session de révision", previewBar: true)
        {
            Width = 1400,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        w.SetCountdown(TimeSpan.FromSeconds(1342), DateTimeOffset.Now.AddSeconds(1342));
        w.ShowNotice("Claude prépare ta session…", "Relancer", true);
        w.OnStage("Maths", "Second degré", announce: false, gameBar: false);
        foreach (var ok in new[] { true, false, true, true, true }) w.OnAnswer(ok, ok ? 0 : 0);
        w.OnAnswer(true, 4);
        return w;
    }

    /// <summary>Menu de la zone de notification : affiché hors tray (même police/moteur de rendu que le vrai) puis capturé à l'écran.</summary>
    private static async Task ShowTrayMenuAsync(string? shotPath)
    {
        var menu = new Forms.ContextMenuStrip { Font = TrayTheme.MenuFont(), Renderer = TrayTheme.Renderer(), ShowImageMargin = false, ShowCheckMargin = true };
        menu.Items.Add(new Forms.ToolStripMenuItem("Prochaine session : Maths à 17:30") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripMenuItem("Connecté au serveur") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripSeparator());
        var free = new Forms.ToolStripMenuItem("Réviser maintenant (sans verrou)");
        free.DropDownItems.Add("Session complète");
        menu.Items.Add(free);
        menu.Items.Add(new Forms.ToolStripMenuItem("Ouvrir mon planning"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Paramètres…"));
        menu.Items.Add(new Forms.ToolStripMenuItem("Démarrer avec Windows") { Checked = true });
        menu.Items.Add(new Forms.ToolStripMenuItem("Quitter") { Enabled = false });
        menu.Show(new System.Drawing.Point(200, 200));
        menu.Items[4].Select();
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
