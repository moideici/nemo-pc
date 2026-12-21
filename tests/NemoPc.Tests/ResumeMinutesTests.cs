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
        => Assert.Equal(0, SessionScheduler.ResumeMinutes(After(90)));

    [Fact]
    public void La_reprise_ne_rallonge_pas_une_seance_presque_finie()
        => Assert.Equal(1, SessionScheduler.ResumeMinutes(After(28, planned: 30)));

    [Fact]
    public void Jamais_plus_que_la_duree_prevue()
    {
        Assert.Equal(29, SessionScheduler.ResumeMinutes(After(0)));
        Assert.Equal(29, SessionScheduler.ResumeMinutes(After(-5)));
    }

    [Fact]
    public void Seance_courte_ne_depasse_pas_sa_duree()
        => Assert.Equal(1, SessionScheduler.ResumeMinutes(After(6, planned: 8)));

    [Fact]
    public void Redemarrage_du_PC_et_horloge_reculee_ne_donnent_jamais_plus_de_30_minutes()
    {
        // PC redémarré 10 minutes après le début, puis horloge remise 2 heures en arrière : la reprise reste bornée.
        var resumable = After(10, planned: 90);
        Assert.True(SessionScheduler.ResumeMinutes(resumable, Start.AddMinutes(10)) <= 19);
        Assert.True(SessionScheduler.ResumeMinutes(resumable, Start.AddHours(-2)) <= 30);
        Assert.Equal(0, SessionScheduler.ResumeMinutes(resumable, Start.AddMinutes(31)));
    }
}
