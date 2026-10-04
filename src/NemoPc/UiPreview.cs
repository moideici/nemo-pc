using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NemoPc.Locking;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Mode « aperçu » (développement) : affiche une fenêtre à la charte, SANS verrou ni effet de bord, et peut en écrire une
/// capture PNG puis quitter. --preview settings|resume|confirm|cover|lockbar|tray  [--theme dark|light]  [--shot fichier.png]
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
