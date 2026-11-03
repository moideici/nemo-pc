using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Le réglage de la FENÊTRE de Phiby (page Phiby des réglages) : côté, marges, largeur, hauteur, écran, déplacement libre, opacité, texte, premier plan,
/// masquage, survol du bord, comportement pendant une séance, animation, mode compact, calculatrice, raccourci global avec capture de la combinaison.
/// Chaque contrôle écrit tout de suite dans <see cref="PhibyWindowSettings"/> : le panneau se replace à chaud, et l'aperçu schématique suit.
/// </summary>
internal static class PhibyWindowSettingsUi
{
    private static PhibyWindowPrefs Prefs => PhibyWindowSettings.Current;
    private static void Set(Func<PhibyWindowPrefs, PhibyWindowPrefs> change) => PhibyWindowSettings.Update(change);

    public static UIElement Build(Action openPhiby)
    {
        var page = new StackPanel();
        var preview = new PreviewBox();

        // --- Aperçu + position
        var place = new StackPanel();
        place.Children.Add(Ui.Hint("L'aperçu montre où le panneau s'ouvre sur ton écran. Tout s'applique tout de suite, sans redémarrer.", 0));
        place.Children.Add(preview.Root);
        place.Children.Add(Label("Côté de l'écran"));
        place.Children.Add(Seg(["Droite", "Gauche"], Prefs.Side == "left" ? 1 : 0, i => { Set(p => p with { Side = i == 1 ? "left" : "right" }); preview.Refresh(); }));
        place.Children.Add(Label("Largeur"));
        place.Children.Add(Seg(["Normale (1/6 de l'écran)", "Large (1/4)"], Prefs.Width == "large" ? 1 : 0, i => { Set(p => p with { Width = i == 1 ? "large" : "normal" }); preview.Refresh(); }));
        place.Children.Add(Ui.Hint("Tu peux aussi tirer le bord du panneau à la souris : la largeur est retenue pour chaque écran (double-clic sur le bord : retour à la largeur normale).", 4));
        var forget = Ui.Small("Oublier les largeurs et positions retenues");
        forget.Margin = new Thickness(0, 8, 0, 0);
        forget.HorizontalAlignment = HorizontalAlignment.Left;
        forget.Click += (_, _) => { Set(p => p.ForgetMemory()); preview.Refresh(); };
        place.Children.Add(forget);
        place.Children.Add(Label("Hauteur"));
        var percentRow = new StackPanel { Visibility = Prefs.HeightMode == "percent" ? Visibility.Visible : Visibility.Collapsed };
        percentRow.Children.Add(SliderRow("Part de la hauteur", Prefs.HeightPercent, PhibyWindowPrefs.MinHeightPercent, 100, v => $"{v} %", v => { Set(p => p with { HeightPercent = v }); preview.Refresh(); }));
        place.Children.Add(Seg(["Plein écran", "Personnalisée"], Prefs.HeightMode == "percent" ? 1 : 0, i =>
        {
            Set(p => p with { HeightMode = i == 1 ? "percent" : "full" });
            percentRow.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
            preview.Refresh();
        }));
        place.Children.Add(percentRow);
        place.Children.Add(SliderRow("Marge côté", Prefs.MarginX, 0, PhibyWindowPrefs.MaxMargin, v => $"{v} px", v => { Set(p => p with { MarginX = v }); preview.Refresh(); }));
        place.Children.Add(SliderRow("Marge haut / bas", Prefs.MarginY, 0, PhibyWindowPrefs.MaxMargin, v => $"{v} px", v => { Set(p => p with { MarginY = v }); preview.Refresh(); }));
        place.Children.Add(Label("Écran"));
        place.Children.Add(MonitorPicker());
        place.Children.Add(Check("Position libre : je déplace le panneau avec la poignée du haut, il se souvient de sa place (par écran)", Prefs.Floating, v => { Set(p => p with { Floating = v }); preview.Refresh(); }));
        page.Children.Add(Ui.Panel("Fenêtre de Phiby : place et taille", null, place, Charte.Rose));

        // --- Aspect
        var look = new StackPanel();
        look.Children.Add(SliderRow("Opacité", Prefs.Opacity, PhibyWindowPrefs.MinOpacity, 100, v => $"{v} %", v => Set(p => p with { Opacity = v })));
        look.Children.Add(SliderRow("Taille du texte", Prefs.FontScale, PhibyWindowPrefs.MinFont, PhibyWindowPrefs.MaxFont, v => $"{v} %", v => Set(p => p with { FontScale = v })));
        look.Children.Add(Check("Mode compact : messages plus serrés, plus de lignes visibles", Prefs.Compact, v => Set(p => p with { Compact = v })));
        look.Children.Add(Label("Animation d'ouverture"));
        string[] animations = ["none", "soft", "vivid"];
        look.Children.Add(Seg(["Aucune", "Douce", "Vive"], Math.Max(0, Array.IndexOf(animations, Prefs.Animation)), i => Set(p => p with { Animation = animations[i] })));
        look.Children.Add(Ui.Hint("Si Windows a coupé les animations (Accessibilité), elles restent coupées quel que soit ce choix.", 4));
        page.Children.Add(Ui.Panel("Aspect", null, look));

        // --- Comportement
        var behave = new StackPanel();
        behave.Children.Add(Check("Toujours au premier plan (sinon le panneau passe derrière les autres fenêtres quand tu cliques ailleurs)", Prefs.AlwaysOnTop, v => Set(p => p with { AlwaysOnTop = v })));
        var delayRow = new StackPanel { Visibility = Prefs.AutoHide ? Visibility.Visible : Visibility.Collapsed };
        delayRow.Children.Add(SliderRow("Délai avant de se cacher", Prefs.AutoHideSeconds, 1, 60, v => $"{v} s", v => Set(p => p with { AutoHideSeconds = v })));
        behave.Children.Add(Check("Se cacher tout seul quand je clique ailleurs (jamais pendant une réponse en cours)", Prefs.AutoHide, v =>
        {
            Set(p => p with { AutoHide = v });
            delayRow.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        }));
        behave.Children.Add(delayRow);
        behave.Children.Add(Check("S'ouvrir quand je pousse la souris contre le bord de l'écran (0,4 s)", Prefs.EdgeHover, v => Set(p => p with { EdgeHover = v })));
        behave.Children.Add(Label("Quand une séance ou un exercice est ouvert"));
        string[] busy = ["nothing", "shrink", "hide", "focus"];
        behave.Children.Add(Seg(["Rien", "Se réduire", "Rester caché", "Mode focus"], Math.Max(0, Array.IndexOf(busy, Prefs.WhenBusy)), i => Set(p => p with { WhenBusy = busy[i] }), 13));
        behave.Children.Add(Ui.Hint("Se réduire : panneau plus étroit. Rester caché : il ne s'ouvre pas tant que la séance est ouverte. Mode focus : compact et transparent, pour moins te distraire. Pendant un verrou de révision, Phiby ne s'ouvre jamais.", 4));
        behave.Children.Add(Label("La calculatrice (Ctrl+K dans le panneau) s'ouvre"));
        string[] sides = ["auto", "left", "right"];
        behave.Children.Add(Seg(["Du côté libre", "À gauche du panneau", "À droite du panneau"], Math.Max(0, Array.IndexOf(sides, Prefs.CalcSide)), i => Set(p => p with { CalcSide = sides[i] }), 13));
        page.Children.Add(Ui.Panel("Comportement", null, behave));

        var test = Ui.Small("Voir le panneau avec ces réglages");
        test.HorizontalAlignment = HorizontalAlignment.Left;
        test.Margin = new Thickness(0, 0, 0, 18);
        test.Click += (_, _) => openPhiby();
        page.Children.Add(test);
        return page;
    }

    /// <summary>Le raccourci global : le champ « écoute » la combinaison tapée ; refusée si Windows la réserve, si Nemo l'utilise déjà ou si une autre application la tient.</summary>
    public static UIElement ShortcutPanel(PhibyPrefs prefs)
    {
        var box = new StackPanel();
        var enabled = new CheckBox { Content = "Activer Phiby (raccourci global)", IsChecked = prefs.Enabled, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 0, 0, 10) };
        enabled.Click += (_, _) => AiRuntime.Update(p => p with { Phiby = p.Phiby with { Enabled = enabled.IsChecked == true } });
        box.Children.Add(enabled);
        box.Children.Add(Charte.Caption("Raccourci clavier pour ouvrir / cacher Phiby"));

        var field = new TextBox { Text = prefs.Shortcut, IsReadOnly = true, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Arrow };
        Charte.StyleField(field);
        var status = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        field.GotKeyboardFocus += (_, _) => Charte.SetStatus(status, StatusKind.Info, "Tape la combinaison voulue (Ctrl, Alt, Maj ou Win + une touche). Échap : annuler.");
        field.LostKeyboardFocus += (_, _) => { field.Text = AiRuntime.Prefs.Phiby.Shortcut; };
        field.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None) return;
            if (key == Key.Escape) { Keyboard.ClearFocus(); status.Visibility = Visibility.Collapsed; return; }
            var m = Keyboard.Modifiers;
            var modifiers = (m.HasFlag(ModifierKeys.Alt) ? Hotkey.Alt : 0) | (m.HasFlag(ModifierKeys.Control) ? Hotkey.Ctrl : 0) | (m.HasFlag(ModifierKeys.Shift) ? Hotkey.Shift : 0) | (m.HasFlag(ModifierKeys.Windows) ? Hotkey.Win : 0);
            if (!HotkeyRules.TryFromCapture(modifiers, KeyInterop.VirtualKeyFromKey(key), out var hotkey))
            {
                Charte.SetStatus(status, StatusKind.Error, "Cette combinaison ne convient pas : il faut Ctrl, Alt, Maj ou Win, plus une lettre, un chiffre, F1 à F12, Espace, Tab ou Entrée.");
                return;
            }
            var current = Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var now) ? now : default;
            // Les raccourcis déjà pris DANS Nemo : la calculatrice du panneau (Ctrl+K / Alt+K) perdrait sa touche si le raccourci global la volait.
            var others = new Dictionary<string, Hotkey>
            {
                ["la calculatrice du panneau (Ctrl+K)"] = new(Hotkey.Ctrl, 'K'),
                ["la calculatrice du panneau (Alt+K)"] = new(Hotkey.Alt, 'K')
            };
            if (HotkeyRules.Problem(hotkey, others) is { } problem) { Charte.SetStatus(status, StatusKind.Error, problem); return; }
            if (hotkey != current && !GlobalHotkey.Probe(hotkey))
            {
                Charte.SetStatus(status, StatusKind.Error, $"{hotkey.Display()} est déjà pris par une autre application : choisis-en une autre.");
                return;
            }
            AiRuntime.Update(p => p with { Phiby = p.Phiby with { Shortcut = hotkey.Display() } });
            field.Text = hotkey.Display();
            Charte.SetStatus(status, StatusKind.Ok, $"Raccourci enregistré : {hotkey.Display()}");
            Keyboard.ClearFocus();
        };
        box.Children.Add(field);
        box.Children.Add(status);
        box.Children.Add(Ui.Hint("Clique dans le champ puis tape la combinaison : elle est vérifiée (réservée par Windows, déjà utilisée par Nemo ou par une autre application) avant d'être enregistrée.", 6));
        return box;
    }

    // ------------------------------------------------------------------ petits composants

    private static TextBlock Label(string text)
    {
        var l = Charte.Caption(text);
        l.Margin = new Thickness(0, 16, 0, 4);
        return l;
    }

    private static UIElement Seg(IReadOnlyList<string> labels, int selected, Action<int> onChange, double size = 14) =>
        Ui.Segmented(labels, selected, onChange, Charte.Rose, size);

    private static CheckBox Check(string text, bool on, Action<bool> onChange)
    {
        var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 12, 0, 0) };
        box.Click += (_, _) => onChange(box.IsChecked == true);
        return box;
    }

    /// <summary>Curseur avec sa valeur en clair ; l'écriture sur disque est regroupée (un seul enregistrement quand le curseur s'arrête).</summary>
    private static UIElement SliderRow(string label, int value, int min, int max, Func<int, string> format, Action<int> onChange)
    {
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var caption = Charte.Body14(label, muted: false);
        caption.Width = 170;
        caption.VerticalAlignment = VerticalAlignment.Center;
        var shown = Charte.Body14(format(value), muted: true);
        shown.Width = 64;
        shown.TextAlignment = TextAlignment.Right;
        shown.VerticalAlignment = VerticalAlignment.Center;
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        debounce.Tick += (_, _) => { debounce.Stop(); onChange((int)slider.Value); };
        slider.ValueChanged += (_, _) => { shown.Text = format((int)slider.Value); debounce.Stop(); debounce.Start(); };
        DockPanel.SetDock(caption, Dock.Left);
        DockPanel.SetDock(shown, Dock.Right);
        row.Children.Add(caption);
        row.Children.Add(shown);
        row.Children.Add(slider);
        return row;
    }

    private static UIElement MonitorPicker()
    {
        var options = new List<(string Value, string Label)>
        {
            ("active", "Celui de la fenêtre que j'utilise (conseillé)"),
            ("cursor", "Celui où se trouve la souris"),
            ("primary", "Toujours l'écran principal")
        };
        var screens = Forms.Screen.AllScreens;
        for (var i = 0; i < screens.Length; i++)
            options.Add((screens[i].DeviceName, $"Toujours l'écran {i + 1} ({screens[i].Bounds.Width}×{screens[i].Bounds.Height}{(screens[i].Primary ? ", principal" : "")})"));
        var combo = new ComboBox { FontFamily = Charte.Body, FontSize = 14, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var o in options) combo.Items.Add(o.Label);
        var index = options.FindIndex(o => o.Value == Prefs.Monitor);
        combo.SelectedIndex = index >= 0 ? index : 0;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) Set(p => p with { Monitor = options[combo.SelectedIndex].Value }); };
        return combo;
    }

    /// <summary>Le petit écran schématique : le panneau y est dessiné à sa place (côté, marges, hauteur, largeur).</summary>
    private sealed class PreviewBox
    {
        private const double W = 288, H = 162;
        private readonly Canvas _canvas = new() { Width = W, Height = H };
        public FrameworkElement Root { get; }

        public PreviewBox()
        {
            Root = new Border
            {
                Child = _canvas, Width = W + 6, Height = H + 6, BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8),
                Background = Charte.CardBrush, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 4), SnapsToDevicePixels = true
            };
            Refresh();
        }

        public void Refresh()
        {
            _canvas.Children.Clear();
            var (x, y, w, h) = PhibyLayout.Preview(Prefs);
            var panel = new Rectangle
            {
                Width = w * W, Height = h * H, Fill = Charte.B(Charte.Rose), Stroke = Charte.InkBrush, StrokeThickness = 2, RadiusX = 3, RadiusY = 3,
                Opacity = Prefs.Opacity / 100.0
            };
            Canvas.SetLeft(panel, x * W);
            Canvas.SetTop(panel, y * H);
            _canvas.Children.Add(panel);
            var label = new TextBlock { Text = "Phiby", FontFamily = Charte.Body, FontSize = 11, Foreground = Charte.FixedInkBrush };
            Canvas.SetLeft(label, x * W + 6);
            Canvas.SetTop(label, y * H + 4);
            _canvas.Children.Add(label);
        }
    }
}
