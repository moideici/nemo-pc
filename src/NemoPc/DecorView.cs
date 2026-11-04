using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Le décor de la fête en cours (sapin qui se décore, cadeaux, feux d'artifice…) : le dessin du site, rendu nativement par <see cref="SvgScene"/>, avec sa légende. La progression vient du site
/// (voir <see cref="DecorProgress"/>) ; le décor est figé (pas d'animation) : cela respecte « Réduire les animations » sans réglage de plus. Jamais d'exception : sans décor, rien ne s'affiche.
/// </summary>
internal static class DecorView
{
    private static DecorCatalog? _catalog;

    public static DecorCatalog Catalog => _catalog ??= LoadCatalog();

    private static DecorCatalog LoadCatalog()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("decors.json.gz");
            return stream is null ? DecorCatalog.Empty : DecorCatalog.LoadGzip(stream);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Log.Warn("Décors de fête illisibles : " + ex.Message);
            return DecorCatalog.Empty;
        }
    }

    /// <summary>La progression de l'élève pour cette fête cette année (copie locale du serveur).</summary>
    public static DecorProgress ProgressOf(string eventId, int year) =>
        LocalPrefs.Current.Decor.TryGetValue(DecorProgress.Key(eventId, year), out var p) ? p : DecorProgress.Zero;

    /// <summary>Met à jour la copie locale avec celle du serveur (maximum par compteur) ; renvoie vrai si quelque chose a changé.</summary>
    public static bool Absorb(IReadOnlyDictionary<string, DecorProgress> remote)
    {
        var merged = DecorProgress.MergeAll(LocalPrefs.Current.Decor, remote);
        if (merged.Count == LocalPrefs.Current.Decor.Count && merged.All(kv => LocalPrefs.Current.Decor.TryGetValue(kv.Key, out var mine) && mine == kv.Value)) return false;
        LocalPrefs.Update(p => p with { Decor = merged });
        return true;
    }

    /// <summary>L'image seule (taille en pixels de large), ou null s'il n'y a pas de décor pour cette fête.</summary>
    public static Image? Picture(string eventId, DecorProgress progress, double width)
    {
        var frame = Catalog.FrameFor(eventId, progress);
        if (frame is null || SvgScene.Render(frame.Svg) is not { } drawing) return null;
        var size = SvgScene.SizeOf(frame.Svg);
        var height = size.Width > 0 ? width * size.Height / size.Width : width;
        return new Image { Source = drawing, Width = width, Height = height, Stretch = Stretch.Uniform, SnapsToDevicePixels = true, HorizontalAlignment = HorizontalAlignment.Center };
    }

    /// <summary>La carte du décor pour l'accueil : l'image et sa légende (« Ton sapin : 7 boules, 3 cadeaux »). Null s'il n'y a pas de décor.</summary>
    public static UIElement? Card(NativeThemeEvent ev, int year, double width = 120)
    {
        var progress = ProgressOf(ev.Id, year);
        var picture = Picture(ev.Id, progress, width);
        var frame = Catalog.FrameFor(ev.Id, progress);
        if (picture is null || frame is null) return null;
        var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        box.Children.Add(Ink(Charte.Title($"{ev.Emoji} {ev.Name}", 17)));
        picture.Margin = new Thickness(0, 8, 0, 6);
        box.Children.Add(picture);
        box.Children.Add(new TextBlock { Text = frame.Caption, FontFamily = Charte.Body, FontSize = 13, Foreground = Charte.InkBrush, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        box.Children.Add(new TextBlock { Text = "Chaque bonne réponse et chaque exercice terminé le fait grandir.", FontFamily = Charte.Body, FontSize = 11, Foreground = Charte.MutedBrush, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        return Charte.Card3(box, padding: 16);
    }

    private static T Ink<T>(T text) where T : TextBlock
    {
        text.Foreground = Charte.InkBrush;
        return text;
    }
}
