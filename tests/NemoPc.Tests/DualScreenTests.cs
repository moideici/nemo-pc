using System.Text.Json;
using NemoPc.Core.Ai;
using NemoPc.Core.Locking;

namespace NemoPc.Tests;

public class DualScreenTests
{
    private static ScreenInfo Main => new(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), true);
    private static ScreenInfo Side => new(@"\\.\DISPLAY2", new PixelRect(1920, 0, 1920, 1080), false);
    private static ScreenInfo BigSide => new(@"\\.\DISPLAY3", new PixelRect(3840, 0, 2560, 1440), false);

    [Fact]
    public void Un_seul_ecran_rien_ne_change()
    {
        var plan = DualScreen.Plan([Main], Main.Name, WorkspaceKind.Problem, userMerged: false);
        Assert.False(plan.Split);
        Assert.Null(plan.DocsScreen);
        Assert.Empty(plan.CoverScreens);
        Assert.Equal("all", DualScreen.MainRole(plan));
    }

    [Fact]
    public void Tache_simple_sur_deux_ecrans_l_autre_porte_le_suivi_et_les_outils()
    {
        var plan = DualScreen.Plan([Main, Side], Main.Name, WorkspaceKind.Single, userMerged: false);
        Assert.True(plan.Split);
        Assert.Equal(SideRole.Aside, plan.Side);
        Assert.Equal(Side.Name, plan.DocsScreen);
        Assert.Empty(plan.CoverScreens);
        Assert.Equal("work", DualScreen.MainRole(plan));
    }

    [Fact]
    public void Probleme_sur_deux_ecrans_enonce_sur_l_autre_ecran()
    {
        var plan = DualScreen.Plan([Main, Side], Main.Name, WorkspaceKind.Problem, userMerged: false);
        Assert.True(plan.Split);
        Assert.Equal(Side.Name, plan.DocsScreen);
        Assert.Empty(plan.CoverScreens);
        Assert.Equal("work", DualScreen.MainRole(plan));
    }

    [Fact]
    public void Trois_ecrans_l_enonce_prend_le_plus_grand_et_le_reste_est_couvert()
    {
        var plan = DualScreen.Plan([Main, Side, BigSide], Main.Name, WorkspaceKind.Problem, userMerged: false);
        Assert.Equal(BigSide.Name, plan.DocsScreen);
        Assert.Equal([Side.Name], plan.CoverScreens);
    }

    [Fact]
    public void L_eleve_regroupe_sur_un_ecran_le_choix_tient()
    {
        var plan = DualScreen.Plan([Main, Side], Main.Name, WorkspaceKind.Problem, userMerged: true);
        Assert.False(plan.Split);
        Assert.Equal([Side.Name], plan.CoverScreens);
    }

    [Theory]
    [InlineData("""{"type":"workspace","kind":"problem"}""", WorkspaceKind.Problem)]
    [InlineData("""{"type":"workspace","kind":"single"}""", WorkspaceKind.Single)]
    [InlineData("""{"type":"workspace","kind":"n'importe quoi"}""", WorkspaceKind.Single)]
    [InlineData("""{"type":"workspace"}""", WorkspaceKind.Single)]
    [InlineData("""{"type":"workspace","kind":3}""", WorkspaceKind.Single)]
    public void Le_message_workspace_inconnu_donne_toujours_Single(string json, WorkspaceKind expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, DualScreen.ParseKind(doc.RootElement));
    }

    [Fact]
    public void L_url_de_l_enonce_part_de_l_url_courante_de_confiance_jamais_de_la_page()
    {
        const string server = "https://nemo.example.org";
        var url = DualScreen.DocsUrl("https://nemo.example.org/exercise/0123456789abcdef", server);
        Assert.Equal("https://nemo.example.org/exercise/0123456789abcdef#pane=docs", url);
        Assert.Null(DualScreen.DocsUrl("https://evil.example.org/exercise/0123456789abcdef", server));
        Assert.Null(DualScreen.DocsUrl("https://nemo.example.org/admin", server));
        Assert.Null(DualScreen.DocsUrl(null, server));
    }

    [Fact]
    public void La_synchronisation_ne_garde_que_les_champs_connus_et_bornes()
    {
        var clean = DualScreen.SanitizeSync("""{"doc":2,"scroll":0.4,"zoom":1.25,"step":3,"hl":" 504 Wh ","from":"work","cmd":"rm -rf","url":"http://x"}""");
        Assert.NotNull(clean);
        using var doc = JsonDocument.Parse(clean!);
        var r = doc.RootElement;
        Assert.Equal(2, r.GetProperty("doc").GetInt32());
        Assert.Equal(0.4, r.GetProperty("scroll").GetDouble());
        Assert.Equal(1.25, r.GetProperty("zoom").GetDouble());
        Assert.Equal(3, r.GetProperty("step").GetInt32());
        Assert.Equal("504 Wh", r.GetProperty("hl").GetString());
        Assert.Equal("work", r.GetProperty("from").GetString());
        Assert.False(r.TryGetProperty("cmd", out _));
        Assert.False(r.TryGetProperty("url", out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"doc":99,"zoom":9,"scroll":-1}""")]
    [InlineData("""{"cmd":"x"}""")]
    public void La_synchronisation_invalide_est_refusee(string? raw) => Assert.Null(DualScreen.SanitizeSync(raw));

    [Fact]
    public void Un_message_trop_gros_est_refuse()
        => Assert.Null(DualScreen.SanitizeSync("{\"hl\":\"" + new string('a', DualScreen.MaxSyncBytes) + "\"}"));
}
