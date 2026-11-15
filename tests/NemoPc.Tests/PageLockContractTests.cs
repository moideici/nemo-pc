using NemoPc.Core.Locking;
using Xunit;

namespace NemoPc.Tests;

public class PageLockContractTests
{
    private static readonly DateTimeOffset End = DateTimeOffset.FromUnixTimeMilliseconds(1794744000000);

    [Fact]
    public void InitScript_PoseLeContratEnMillisecondes()
        => Assert.Equal("window.NEMO_LOCK={endsAt:1794744000000};", PageLockContract.InitScript(End));

    [Fact]
    public void InitScript_SansFin_RetireLeContrat()
        => Assert.Contains("delete window.NEMO_LOCK", PageLockContract.InitScript(null));

    [Fact]
    public void UpdateScript_PrevientLaPageOuverte()
    {
        var s = PageLockContract.UpdateScript(End);
        Assert.Contains("window.NEMO_LOCK={endsAt:1794744000000};", s);
        Assert.Contains("new CustomEvent('nemo:lock',{detail:{endsAt:1794744000000}})", s);
    }

    [Fact]
    public void UpdateScript_SansFin_EnvoieNull()
    {
        var s = PageLockContract.UpdateScript(null);
        Assert.Contains("detail:{endsAt:null}", s);
        Assert.DoesNotContain("window.NEMO_LOCK={", s);
    }

    [Fact]
    public void EndsAtLiteral_IndependantDeLaCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");
            Assert.Equal("1794744000000", PageLockContract.EndsAtLiteral(End));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }
}
