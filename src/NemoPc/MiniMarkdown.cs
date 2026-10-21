using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NemoPc;

/// <summary>
/// Un rendu Markdown minimal pour les réponses de Phiby (panneau étroit) : paragraphes, listes à puces ou numérotées, titres, blocs de code, **gras**,
/// *italique* et `code`. Pas de HTML, pas de lien cliquable, pas d'image : un texte de modèle n'ouvre jamais rien tout seul.
/// </summary>
internal static class MiniMarkdown
{
    public static StackPanel Render(string text, Brush ink, double size = 14)
    {
        var panel = new StackPanel();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        var code = new List<string>();
        var inCode = false;

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            panel.Children.Add(Block(string.Join(' ', paragraph), ink, size, new Thickness(0, 0, 0, 6)));
            paragraph.Clear();
        }

        foreach (var raw in lines)
        {
            if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    panel.Children.Add(CodeBlock(string.Join('\n', code), ink, size));
                    code.Clear();
                }
                else FlushParagraph();
                inCode = !inCode;
                continue;
            }
            if (inCode) { code.Add(raw); continue; }

            var line = raw.TrimEnd();
            if (line.Length == 0) { FlushParagraph(); continue; }
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                FlushParagraph();
                var heading = Block("**" + trimmed.TrimStart('#').Trim() + "**", ink, size + 1, new Thickness(0, 4, 0, 4));
                panel.Children.Add(heading);
            }
            else if (IsBullet(trimmed, out var rest, out var marker))
            {
                FlushParagraph();
                var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = marker, Foreground = ink, FontFamily = Charte.Body, FontSize = size });
                var content = Block(rest, ink, size, new Thickness(0));
                Grid.SetColumn(content, 1);
                row.Children.Add(content);
                panel.Children.Add(row);
            }
            else paragraph.Add(trimmed);
        }
        if (inCode && code.Count > 0) panel.Children.Add(CodeBlock(string.Join('\n', code), ink, size));
        FlushParagraph();
        return panel;
    }

    private static bool IsBullet(string line, out string rest, out string marker)
    {
        rest = "";
        marker = "•";
        if (line.Length > 2 && (line[0] is '-' or '*' or '•') && line[1] == ' ') { rest = line[2..]; return true; }
        var dot = line.IndexOf('.');
        if (dot is > 0 and <= 3 && line[..dot].All(char.IsDigit) && line.Length > dot + 1 && line[dot + 1] == ' ')
        {
            marker = line[..(dot + 1)];
            rest = line[(dot + 2)..];
            return true;
        }
        return false;
    }

    private static TextBlock Block(string markdown, Brush ink, double size, Thickness margin)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ink, FontFamily = Charte.Body, FontSize = size, Margin = margin, LineHeight = size * 1.45 };
        foreach (var inline in Inlines(markdown, ink, size)) block.Inlines.Add(inline);
        return block;
    }

    private static Border CodeBlock(string code, Brush ink, double size) => new()
    {
        Background = Charte.B(Charte.IsDark ? System.Windows.Media.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0x14, 0, 0, 0)),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 2, 0, 8),
        Child = new TextBlock { Text = code, Foreground = ink, FontFamily = Charte.Mono, FontSize = size - 1, TextWrapping = TextWrapping.Wrap }
    };

    /// <summary>**gras**, *italique* et `code` ; un marqueur jamais refermé reste du texte.</summary>
    internal static List<Inline> Inlines(string text, Brush ink, double size)
    {
        var result = new List<Inline>();
        var buffer = new System.Text.StringBuilder();
        void Flush()
        {
            if (buffer.Length == 0) return;
            result.Add(new Run(buffer.ToString()));
            buffer.Clear();
        }
        var i = 0;
        while (i < text.Length)
        {
            if (Match(text, i, "**", out var bold, out var next)) { Flush(); result.Add(new Run(bold) { FontWeight = FontWeights.Bold }); i = next; continue; }
            if (Match(text, i, "`", out var mono, out next)) { Flush(); result.Add(new Run(mono) { FontFamily = Charte.Mono, FontSize = size - 1 }); i = next; continue; }
            if (text[i] == '*' && Match(text, i, "*", out var italic, out next) && italic.Length > 0 && italic[0] != ' ') { Flush(); result.Add(new Run(italic) { FontStyle = FontStyles.Italic }); i = next; continue; }
            buffer.Append(text[i++]);
        }
        Flush();
        return result;
    }

    private static bool Match(string text, int at, string marker, out string inner, out int next)
    {
        inner = "";
        next = at;
        if (string.CompareOrdinal(text, at, marker, 0, marker.Length) != 0) return false;
        var end = text.IndexOf(marker, at + marker.Length, StringComparison.Ordinal);
        if (end < 0 || end == at + marker.Length) return false;
        inner = text.Substring(at + marker.Length, end - at - marker.Length);
        next = end + marker.Length;
        return true;
    }
}
