using NemoPc.Core.Locking;
using NemoPc.Core.Remote;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class SessionDurationAndConsentTests
{
    [Fact]
    public void Ancien_etat_sans_accord_reste_intact_et_le_choix_est_reversible()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nemo-consent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "state.json");
        try
        {
            File.WriteAllText(path, "{\"Handled\":{\"ancienne\":\"2020-01-01T00:00:00+00:00\"},\"LockPrefs\":{\"LockEnabled\":true},\"DonneeHistorique\":{\"valeur\":42}} ");
            var state = new StateStore(path);
            Assert.False(state.SessionLockOptIn);
            state.SetSessionLockOptIn(true);
            var reopened = new StateStore(path);
            Assert.True(reopened.SessionLockOptIn);
            Assert.Contains("ancienne", reopened.Handled);
            Assert.True(reopened.LoadLockPrefs()!.LockEnabled);
            reopened.SetSessionLockOptIn(false);
            Assert.False(new StateStore(path).SessionLockOptIn);
            Assert.Contains("ancienne", new StateStore(path).Handled);
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(42, json.RootElement.GetProperty("DonneeHistorique").GetProperty("valeur").GetInt32());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Planning_ancien_est_borne_en_lecture_sans_modifier_les_donnees()
    {
        var old = Session("s", Now, 120);
        var plan = PlanOf(true, old);
        var view = Assert.Single(plan.AllSessions);
        Assert.Equal(30, view.Minutes);
        Assert.Equal(Now.AddMinutes(30), view.EndsAt);
        Assert.Equal(120, plan.Days[0].Sessions[0].Minutes);
        Assert.Equal(Now.AddMinutes(120), plan.Days[0].Sessions[0].EndsAt);
        var none = new HashSet<string>();
        Assert.Equal(ActionKind.OfferStart, SessionScheduler.Decide(plan, Now, Now, none, none).Kind);
        Assert.Equal(ActionKind.Start, SessionScheduler.Decide(plan, Now, Now, none, none, new SchedulerOptions { LocalLockOptIn = true }).Kind);
        Assert.Equal(ActionKind.None, SessionScheduler.Decide(plan, Now, Now.AddMinutes(31), none, none, new SchedulerOptions { LocalLockOptIn = true }).Kind);
    }

    [Fact]
    public void Reprise_libre_conserve_son_echeance_apres_redemarrage()
    {
        var run = new FreeResumable(NemoPc.Core.Models.BuildReason.FreeNormal, "url", Now, Deadline: Now.AddMinutes(30));
        Assert.Equal(TimeSpan.FromMinutes(10), run.Remaining(Now.AddMinutes(20), 30));
        Assert.Equal(TimeSpan.Zero, run.Remaining(Now.AddMinutes(31), 30));
        Assert.Equal(TimeSpan.FromMinutes(30), run.Remaining(Now.AddHours(-2), 90));
        Assert.Equal(TimeSpan.FromMinutes(30), (run with { Deadline = null }).Remaining(Now, 90));
    }

    [Fact]
    public void Plafond_serveur_et_reprise_ne_peuvent_pas_elargir_la_borne()
    {
        var old = Session("s", Now, 120);
        Assert.Equal(Now.AddMinutes(30), new LockSession(old, Now, TimeSpan.FromHours(5)).EndsAt);
        Assert.Equal(Now.AddMinutes(10), new LockSession(old, Now, TimeSpan.FromMinutes(10)).EndsAt);
        Assert.Equal(29, SessionScheduler.ResumeMinutes(new ResumableSession(old, "url", Now)));
        Assert.Equal(0, SessionScheduler.ResumeMinutes(new ResumableSession(old, "url", Now.AddMinutes(29))));
        Assert.Equal(5, SessionScheduler.ResumeMinutes(new ResumableSession(old, "url", Now), Now.AddMinutes(25)));
        Assert.Equal(0, SessionScheduler.ResumeMinutes(new ResumableSession(old, "url", Now), Now.AddMinutes(31)));
        Assert.Equal(30, RemoteStartPolicy.ClampMinutes(int.MaxValue));
    }
}
