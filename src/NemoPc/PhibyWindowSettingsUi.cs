using System.Windows;
using Microsoft.Win32;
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
        place.Children.Add(Check("Fenêtre flottante détachée : non collée au bord, je la déplace en tirant la barre fine du haut, elle se souvient de sa place", Prefs.Floating, v => { Set(p => p with { Floating = v }); preview.Refresh(); }));
        place.Children.Add(Ui.Hint("Tu peux aussi redimensionner par tous les bords et tous les coins (poignées d'angle en bas) : tirer ailleurs que sur le bord intérieur détache la fenêtre. Retenu par écran et par activité.", 4));
        place.Children.Add(Label("Tailles prédéfinies (aussi dans le menu du bouton de la fenêtre)"));
        var presets = new WrapPanel();
        foreach (var preset in PhibyLayout.Presets)
        {
            var id = preset;
            var button = Ui.Small(PhibyLayout.PresetLabel(preset));
            button.Margin = new Thickness(0, 0, 8, 6);
            button.Click += (_, _) => { PhibyWindowSettings.Command("preset:" + id); preview.Refresh(); };
            presets.Children.Add(button);
        }
        place.Children.Add(presets);
        var resetLayout = Ui.Small("Réinitialiser la disposition");
        resetLayout.Margin = new Thickness(0, 6, 0, 0);
        resetLayout.HorizontalAlignment = HorizontalAlignment.Left;
        resetLayout.Click += (_, _) => { PhibyWindowSettings.Command("reset"); preview.Refresh(); };
        place.Children.Add(resetLayout);
        place.Children.Add(Ui.Hint("Remet côté, marges, largeur, hauteur et zoom par défaut et oublie les tailles et places retenues.", 4));
        place.Children.Add(Check("Verrouiller la disposition (plus de déplacement ni de redimensionnement par erreur)", Prefs.Locked, v => Set(p => p with { Locked = v })));
        place.Children.Add(Check("Retenir une taille et une place par activité (normal, séance, test, devoirs) pour que la fenêtre reprenne la bonne disposition", Prefs.MemoryByContext, v => Set(p => p with { MemoryByContext = v })));
        place.Children.Add(Ui.Hint("Séance : une séance ou un exercice est ouvert. Test : un /teste-moi est en cours. Devoirs : la page Planning de Nemo est ouverte.", 4));
        var snapRow = new StackPanel { Visibility = Prefs.Snap ? Visibility.Visible : Visibility.Collapsed };
        snapRow.Children.Add(SliderRow("Distance d'aimantation", Prefs.SnapDistance, 4, PhibyWindowPrefs.MaxSnap, v => $"{v} px", v => Set(p => p with { SnapDistance = v })));
        place.Children.Add(Check("Aimantation aux bords et aux coins de l'écran quand je déplace ou redimensionne", Prefs.Snap, v =>
        {
            Set(p => p with { Snap = v });
            snapRow.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        }));
        place.Children.Add(snapRow);
        place.Children.Add(ShareRow());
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
        behave.Children.Add(Ui.Hint("Décoché, Phiby passe derrière les autres fenêtres quand tu cliques ailleurs (le bouton du haut de la fenêtre bascule aussi ce réglage). Pendant le mode focus, il reste au-dessus du voile.", 2));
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

        page.Children.Add(LoupeAndGhostPanel());
        page.Children.Add(FocusPanel());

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
            if (Hotkey.TryParse(PhibyWindowSettings.Current.FocusShortcut, out var focusKey)) others["le raccourci du mode focus"] = focusKey;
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

    /// <summary>Loupe (zoom du contenu) et effacement quand la souris n'est pas dessus.</summary>
    private static UIElement LoupeAndGhostPanel()
    {
        var box = new StackPanel();
        var zoomRow = new StackPanel { Visibility = Prefs.Loupe ? Visibility.Visible : Visibility.Collapsed };
        zoomRow.Children.Add(SliderRow("Zoom du contenu", Prefs.Zoom, PhibyWindowPrefs.MinZoom, PhibyWindowPrefs.MaxZoom, v => $"{v} %", v => Set(p => p with { Zoom = v })));
        zoomRow.Children.Add(Ui.Hint("Dans le panneau : Ctrl + molette, Ctrl + + / Ctrl + − (Ctrl + 0 pour revenir à 100 %). Se règle aussi dans le menu du bouton de la fenêtre.", 4));
        box.Children.Add(Check("Mode loupe : agrandir le contenu du panneau (100 à 200 %)", Prefs.Loupe, v =>
        {
            Set(p => p with { Loupe = v });
            zoomRow.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        }));
        box.Children.Add(zoomRow);
        var ghostRow = new StackPanel { Visibility = Prefs.Ghost ? Visibility.Visible : Visibility.Collapsed };
        ghostRow.Children.Add(SliderRow("Opacité quand effacé", Prefs.GhostOpacity, PhibyWindowPrefs.MinGhost, PhibyWindowPrefs.MaxGhost, v => $"{v} %", v => Set(p => p with { GhostOpacity = v })));
        ghostRow.Children.Add(SliderRow("Délai avant de s'effacer", Prefs.GhostDelaySeconds, 1, 30, v => $"{v} s", v => Set(p => p with { GhostDelaySeconds = v })));
        ghostRow.Children.Add(Ui.Hint("Le panneau redevient normal dès que la souris revient dessus ou que tu cliques dedans ; il ne s'efface pas tant que tu l'utilises.", 4));
        box.Children.Add(Check("S'effacer (très transparent) quand la souris n'est pas dessus", Prefs.Ghost, v =>
        {
            Set(p => p with { Ghost = v });
            ghostRow.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        }));
        box.Children.Add(ghostRow);
        return Ui.Panel("Loupe et transparence", null, box);
    }

    /// <summary>Le mode focus : voile sur le reste de l'écran (assombri ou flou), écrans, déclenchement, sorties, raccourci.</summary>
    private static UIElement FocusPanel()
    {
        var box = new StackPanel();
        box.Children.Add(Ui.Hint("Le mode focus assombrit (ou floute) tout l'écran sauf Phiby et les fenêtres de séance de Nemo, pour te concentrer. Le voile ne bloque jamais la souris par défaut, ne gêne ni Alt+Tab ni le verrou de révision, et un bouton « Quitter le focus » reste toujours visible en haut de l'écran. Échap le quitte aussi.", 0));
        var details = new StackPanel { Visibility = Prefs.FocusEnabled ? Visibility.Visible : Visibility.Collapsed };
        box.Children.Add(Check("Activer le mode focus (sinon : ni bouton, ni raccourci, ni déclenchement automatique)", Prefs.FocusEnabled, v =>
        {
            Set(p => p with { FocusEnabled = v });
            details.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        }));
        details.Children.Add(Label("Aspect du voile"));
        string[] styles = ["dim", "blur"];
        details.Children.Add(Seg(["Assombri", "Flou (si Windows le permet)"], Math.Max(0, Array.IndexOf(styles, Prefs.FocusStyle)), i => Set(p => p with { FocusStyle = styles[i] })));
        details.Children.Add(Ui.Hint("Le flou utilise celui de Windows (derrière le voile). Si Windows ne sait pas le faire sur ton PC, le voile reste simplement sombre.", 4));
        details.Children.Add(SliderRow("Intensité", Prefs.FocusIntensity, 0, 100, v => $"{v} %", v => Set(p => p with { FocusIntensity = v })));
        details.Children.Add(Label("Écrans voilés"));
        string[] monitors = ["all", "phiby", "others"];
        details.Children.Add(Seg(["Tous", "Celui de Phiby", "Les autres"], Math.Max(0, Array.IndexOf(monitors, Prefs.FocusMonitors)), i => Set(p => p with { FocusMonitors = monitors[i] })));
        details.Children.Add(Label("Se déclenche tout seul"));
        string[] autos = ["off", "session", "test", "both"];
        details.Children.Add(Seg(["Jamais", "Pendant une séance", "Pendant un test", "Les deux"], Math.Max(0, Array.IndexOf(autos, Prefs.FocusAuto)), i => Set(p => p with { FocusAuto = autos[i] }), 13));
        details.Children.Add(Ui.Hint("Dans tous les cas tu peux l'activer à la main (raccourci ou bouton de la fenêtre de Phiby). Si tu le quittes pendant une séance, il ne revient pas avant la séance suivante. Jamais pendant un verrou.", 4));
        details.Children.Add(Check("Un clic sur le voile quitte le focus (sinon la souris passe à travers le voile)", Prefs.FocusClickExit, v => Set(p => p with { FocusClickExit = v })));
        details.Children.Add(Label("Raccourci pour entrer ou sortir du focus"));
        details.Children.Add(FocusShortcutField());
        var tryIt = Ui.Small("Essayer le voile (4 secondes)");
        tryIt.Margin = new Thickness(0, 14, 0, 0);
        tryIt.HorizontalAlignment = HorizontalAlignment.Left;
        tryIt.Click += (_, _) => PhibyWindowSettings.Command("focus-test");
        details.Children.Add(tryIt);
        details.Children.Add(Ui.Hint("Si « Réduire les animations » est coché (Système), le voile apparaît et disparaît sans fondu.", 4));
        box.Children.Add(details);
        return Ui.Panel("Mode focus", null, box, Charte.Rose);
    }

    /// <summary>Champ de capture du raccourci du focus (mêmes vérifications que celui de Phiby : réservé, déjà pris dans Nemo, déjà pris par une autre application).</summary>
    private static UIElement FocusShortcutField()
    {
        var box = new StackPanel();
        var field = new TextBox { Text = Prefs.FocusShortcut, IsReadOnly = true, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Arrow };
        Charte.StyleField(field);
        var status = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        field.GotKeyboardFocus += (_, _) => Charte.SetStatus(status, StatusKind.Info, "Tape la combinaison voulue (Ctrl, Alt, Maj ou Win + une touche). Échap : annuler.");
        field.LostKeyboardFocus += (_, _) => { field.Text = Prefs.FocusShortcut.Length == 0 ? "(aucun)" : Prefs.FocusShortcut; };
        if (Prefs.FocusShortcut.Length == 0) field.Text = "(aucun)";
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
            var current = Hotkey.TryParse(Prefs.FocusShortcut, out var now) ? now : default;
            var others = new Dictionary<string, Hotkey>
            {
                ["la calculatrice du panneau (Ctrl+K)"] = new(Hotkey.Ctrl, 'K'),
                ["la calculatrice du panneau (Alt+K)"] = new(Hotkey.Alt, 'K')
            };
            if (Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var phiby)) others["le raccourci de Phiby"] = phiby;
            if (HotkeyRules.Problem(hotkey, others) is { } problem) { Charte.SetStatus(status, StatusKind.Error, problem); return; }
            if (hotkey != current && !GlobalHotkey.Probe(hotkey))
            {
                Charte.SetStatus(status, StatusKind.Error, $"{hotkey.Display()} est déjà pris par une autre application : choisis-en une autre.");
                return;
            }
            Set(p => p with { FocusShortcut = hotkey.Display() });
            field.Text = hotkey.Display();
            Charte.SetStatus(status, StatusKind.Ok, $"Raccourci enregistré : {hotkey.Display()}");
            Keyboard.ClearFocus();
        };
        var none = Ui.Small("Aucun raccourci");
        none.Margin = new Thickness(0, 8, 0, 0);
        none.HorizontalAlignment = HorizontalAlignment.Left;
        none.Click += (_, _) => { Set(p => p with { FocusShortcut = "" }); field.Text = "(aucun)"; Charte.SetStatus(status, StatusKind.Info, "Plus de raccourci : le focus s'active par le bouton de la fenêtre de Phiby."); };
        box.Children.Add(field);
        box.Children.Add(none);
        box.Children.Add(status);
        return box;
    }

    /// <summary>Export / import de la disposition (fichier JSON à garder ou à copier sur un autre PC).</summary>
    private static UIElement ShareRow()
    {
        var box = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var row = new WrapPanel();
        var export = Ui.Small("Exporter la disposition…");
        var import = Ui.Small("Importer une disposition…");
        export.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(export);
        row.Children.Add(import);
        var status = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        export.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { Title = "Exporter la disposition de Phiby", FileName = "disposition-phiby.json", Filter = "Disposition de Phiby (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                System.IO.File.WriteAllText(dialog.FileName, PhibyLayoutShare.Export(Prefs));
                Charte.SetStatus(status, StatusKind.Ok, "Disposition exportée : " + System.IO.Path.GetFileName(dialog.FileName));
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Charte.SetStatus(status, StatusKind.Error, "Impossible d'écrire le fichier : " + ex.Message);
            }
        };
        import.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = "Importer une disposition de Phiby", Filter = "Disposition de Phiby (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var imported = PhibyLayoutShare.Import(System.IO.File.ReadAllText(dialog.FileName), Prefs, out var error);
                if (imported is null) { Charte.SetStatus(status, StatusKind.Error, error ?? "Le fichier est illisible."); return; }
                Set(_ => imported);
                Charte.SetStatus(status, StatusKind.Ok, "Disposition importée et appliquée. Rouvre cette page pour voir les curseurs à jour.");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Charte.SetStatus(status, StatusKind.Error, "Impossible de lire le fichier : " + ex.Message);
            }
        };
        box.Children.Add(row);
        box.Children.Add(status);
        box.Children.Add(Ui.Hint("Le fichier ne contient que la disposition (place, taille, mémoire par écran, aimantation, loupe, transparence) : jamais le raccourci, les comptes ni rien de secret.", 4));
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
        Ui.Segmented(labels, selected, onChange, Charte.PhibyRose, size);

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
                Child = _canvas, Width = W + 6, Height = H + 6, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8),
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
                Width = w * W, Height = h * H, Fill = Charte.B(Charte.PhibyRose), Stroke = Charte.LineBrush, StrokeThickness = 2, RadiusX = 3, RadiusY = 3,
                Opacity = Prefs.Opacity / 100.0
            };
            Canvas.SetLeft(panel, x * W);
            Canvas.SetTop(panel, y * H);
            _canvas.Children.Add(panel);
            var label = new TextBlock { Text = "Phiby", FontFamily = Charte.Body, FontSize = 11, Foreground = Charte.InkOn(Charte.PhibyRose) };
            Canvas.SetLeft(label, x * W + 6);
            Canvas.SetTop(label, y * H + 4);
            _canvas.Children.Add(label);
        }
    }
}
