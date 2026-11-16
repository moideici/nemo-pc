using System.Runtime.CompilerServices;
using NemoPc.Core.Locking;
using NemoPc.Core.Startup;

namespace NemoPc.Tests;

/// <summary>Audit d'accessibilité WCAG 2.2 du 15/11 (N-1 zoom, N-2 automatisation et focus) : ce qui se vérifie sans fenêtre.</summary>
public class AccessibilityTests
{
    [Theory]
    [InlineData(true, false, "OemPlus", ZoomCommand.In)]
    [InlineData(true, false, "Add", ZoomCommand.In)]
    [InlineData(true, false, "OemMinus", ZoomCommand.Out)]
    [InlineData(true, false, "Subtract", ZoomCommand.Out)]
    [InlineData(true, false, "D0", ZoomCommand.Reset)]
    [InlineData(true, false, "NumPad0", ZoomCommand.Reset)]
    public void Ctrl_plus_moins_zero_zooment(bool ctrl, bool alt, string key, ZoomCommand expected) => Assert.Equal(expected, WebZoomPolicy.Command(ctrl, alt, key));

    [Theory]
    [InlineData(false, false, "OemPlus")]   // + seul : on tape dans la page
    [InlineData(true, true, "D0")]          // AltGr+0 (« @ » sur un clavier français) : jamais un zoom
    [InlineData(true, false, "P")]          // Ctrl+P reste coupé (impression)
    [InlineData(true, false, "N")]          // Ctrl+N reste coupé (nouvelle fenêtre)
    public void Les_autres_touches_ne_zooment_pas(bool ctrl, bool alt, string key) => Assert.Null(WebZoomPolicy.Command(ctrl, alt, key));

    [Fact]
    public void Paliers_de_zoom_bornes_et_retour()
    {
        Assert.Equal(1.1, WebZoomPolicy.Apply(1.0, ZoomCommand.In));
        Assert.Equal(1.25, WebZoomPolicy.Apply(1.1, ZoomCommand.In));
        Assert.Equal(0.9, WebZoomPolicy.Apply(1.0, ZoomCommand.Out));
        Assert.Equal(3.0, WebZoomPolicy.Apply(3.0, ZoomCommand.In));
        Assert.Equal(0.5, WebZoomPolicy.Apply(0.5, ZoomCommand.Out));
        Assert.Equal(1.25, WebZoomPolicy.Apply(2.0, ZoomCommand.Reset, 1.25));
        Assert.Equal("Zoom 125 %", WebZoomPolicy.Spoken(1.25));
    }

    [Theory]
    [InlineData("normal", 1.0)]
    [InlineData("large", 1.1)]
    [InlineData("xlarge", 1.25)]
    [InlineData(null, 1.0)]
    public void Zoom_de_depart_selon_le_confort_du_profil(string? text, double expected) => Assert.Equal(expected, WebZoomPolicy.ForComfort(text));

    [Fact]
    public void Le_compte_a_rebours_n_est_annonce_qu_aux_paliers()
    {
        Assert.Equal("Il reste 10 minutes de séance.", LockBarPolicy.CountdownAnnouncement(TimeSpan.FromSeconds(601), TimeSpan.FromSeconds(600)));
        Assert.Equal("Il reste 5 minutes de séance.", LockBarPolicy.CountdownAnnouncement(TimeSpan.FromSeconds(301), TimeSpan.FromSeconds(299)));
        Assert.Equal("Il reste une minute de séance.", LockBarPolicy.CountdownAnnouncement(TimeSpan.FromSeconds(61), TimeSpan.FromSeconds(60)));
        Assert.Null(LockBarPolicy.CountdownAnnouncement(TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(599)));
        Assert.Null(LockBarPolicy.CountdownAnnouncement(TimeSpan.FromSeconds(1200), TimeSpan.FromSeconds(1199)));
        Assert.Null(LockBarPolicy.CountdownAnnouncement(TimeSpan.FromSeconds(1), TimeSpan.Zero));
    }

    [Fact]
    public void L_anneau_de_focus_est_lisible_pour_les_six_accents_en_clair_et_en_sombre()
    {
        foreach (var (hex, _) in NativeAppearance.Accents)
        {
            var light = NativeAppearance.ReadableAccent(hex, dark: false);
            var dark = NativeAppearance.ReadableAccent(hex, dark: true);
            Assert.True(NativeAppearance.Contrast(light, NativeAppearance.Light.Bg) >= 4.5, $"{hex} clair : {NativeAppearance.Contrast(light, NativeAppearance.Light.Bg):0.00}");
            Assert.True(NativeAppearance.Contrast(light, NativeAppearance.Light.Card) >= 4.5);
            Assert.True(NativeAppearance.Contrast(dark, NativeAppearance.Dark.Bg) >= 4.5, $"{hex} sombre : {NativeAppearance.Contrast(dark, NativeAppearance.Dark.Bg):0.00}");
            Assert.True(NativeAppearance.Contrast(dark, NativeAppearance.Dark.Neutral) >= 4.5);
        }
        Assert.Equal("#3B64B1", NativeAppearance.ReadableAccent("#4F8CFF", dark: false)); // même valeur que le site (appearance.js)
    }

    private static string Source(string relative, [CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", relative)));

    [Theory]
    [InlineData("Locking/LockWindow.cs")]
    [InlineData("Locking/DocsWindow.cs")]
    [InlineData("PhibyWindow.cs")]
    public void Chaque_fenetre_web_permet_le_zoom_sans_rouvrir_les_touches_du_navigateur(string file)
    {
        var src = Source(file);
        Assert.Contains("IsZoomControlEnabled = true", src);
        Assert.DoesNotContain("IsZoomControlEnabled = false", src);
        Assert.Contains("AreBrowserAcceleratorKeysEnabled = false", src);
        Assert.Contains("WebZoom.Attach(_web", src);
    }

    [Fact]
    public void Pastilles_et_compte_a_rebours_du_verrou_ont_un_nom_qui_dit_leur_valeur()
    {
        var src = Source("Locking/LockWindow.cs");
        Assert.Contains("\"Matière en cours : \" + label", src);
        Assert.Contains("AutomationProperties.SetName(_countdown, \"Temps restant du verrou : \" + _countdown.Text)", src);
        Assert.Contains("AutomationProperties.SetLiveSetting(_spoken, AutomationLiveSetting.Polite)", src);
        Assert.Contains("CountdownAnnouncement", src);
    }
}
