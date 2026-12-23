using NemoPc.Core.Api;

namespace NemoPc.Tests;

/// <summary>Quelle session un PC prend pour un créneau (SlotPolicy) : jamais celle d'un autre créneau, jamais deux générations en même temps.</summary>
public class SlotSelectionTests
{
    private static SlotResponse State(string? role, string? url = null, bool done = false, string? building = null) =>
        new("s1", role, url, done, null, building is null ? null : new SlotBuilding(building, false));

    [Fact]
    public void Un_lien_deja_publie_prime_sur_le_role_de_celui_qui_attend()
    {
        var action = SlotPolicy.Decide(State("waiter", "https://nemo.test/exercise/abc", building: "phone"));
        Assert.Equal(SlotActionKind.Open, action.Kind);
        Assert.Equal("https://nemo.test/exercise/abc", action.Url);
    }

    [Fact]
    public void Celui_qui_attend_une_session_deja_marquee_faite_sans_lien_genere_ici()
    {
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(State("waiter", done: true, building: "phone")).Kind);
    }

    [Fact]
    public void Un_lien_vide_nest_pas_un_lien()
    {
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(State("builder", url: "")).Kind);
    }

    [Fact]
    public void Fait_et_confirme_dispense_de_verrou_meme_avec_un_lien()
    {
        var done = State("done", "https://nemo.test/exercise/abc", done: true) with { Confirmed = true, SinceConfirmedMs = 5000 };
        Assert.Equal(SlotActionKind.Skip, SlotPolicy.Decide(done).Kind);
    }

    [Fact]
    public void Un_batisseur_vivant_est_attendu_vingt_minutes()
    {
        var start = new DateTimeOffset(2026, 11, 18, 18, 0, 0, TimeSpan.Zero);
        Assert.False(SlotPolicy.WaitedTooLong(start, start.AddMinutes(19).AddSeconds(59)));
        Assert.True(SlotPolicy.WaitedTooLong(start, start.AddMinutes(20)));
    }

    [Fact]
    public void Le_signe_de_vie_du_builder_reste_sous_le_delai_de_detronement_du_serveur()
    {
        Assert.True(SlotPolicy.BeatInterval < TimeSpan.FromSeconds(150)); // le serveur donne la main après 150 s de silence
    }
}
