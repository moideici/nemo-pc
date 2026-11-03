using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Réglages → Apparence : le thème d'écran. Les 17 thèmes du site, débloqués par la SÉRIE DE JOURS ; « Auto » prend le dernier débloqué, ou on en choisit un précis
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
        var applied = NativeThemes.Resolve(choice, streak);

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
        page.Children.Add(Ui.Hint($"Thème appliqué en ce moment : {applied.Name}. Les couleurs, le rayon des coins, l'épaisseur des traits et l'ombre suivent le thème ; une ombre floue ou un fond quadrillé du site sont simplifiés dans l'app.", 4));
        return page;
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
