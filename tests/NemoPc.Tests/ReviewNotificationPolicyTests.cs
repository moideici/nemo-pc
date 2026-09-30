using NemoPc.Core.Models;
using NemoPc.Core.Scheduling;

namespace NemoPc.Tests;

public class ReviewNotificationPolicyTests
{
    private static DateTimeOffset At(int hour, int minute = 0) => new(new DateTime(2026, 9, 30, hour, minute, 0, DateTimeKind.Local));

    private static ReviewSummary Due(int n) => new()
    {
        Date = "2026-09-30",
        Due = n,
        Lists = n > 0 ? new() { new ReviewList { Id = "0123456789abcdef", Title = "Verbes", Due = n } } : new()
    };

    private static Plan SchoolDay(string windowStart) => new()
    {
        Reliable = true,
        Days = new() { new PlanDay { Date = "2026-09-30", SchoolDay = true, Window = new PlanWindow { Start = windowStart, End = "21:00" } } }
    };

    [Fact]
    public void Jour_de_cours_pas_avant_la_fin_des_cours_puis_une_fois_libre()
    {
        var plan = SchoolDay("17:25");
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(5), plan, At(12), null, busy: false), "en plein cours ou a midi");
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(5), plan, At(17, 24), null, busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(5), plan, At(17, 25), null, busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(5), plan, At(19), null, busy: false));
    }

    [Fact]
    public void Jour_sans_cours_des_neuf_heures()
    {
        var plan = new Plan { Reliable = true, Days = new() { new PlanDay { Date = "2026-09-30", SchoolDay = false } } };
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(5), plan, At(8, 59), null, busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(5), plan, At(9), null, busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(5), null, At(10), null, busy: false), "sans planning : meme regle qu'un jour libre");
    }

    [Fact]
    public void Une_seule_notification_par_jour()
    {
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(5), null, At(10), "2026-09-30", busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(5), null, At(10), "2026-09-29", busy: false), "hier ne compte pas");
    }

    [Fact]
    public void Jamais_sans_notion_due_pendant_un_verrou_ou_trop_tard()
    {
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(0), null, At(10), null, busy: false));
        Assert.False(ReviewNotificationPolicy.ShouldNotify(null, null, At(10), null, busy: false));
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(5), null, At(10), null, busy: true));
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(5), null, At(21, 31), null, busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(5), null, At(21, 30), null, busy: false));
    }

    [Fact]
    public void Le_resume_du_serveur_se_lit_tel_quel()
    {
        var json = "{\"date\":\"2026-09-30\",\"due\":3,\"lists\":[{\"id\":\"0123456789abcdef\",\"title\":\"Verbes\",\"subject\":\"Anglais\",\"due\":3,\"since\":\"2026-09-29T08:00:00.000Z\"}]}";
        var summary = System.Text.Json.JsonSerializer.Deserialize<ReviewSummary>(json, Plan.Json)!;
        Assert.Equal(3, summary.Due);
        Assert.Equal("Verbes", summary.Lists[0].Title);
        var day = System.Text.Json.JsonSerializer.Deserialize<PlanDay>("{\"date\":\"2026-09-30\",\"schoolDay\":true,\"window\":{\"start\":\"17:25\",\"end\":\"21:00\"},\"sessions\":[]}", Plan.Json)!;
        Assert.Equal("17:25", day.Window!.Start);
    }
}
