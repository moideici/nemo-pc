using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class DiagnosticReportTests
{
    [Theory]
    [InlineData("GET https://nemo.test/api/plan?key=abc123&x=1", "GET https://nemo.test/api/plan?key=***&x=1")]
    [InlineData("Authorization: Bearer abcdefghijkl", "Authorization: Bearer ***")]
    [InlineData("clé sk-abcdefgh12345678 refusée", "clé *** refusée")]
    [InlineData("rien de sensible ici", "rien de sensible ici")]
    public void Les_secrets_sont_retires(string input, string expected) => Assert.Equal(expected, DiagnosticReport.Redact(input));

    [Fact]
    public void Le_rapport_range_les_erreurs_et_ne_laisse_aucun_jeton()
    {
        var report = DiagnosticReport.Build("0.1.42", "03/11 17:02", "Hors ligne : https://nemo.test/api/plan?key=SECRET", [
            "2026-11-03 17:00 ERR  Phiby : test impossible : quota",
            "2026-11-03 17:01 WARN Planning non rafraîchi (key=SECRET)",
            "2026-11-03 17:02 ERR  Autre chose"], new DateTimeOffset(2026, 11, 3, 17, 5, 0, TimeSpan.Zero));
        Assert.Contains("Version : 0.1.42", report);
        Assert.Contains("Dernière synchro du planning : 03/11 17:02", report);
        Assert.DoesNotContain("SECRET", report);
        var phiby = report.IndexOf("erreurs de Phiby", StringComparison.Ordinal);
        var sync = report.IndexOf("erreurs de synchro", StringComparison.Ordinal);
        var quota = report.IndexOf("quota", StringComparison.Ordinal);
        Assert.True(phiby < quota && quota < sync);
        Assert.Contains("Autres erreurs", report);
    }

    [Fact]
    public void Sans_rien_a_dire()
    {
        var report = DiagnosticReport.Build(null, null, null, [], DateTimeOffset.UtcNow);
        Assert.Contains("locale", report);
        Assert.Contains("jamais", report);
        Assert.Contains("aucune", report);
    }
}
