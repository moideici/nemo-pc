using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

/// <summary>Reprise d'une séance interrompue (15/11/2026) : seulement le temps qu'il restait.</summary>
public class ResumeMinutesTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 15, 13, 0, 0, TimeSpan.FromHours(1));

    private static ResumableSession After(int minutesDone, int planned = 120) =>
        new(Session("2026-11-15T13:00", Start, planned), "https://nemo.example.org/exercise/0123456789abcdef", Start.AddMinutes(minutesDone));

    [Fact]
    public void Rend_le_temps_restant_pas_la_duree_complete()
        => Assert.Equal(30, SessionScheduler.ResumeMinutes(After(90)));

    [Fact]
    public void Au_moins_dix_minutes_quand_presque_tout_est_fait()
        => Assert.Equal(10, SessionScheduler.ResumeMinutes(After(118)));

    [Fact]
    public void Jamais_plus_que_la_duree_prevue()
    {
        Assert.Equal(120, SessionScheduler.ResumeMinutes(After(0)));
        Assert.Equal(120, SessionScheduler.ResumeMinutes(After(-5)));
    }

    [Fact]
    public void Seance_courte_ne_depasse_pas_sa_duree()
        => Assert.Equal(8, SessionScheduler.ResumeMinutes(After(7, planned: 8)));
}
