using NemoPc.Core.Ai;
using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>Double écran « parfait » (15/11/2026) : outils sur le 2e écran, écrans qui bougent en pleine séance.</summary>
public class DualScreenAsideTests
{
    private const string Server = "https://nemo.example.org";
    private static ScreenInfo Main => new(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), true);
    private static ScreenInfo Side => new(@"\\.\DISPLAY2", new PixelRect(1920, 0, 2560, 1440), false);
    private static ScreenInfo Third => new(@"\\.\DISPLAY3", new PixelRect(-1280, 0, 1280, 1024), false);

    [Fact]
    public void Probleme_garde_les_documents_sur_le_plus_grand_autre_ecran()
    {
        var plan = DualScreen.Plan([Main, Third, Side], Main.Name, WorkspaceKind.Problem, userMerged: false);
        Assert.Equal(SideRole.Docs, plan.Side);
        Assert.Equal(Side.Name, plan.DocsScreen);
        Assert.Equal([Third.Name], plan.CoverScreens);
    }

    [Fact]
    public void Regroupe_ou_un_seul_ecran_aucune_seconde_fenetre()
    {
        Assert.Equal(SideRole.None, DualScreen.Plan([Main, Side], Main.Name, WorkspaceKind.Single, userMerged: true).Side);
        Assert.False(DualScreen.Plan([Main], Main.Name, WorkspaceKind.Single, userMerged: false).Split);
    }

    [Fact]
    public void Url_de_la_seconde_fenetre_selon_le_role_et_seulement_sur_un_exercice()
    {
        Assert.Equal("https://nemo.example.org/exercise/0123456789abcdef?step=2#pane=aside",
            DualScreen.SideUrl("https://nemo.example.org/exercise/0123456789abcdef?step=2", Server, SideRole.Aside));
        Assert.EndsWith("#pane=docs", DualScreen.SideUrl("https://nemo.example.org/exercise/0123456789abcdef", Server, SideRole.Docs));
        Assert.Null(DualScreen.SideUrl("https://nemo.example.org/exercise/0123456789abcdef", Server, SideRole.None));
        Assert.Null(DualScreen.SideUrl("https://claude.ai/new", Server, SideRole.Aside));
        Assert.Equal("aside", DualScreen.RoleName(SideRole.Aside));
        Assert.Equal("docs", DualScreen.RoleName(SideRole.Docs));
    }

    [Fact]
    public void Outils_ne_rechargent_pas_a_chaque_etape_documents_si()
    {
        const string step0 = "https://nemo.example.org/exercise/0123456789abcdef?step=0#pane=aside";
        const string step1 = "https://nemo.example.org/exercise/0123456789abcdef?step=1#pane=aside";
        Assert.False(DualScreen.NeedsReload(step0, step1, SideRole.Aside));
        Assert.True(DualScreen.NeedsReload(step0, "https://nemo.example.org/exercise/fedcba9876543210#pane=aside", SideRole.Aside));
        Assert.True(DualScreen.NeedsReload(step0.Replace("aside", "docs"), step1.Replace("aside", "docs"), SideRole.Docs));
        Assert.True(DualScreen.NeedsReload(step0.Replace("aside", "docs"), step0, SideRole.Aside)); // documents -> outils : rechargement
        Assert.True(DualScreen.NeedsReload(null, step0, SideRole.Aside));
    }

    [Fact]
    public void Relais_accepte_la_fenetre_des_outils_et_rien_d_autre_en_plus()
    {
        Assert.Equal("{\"from\":\"aside\"}", DualScreen.SanitizeSync("{\"from\":\"aside\"}"));
        Assert.Equal("{\"step\":3,\"from\":\"work\"}", DualScreen.SanitizeSync("{\"step\":3,\"from\":\"work\",\"html\":\"<b>\"}"));
        Assert.Null(DualScreen.SanitizeSync("{\"from\":\"admin\"}"));
    }

    [Fact]
    public void Ecran_principal_debranche_la_question_passe_sur_l_ecran_principal_restant()
    {
        Assert.Equal(Main.Name, ScreenLayout.ResolveMain([Main, Side], Main.Name));
        var promoted = Side with { Primary = true };
        Assert.Equal(Side.Name, ScreenLayout.ResolveMain([promoted, Third], Main.Name));
        Assert.Equal(Third.Name, ScreenLayout.ResolveMain([Third], Main.Name));
        Assert.Null(ScreenLayout.ResolveMain([], Main.Name));
    }

    [Fact]
    public void Couverture_gardee_tant_que_la_seconde_fenetre_charge()
    {
        Assert.Equal([Side.Name, Third.Name], ScreenLayout.CoverNames([Main, Side, Third], Main.Name, Side.Name, docsLive: false));
        Assert.Equal([Third.Name], ScreenLayout.CoverNames([Main, Side, Third], Main.Name, Side.Name, docsLive: true));
    }
}
