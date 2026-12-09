using NemoPc.Core.Scheduling;
using NemoPc.Core.Startup;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class AutostartAndDiagnosticTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    [Fact]
    public void La_tache_de_demarrage_nomme_l_utilisateur_sans_quoi_schtasks_exige_un_administrateur()
    {
        var xml = AutostartTask.Xml(@"C:\Apps\Nemo & Co\NemoPc.exe", @"PC\gabor");
        // Le déclencheur d'ouverture de session ET le principal portent l'utilisateur (sinon « Accès refusé » en non-admin).
        Assert.Contains(@"<LogonTrigger>", xml);
        Assert.Equal(2, xml.Split(@"<UserId>PC\gabor</UserId>").Length - 1);
        Assert.Contains("--tray", xml);
        Assert.Contains("Nemo &amp; Co", xml); // échappé
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);
        System.Xml.Linq.XDocument.Parse(xml.Replace("encoding=\"UTF-16\"", "encoding=\"utf-8\"")); // XML bien formé
    }

    [Fact]
    public void ExplainNoLock_dit_pourquoi_un_creneau_actif_ne_verrouille_pas()
    {
        var s = Session("s1", Now.AddMinutes(-5));
        Assert.Contains("NON FIABLE", SessionScheduler.ExplainNoLock(PlanOf(false, s), Now, Now, None));
        Assert.Contains("vieux", SessionScheduler.ExplainNoLock(PlanOf(true, s), Now.AddHours(-30), Now, None));
        Assert.Contains("désactivé", SessionScheduler.ExplainNoLock(PlanOf(true, s), Now, Now, None, new SchedulerOptions { LockEnabled = false }));
        Assert.Contains("suspendu", SessionScheduler.ExplainNoLock(PlanOf(true, s), Now, Now, None, new SchedulerOptions { PausedUntil = Now.AddHours(1) }));
        Assert.Contains("aucun planning", SessionScheduler.ExplainNoLock(null, Now, Now, None));
    }

    [Fact]
    public void ExplainNoLock_est_muet_quand_tout_va_bien_ou_sans_creneau_actif()
    {
        var active = Session("s1", Now.AddMinutes(-5));
        Assert.Null(SessionScheduler.ExplainNoLock(PlanOf(true, active), Now, Now, None, new SchedulerOptions { LocalLockOptIn = true }));
        Assert.Null(SessionScheduler.ExplainNoLock(PlanOf(false, Session("futur", Now.AddHours(3))), Now, Now, None)); // pas de créneau actif
        Assert.Null(SessionScheduler.ExplainNoLock(PlanOf(false, active), Now, Now, new HashSet<string> { "s1" })); // déjà traité
    }

    [Fact]
    public void L_option_refus_du_demarrage_automatique_est_conservee_d_un_lancement_a_l_autre()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nemopc-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "state.json");
            var first = new StateStore(path);
            Assert.False(first.AutostartOptOut);
            first.SetAutostartOptOut(true);
            Assert.True(new StateStore(path).AutostartOptOut);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
