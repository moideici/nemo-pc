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
        var festive = AppThemes.ActiveFestive;
        page.Children.Add(Ui.Panel("Couleur d'accent", "Boutons, sélections, progression. Le clair ou le sombre suit Windows ; c'est le seul réglage de couleur.", AccentPicker(rebuild), Charte.Jaune));
        page.Children.Add(FestivePanel(festive, rebuild));
        page.Children.Add(ChoicePanel("Animations", "Aucune, discrètes ou plus marquées sur l'accueil.",
            [("none", "Aucune"), ("sobre", "Sobre"), ("marked", "Marquée")],
            LocalPrefs.Current.AnimLevel, AppThemes.SetAnimLevel, rebuild, Charte.Vert));
        return page;
    }

    /// <summary>Six pastilles d'accent : la choisie est cerclée ; un clic l'applique tout de suite (les mêmes couleurs que le site et l'app Android).</summary>
    private static UIElement AccentPicker(Action rebuild)
    {
        var current = NativeAppearance.NormalizeAccent(LocalPrefs.Current.Accent);
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        foreach (var (hex, name) in NativeAppearance.Accents)
        {
            var selected = hex == current;
            var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), Margin = new Thickness(0, 0, 10, 0) };
            var label = new TextBlock { Text = name, FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Charte.InkBrush, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dot);
            row.Children.Add(label);
            var chip = new Border
            {
                Child = row, Padding = new Thickness(8, 6, 16, 6), Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(Charte.PillRadius), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(selected ? 2 : 1), BorderBrush = selected ? Charte.InkBrush : Charte.LineBrush, Background = Charte.CardBrush,
                ToolTip = selected ? $"{name} (choisi)" : $"Choisir {name}"
            };
            var chosen = hex;
            chip.MouseLeftButtonUp += (_, _) => { AppThemes.SetAccent(chosen); rebuild(); };
            Motion.HoverLift(chip, 1);
            wrap.Children.Add(chip);
        }
        return wrap;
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
        var toggle = new CheckBox { Content = "Activer automatiquement les fêtes", IsChecked = on, Foreground = Charte.InkBrush, FontFamily = Charte.Body, FontWeight = FontWeights.Bold };
        toggle.Click += (_, _) => { AppThemes.SetFestive(toggle.IsChecked == true); rebuild(); };
        content.Children.Add(toggle);
        var today = AppThemes.Today();
        var year = today.Year;
        string status;
        if (!on) status = "Coupé : l'interface ne change pas pendant les fêtes.";
        else if (active is not null)
        {
            var win = new[] { year - 1, year, year + 1 }.SelectMany(NativeThemeEvents.Windows).First(w => w.Id == active.Id && w.Contains(today));
            status = $"En ce moment : {active.Name}, jusqu'au {win.To.ToString("d MMMM", Fr)} inclus. Ensuite, l'interface revient à la normale.";
        }
        else status = "Aucune fête en ce moment.";
        content.Children.Add(Ui.Hint(status, 6));

        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var ev in NativeThemeEvents.Catalog.OrderBy(e => NativeThemeEvents.WindowOf(e, year)?.From ?? DateOnly.MaxValue))
            list.Children.Add(FestiveRow(ev, year, isActive: on && active?.Id == ev.Id));
        content.Children.Add(list);
        return Ui.Panel("Mode fêtes", "21 fêtes dans l'année (Noël, Halloween, Pâques, Nouvel an chinois…) : pendant la fête et un jour de chaque côté, leur thème passe au-dessus, même un thème choisi. Dates de Paris.",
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
        names.Children.Add(new TextBlock { Text = ev.Name, FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.ExtraBold, Foreground = isActive ? new SolidColorBrush(Charte.EncreFixe) : Charte.InkBrush });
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
}
