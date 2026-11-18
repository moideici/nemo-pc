using NemoPc.Core.Api;
using NemoPc.Core.Models;

namespace NemoPc.Tests;

public class RecentExercisePolicyTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 18, 18, 30, 0, TimeSpan.Zero);

    private static RecentExercise Ex(string id, DateTimeOffset at) => new() { Id = id, ExerciseUrl = "https://nemo/e/" + id, CreatedAt = at };

    [Fact]
    public void Lheure_du_pc_est_convertie_sur_celle_du_serveur()
    {
        Assert.Equal(T.AddMinutes(3), RecentExercisePolicy.ToServerTime(T, TimeSpan.FromMinutes(3)));   // PC en retard de 3 min
        Assert.Equal(T.AddMinutes(-2), RecentExercisePolicy.ToServerTime(T, TimeSpan.FromMinutes(-2))); // PC en avance de 2 min
    }

    [Fact]
    public void Une_publication_plus_ancienne_que_la_demande_est_ecartee()
    {
        // Le PC a lancé sa demande à 18:30 (heure serveur) : la session publiée à 18:27 est celle d'un autre créneau.
        var recent = RecentExercisePolicy.PublishedSince([Ex("ancienne", T.AddMinutes(-3)), Ex("nouvelle", T.AddMinutes(1))], T);
        Assert.Equal(["nouvelle"], recent.Select(e => e.Id));
    }

    [Fact]
    public void La_plus_recente_vient_en_premier_et_une_liste_vide_reste_vide()
    {
        var recent = RecentExercisePolicy.PublishedSince([Ex("a", T.AddMinutes(1)), Ex("b", T.AddMinutes(5)), Ex("c", T.AddMinutes(2))], T);
        Assert.Equal(["b", "c", "a"], recent.Select(e => e.Id));
        Assert.Empty(RecentExercisePolicy.PublishedSince([], T));
    }

    [Fact]
    public void Une_publication_a_linstant_exact_de_la_demande_compte()
    {
        Assert.Single(RecentExercisePolicy.PublishedSince([Ex("pile", T)], T));
    }
}
