using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Réglages → Apparence : le thème d'écran. Les 18 thèmes du site, débloqués par la SÉRIE DE JOURS ; « Auto » prend le dernier débloqué, ou on en choisit un précis
/// (les thèmes pas encore débloqués montrent « encore N jours »). Chaque carte est un aperçu peint avec les couleurs, le rayon et le trait du thème. Appliqué à chaud :
/// l'accueil et les réglages se redessinent tout de suite, les autres fenêtres le prennent à leur prochaine ouverture.
/// </summary>
internal static class AppearanceSettingsUi
{
    public static UIElement Build(Action rebuild)
    {
        var page = new StackPanel();
        var streak = AppThemes.StreakDays;
        var choice = NativeThemes.NormalizeChoice(LocalPrefs.Current.ThemeChoice);
        var applied = AppThemes.Current;
        var festive = AppThemes.ActiveFestive;

        var intro = new StackPanel();
        var line = streak > 0 ? $"Ta série : {streak} jour{(streak > 1 ? "s" : "")} d'affilée." : "Pas de série en ce moment : fais un exercice aujourd'hui pour la lancer.";
        intro.Children.Add(Charte.Body14(line, bold: true));
        if (NativeThemes.Next(streak) is { } next)
            intro.Children.Add(Ui.Hint($"Prochain thème : {next.Theme.Name}, {NativeThemes.LockText(next.Theme, streak)}. Les thèmes sont les mêmes que sur le site.", 4));
        else
            intro.Children.Add(Ui.Hint("Tous les thèmes sont débloqués. Bravo !", 4));
        page.Children.Add(Ui.Panel("Thème d'écran", "Les thèmes se débloquent avec ta série de jours. Le choix est gardé sur ce PC.", intro, Charte.Jaune));

        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        // « Auto » : le dernier débloqué.
        wrap.Children.Add(ThemeCard(NativeThemes.Resolve(NativeThemes.Auto, streak), "Auto", $"Le dernier débloqué : {NativeThemes.Resolve(NativeThemes.Auto, streak).Name}", locked: null, selected: choice == NativeThemes.Auto,
            () => { AppThemes.Choose(NativeThemes.Auto); rebuild(); }));
        foreach (var theme in NativeThemes.Catalog)
        {
            var locked = theme.Days > streak ? NativeThemes.LockText(theme, streak) : null;
            var id = theme.Id;
            wrap.Children.Add(ThemeCard(theme, theme.Name, theme.Note, locked, selected: choice != NativeThemes.Auto && id == choice, () => { AppThemes.Choose(id); rebuild(); }));
        }
        page.Children.Add(wrap);
        page.Children.Add(Ui.Hint($"Thème appliqué en ce moment : {applied.Name}{(festive is not null ? " (fête en cours)" : "")}. Les couleurs, le rayon des coins, l'épaisseur des traits et l'ombre suivent le thème ; une ombre floue ou un fond quadrillé du site sont simplifiés dans l'app.", 4));
        page.Children.Add(FestivePanel(festive, rebuild));
        if (applied.Id == "sobre")
        {
            page.Children.Add(ChoicePanel("Police", "Choisis la police de l'accueil et des réglages.",
                [("default", "Charte Nemo"), ("serif", "Georgia"), ("system", "Segoe UI"), ("mono", "DM Mono")],
                LocalPrefs.Current.FontFamily, AppThemes.SetFont, rebuild, Charte.Ciel));
            page.Children.Add(ChoicePanel("Animations", "Aucune, discrètes ou plus marquées sur l'accueil.",
                [("none", "Aucune"), ("sobre", "Sobre"), ("marked", "Marquée")],
                LocalPrefs.Current.AnimLevel, AppThemes.SetAnimLevel, rebuild, Charte.Vert));
        }
        return page;
    }

    private static UIElement ChoicePanel(string title, string help, (string Key, string Label)[] choices, string selected, Action<string> save, Action rebuild, Color accent)
    {
        var content = new StackPanel();
        content.Children.Add(Ui.Hint(help, 6));
        var picker = new ComboBox { FontFamily = Charte.Body, FontSize = 14, MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var choice in choices) picker.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice.Key });
        picker.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Key == selected));
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is ComboBoxItem { Tag: string key }) { save(key); rebuild(); }
        };
        content.Children.Add(picker);
        return Ui.Panel(title, help, content, accent);
    }

    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    private static string Short(DateOnly d) => d.ToString("d MMM", Fr);

    /// <summary>Les thèmes de fête : l'interrupteur « Thèmes de fête automatiques » et les 21 fêtes de l'année avec leurs dates et leurs couleurs ; la fête en cours est mise en évidence.</summary>
    private static UIElement FestivePanel(NativeThemeEvent? active, Action rebuild)
    {
        var content = new StackPanel();
        var on = LocalPrefs.Current.FestiveThemes;
        var toggle = new CheckBox { Content = "Thèmes de fête automatiques", IsChecked = on, Foreground = Charte.InkBrush, FontFamily = Charte.Body, FontWeight = FontWeights.Bold };
        toggle.Click += (_, _) => { AppThemes.SetFestive(toggle.IsChecked == true); rebuild(); };
        content.Children.Add(toggle);
        var today = AppThemes.Today();
        var year = today.Year;
        string status;
        if (!on) status = "Coupé : ton thème reste le même toute l'année.";
        else if (active is not null)
        {
            var win = new[] { year - 1, year, year + 1 }.SelectMany(NativeThemeEvents.Windows).First(w => w.Id == active.Id && w.Contains(today));
            status = $"En ce moment : {active.Emoji} {active.Name}, jusqu'au {win.To.ToString("d MMMM", Fr)} inclus. Ensuite, ton thème revient.";
        }
        else status = "Aucune fête en ce moment : ton thème s'applique.";
        content.Children.Add(Ui.Hint(status, 6));

        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var ev in NativeThemeEvents.Catalog.OrderBy(e => NativeThemeEvents.WindowOf(e, year)?.From ?? DateOnly.MaxValue))
            list.Children.Add(FestiveRow(ev, year, isActive: on && active?.Id == ev.Id));
        content.Children.Add(list);
        return Ui.Panel("Thèmes de fête", "21 fêtes dans l'année (Noël, Halloween, Pâques, Nouvel an chinois…) : pendant la fête et un jour de chaque côté, leur thème passe au-dessus de tous les autres, même un thème choisi. Dates de Paris.",
            content, Charte.Rose);
    }

    private static UIElement FestiveRow(NativeThemeEvent ev, int year, bool isActive)
    {
        var style = NativeThemeEvents.Style(ev, Charte.IsDark);
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var hex in ev.Swatch)
            dots.Children.Add(new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1), BorderBrush = Charte.LineBrush,
                Background = new SolidColorBrush(Charte.From(Rgba.Parse(hex) ?? style.Bg)) });
        row.Children.Add(dots);

        var names = new StackPanel { Margin = new Thickness(10, 0, 10, 0) };
        names.Children.Add(new TextBlock { Text = $"{ev.Emoji} {ev.Name}", FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.ExtraBold, Foreground = isActive ? new SolidColorBrush(Charte.EncreFixe) : Charte.InkBrush });
        var note = Charte.Body14(ev.Note, muted: true);
        note.FontSize = 12;
        if (isActive) note.Foreground = new SolidColorBrush(Charte.EncreFixe);
        names.Children.Add(note);
        Grid.SetColumn(names, 1);
        row.Children.Add(names);

        var w = NativeThemeEvents.WindowOf(ev, year);
        var dates = new TextBlock
        {
            Text = w is { } win ? (win.From == win.To ? Short(win.From) : $"{Short(win.From)} → {Short(win.To)}") : "pas de date cette année",
            FontFamily = Charte.Body, FontSize = 13, FontWeight = isActive ? FontWeights.ExtraBold : FontWeights.Normal,
            Foreground = isActive ? new SolidColorBrush(Charte.EncreFixe) : Charte.MutedBrush, VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(dates, 2);
        row.Children.Add(dates);

        // L'aperçu du décor complet de la fête (le sapin décoré, tous les cadeaux…).
        if (DecorView.Picture(ev.Id, new DecorProgress(DecorCatalog.FullAnswers, DecorCatalog.FullExercises), 54) is { } preview)
        {
            preview.Margin = new Thickness(12, 0, 0, 0);
            preview.ToolTip = "Aperçu du décor complet";
            Grid.SetColumn(preview, 3);
            row.Children.Add(preview);
        }

        var card = Charte.Card3(row, padding: 8, fill: isActive ? Charte.Jaune : null);
        if (isActive) card.ToolTip = "Fête en cours";
        return card;
    }

    private static UIElement ThemeCard(NativeTheme theme, string title, string note, string? locked, bool selected, Action onClick)
    {
        var style = NativeThemes.Style(theme, Charte.IsDark);
        Color C(Core.Startup.Rgba c) => Charte.From(c);
        var radius = Math.Min(style.Radius, 12);

        // L'aperçu : un fond, une carte, une barre d'accent, avec le rayon, le trait et l'ombre du thème.
        var mini = new Grid { Height = 74 };
        var cardBox = new Border
        {
            Margin = new Thickness(14, 12, 14, 12), Background = new SolidColorBrush(C(style.Card)), BorderBrush = new SolidColorBrush(C(style.Line)),
            BorderThickness = new Thickness(Math.Min(style.Stroke, 3)), CornerRadius = new CornerRadius(radius), Padding = new Thickness(9, 7, 9, 7),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Height = 8, Width = 46, Background = new SolidColorBrush(C(style.Text)), CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left },
                    new Border { Height = 7, Width = 70, Background = new SolidColorBrush(C(style.Muted)), CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0) },
                    new Border { Height = 10, Width = 30, Background = new SolidColorBrush(C(style.Accent)), CornerRadius = new CornerRadius(Math.Min(radius, 5)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0) }
                }
            }
        };
        if (style.ShadowColor is { } sh)
            mini.Children.Add(new Border { Margin = new Thickness(14 + Math.Min(style.ShadowX, 5), 12 + Math.Min(style.ShadowY, 5), 14 - Math.Min(style.ShadowX, 5), 12 - Math.Min(style.ShadowY, 5)), Background = new SolidColorBrush(C(sh)), CornerRadius = new CornerRadius(radius) });
        mini.Children.Add(cardBox);
        var preview = new Border { Background = new SolidColorBrush(C(style.Bg)), CornerRadius = new CornerRadius(10), Child = mini, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(1) };

        var box = new StackPanel();
        box.Children.Add(preview);
        var name = new TextBlock { Text = title, FontFamily = Charte.Body, FontSize = 15, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, Margin = new Thickness(0, 8, 0, 0) };
        box.Children.Add(name);
        var state = locked is not null ? "🔒 " + locked : selected ? "✓ choisi" : "";
        var detail = Charte.Body14(note, muted: true);
        detail.FontSize = 12;
        detail.Margin = new Thickness(0, 2, 0, 0);
        box.Children.Add(detail);
        if (state.Length > 0)
        {
            var tag = new TextBlock { Text = state, FontFamily = Charte.Body, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = locked is not null ? Charte.MutedBrush : Charte.ActionBrush, Margin = new Thickness(0, 4, 0, 0) };
            box.Children.Add(tag);
        }

        var outer = Charte.Card3(box, padding: 10, fill: null);
        outer.Width = 214;
        outer.Margin = new Thickness(0, 0, 12, 12);
        if (locked is not null) { outer.Opacity = 0.6; outer.Cursor = Cursors.No; outer.ToolTip = $"Se débloque avec ta série : {locked}."; }
        else
        {
            outer.Cursor = Cursors.Hand;
            outer.ToolTip = selected ? "Thème choisi" : "Choisir ce thème";
            outer.MouseLeftButtonUp += (_, _) => onClick();
            Motion.HoverLift(outer, 2);
        }
        if (selected) ((Border)outer.Children[^1]).BorderBrush = Charte.ActionBrush;
        return outer;
    }
}
