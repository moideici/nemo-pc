using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NemoPc;

/// <summary>
/// Les petits composants de l'interface principale, à la charte : sélecteur à segments, pastilles, séparateurs, pastille d'état. Un seul endroit pour que
/// l'accueil, les réglages et les assistants aient le même vocabulaire visuel (traits d'encre épais, ombre décalée, couleurs franches).
/// </summary>
internal static class Ui
{
    /// <summary>
    /// Un sélecteur à segments : les choix côte à côte, celui du moment plein de couleur. Plus lisible qu'une liste déroulante quand il y a 2 à 5 choix.
    /// <paramref name="onChange"/> reçoit l'indice choisi ; l'élément se redessine tout seul.
    /// </summary>
    public static UIElement Segmented(IReadOnlyList<string> labels, int selected, Action<int> onChange, Color? accent = null, double fontSize = 14)
    {
        var fill = accent ?? Charte.Jaune;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var borders = new List<(Border Box, TextBlock Text)>();
        var current = selected;

        void Paint()
        {
            for (var i = 0; i < borders.Count; i++)
            {
                var on = i == current;
                borders[i].Box.Background = on ? Charte.B(fill) : Charte.CardBrush;
                borders[i].Text.Foreground = on ? Charte.FixedInkBrush : Charte.InkBrush;
                borders[i].Text.FontWeight = on ? FontWeights.ExtraBold : FontWeights.Bold;
            }
        }

        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var text = new TextBlock { Text = labels[i], FontFamily = Charte.Body, FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center };
            var box = new Border
            {
                Child = text, Padding = new Thickness(15, 6, 15, 7), BorderBrush = Charte.LineBrush, Cursor = Cursors.Hand,
                BorderThickness = new Thickness(Charte.Stroke, Charte.Stroke, i == labels.Count - 1 ? Charte.Stroke : 0, Charte.Stroke),
                CornerRadius = new CornerRadius(i == 0 ? Charte.Radius : 0, i == labels.Count - 1 ? Charte.Radius : 0, i == labels.Count - 1 ? Charte.Radius : 0, i == 0 ? Charte.Radius : 0)
            };
            box.MouseLeftButtonUp += (_, _) =>
            {
                if (current == index) return;
                current = index;
                Paint();
                Motion.Pop(box, 1.06, 260);
                onChange(index);
            };
            borders.Add((box, text));
            row.Children.Add(box);
        }
        Paint();
        return new Border { Child = row, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18), Effect = null };
    }

    /// <summary>
    /// Une vraie pastille : coins arrondis à la MOITIÉ de la hauteur, recalculés quand la taille change. (Un rayon énorme comme 999 donne en WPF une forme
    /// de lentille aux bouts pointus, pas une pastille.)
    /// </summary>
    public static T Round<T>(this T border) where T : Border
    {
        border.SizeChanged += (_, e) => border.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return border;
    }

    /// <summary>Une pastille de texte (« par défaut », « en pause »…), sur une couleur de la palette, texte à l'encre fixe.</summary>
    public static Border Tag(string text, Color fill, double fontSize = 12) => new Border
    {
        Background = Charte.B(fill), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2),
        Padding = new Thickness(11, 2, 11, 3), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontFamily = Charte.Body, FontSize = fontSize, FontWeight = FontWeights.Bold, Foreground = Charte.FixedInkBrush, VerticalAlignment = VerticalAlignment.Center }
    }.Round();

    /// <summary>Un point d'état plein (connecté = vert) ou creux (pas connecté).</summary>
    public static Ellipse Dot(bool on, double size = 12) => new()
    {
        Width = size, Height = size, Stroke = Charte.LineBrush, StrokeThickness = 2, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        Fill = on ? Charte.B(Charte.Vert) : Brushes.Transparent
    };

    /// <summary>Un trait fin de séparation.</summary>
    public static Border Divider(double top = 12, double bottom = 12) => new()
    {
        Height = 1, Background = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)), Margin = new Thickness(0, top, 0, bottom)
    };

    /// <summary>Le titre d'un groupe dans une page (petit, en capitales, avec un filet de couleur).</summary>
    public static UIElement GroupTitle(string text, Color accent)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 10) };
        row.Children.Add(new Border { Width = 26, Height = 8, CornerRadius = new CornerRadius(4), Background = Charte.B(accent), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Charte.Title(text, 19));
        return row;
    }

    /// <summary>Un texte d'aide en gris, plus petit, sur plusieurs lignes.</summary>
    public static TextBlock Hint(string text, double top = 6)
    {
        var block = Charte.Body14(text, muted: true);
        block.FontSize = 13;
        block.Margin = new Thickness(0, top, 0, 0);
        return block;
    }

    /// <summary>Les boutons d'une ligne : alignés à gauche, retour à la ligne si la fenêtre est étroite.</summary>
    public static WrapPanel Buttons(params Button[] buttons)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 8);
            panel.Children.Add(button);
        }
        return panel;
    }

    /// <summary>Un bouton plus petit pour les lignes de liste (comptes, étapes).</summary>
    public static Button Small(string text, ButtonKind kind = ButtonKind.Secondary)
    {
        var button = Charte.MakeButton(text, kind);
        button.FontSize = 13;
        button.Padding = new Thickness(12, 4, 12, 5);
        return button;
    }

    /// <summary>Une carte avec un titre, un texte et du contenu libre ; <paramref name="fill"/> la colore (le texte passe alors à l'encre fixe).</summary>
    public static Grid Panel(string title, string? description, UIElement? content = null, Color? fill = null, double bottom = 18)
    {
        var box = new StackPanel();
        var heading = Charte.Title(title, 20);
        if (fill is not null) heading.Foreground = Charte.FixedInkBrush;
        box.Children.Add(heading);
        if (!string.IsNullOrEmpty(description))
        {
            var copy = Charte.Body14(description, muted: fill is null);
            if (fill is not null) copy.Foreground = Charte.FixedInkBrush;
            copy.Margin = new Thickness(0, 8, 0, 0);
            box.Children.Add(copy);
        }
        if (content is not null)
        {
            if (content is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 12, 0, 0);
            box.Children.Add(content);
        }
        var card = Charte.Card3(box, padding: 20, fill: fill);
        card.Margin = new Thickness(0, 0, 0, bottom);
        return card;
    }
}
