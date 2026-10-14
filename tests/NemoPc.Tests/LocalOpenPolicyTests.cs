using NemoPc.Core.Focus;

namespace NemoPc.Tests;

public class LocalOpenPolicyTests
{
    [Theory]
    [InlineData("https://nemo.moideici.tech", "https://nemo.moideici.tech")]
    [InlineData("https://NEMO.moideici.tech/", "https://nemo.moideici.tech")]
    [InlineData("https://nemo.moideici.tech/planning?key=x", "https://nemo.moideici.tech")]
    [InlineData("http://localhost:8787/a", "http://localhost:8787")]
    public void L_origine_est_schema_hote_et_port(string url, string expected) => Assert.Equal(expected, LocalOpenPolicy.OriginOf(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pas une adresse")]
    [InlineData("ftp://nemo.moideici.tech")]
    [InlineData("file:///C:/x")]
    public void Une_adresse_inutilisable_n_a_pas_d_origine(string? url) => Assert.Null(LocalOpenPolicy.OriginOf(url));

    [Fact]
    public void Seul_le_site_nemo_configure_peut_demander_l_ouverture()
    {
        const string server = "https://nemo.moideici.tech";
        Assert.True(LocalOpenPolicy.IsAllowed("https://nemo.moideici.tech", server));
        Assert.True(LocalOpenPolicy.IsAllowed("https://NEMO.moideici.tech", server + "/"));
        Assert.False(LocalOpenPolicy.IsAllowed(null, server), "pas d'Origin : refusé");
        Assert.False(LocalOpenPolicy.IsAllowed("", server));
        Assert.False(LocalOpenPolicy.IsAllowed("https://evil.example", server));
        Assert.False(LocalOpenPolicy.IsAllowed("https://nemo.moideici.tech.evil.example", server), "un hôte qui commence pareil n'est pas le site");
        Assert.False(LocalOpenPolicy.IsAllowed("http://nemo.moideici.tech", server), "autre schéma = autre origine");
        Assert.False(LocalOpenPolicy.IsAllowed("https://nemo.moideici.tech:8443", server), "autre port = autre origine");
        Assert.False(LocalOpenPolicy.IsAllowed("https://nemo.moideici.tech", null), "serveur non configuré : jamais");
    }
}
