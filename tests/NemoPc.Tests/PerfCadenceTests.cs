using System.Text.Json;
using NemoPc.Core;
using NemoPc.Core.Models;
using NemoPc.Core.Scheduling;

namespace NemoPc.Tests;

/// <summary>Revue perf du 15/11/2026 : relectures du planning et du mode concentration pilotées par la révision du sync, fond natif économe.</summary>
public class ConfigRevisionsTests
{
    [Fact]
    public void La_premiere_revision_vue_ne_declenche_rien_un_changement_si()
    {
        var revisions = new ConfigRevisions();
        Assert.Equal((false, false), revisions.Observe(4, "2026-11-15T10:00:00.000Z"));
        Assert.Equal((false, false), revisions.Observe(4, "2026-11-15T10:00:00.000Z"));
        Assert.Equal((true, false), revisions.Observe(5, "2026-11-15T10:00:00.000Z"));
        Assert.Equal((false, true), revisions.Observe(5, "2026-11-15T11:00:00.000Z"));
    }

    [Fact]
    public void Un_serveur_sans_revision_ne_declenche_jamais_rien()
    {
        var revisions = new ConfigRevisions();
        Assert.Equal((false, false), revisions.Observe(null, null));
        Assert.Equal((false, false), revisions.Observe(3, null));
        // Une réponse sans révision (panne partielle) n'efface pas ce qui est connu : la suivante compare toujours à 3.
        Assert.Equal((false, false), revisions.Observe(null, ""));
        Assert.Equal((true, false), revisions.Observe(7, null));
    }

    [Fact]
    public void Relecture_de_securite_au_quart_d_heure()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), ConfigRevisions.PlanRefresh);
        Assert.Equal(TimeSpan.FromMinutes(15), ConfigRevisions.FocusRefresh);
    }

    [Fact]
    public void La_reponse_du_sync_porte_les_revisions()
    {
        var response = JsonSerializer.Deserialize<PcSyncResponse>("""{"serverTime":"2026-11-15T10:00:00Z","lockEnabled":true,"planRev":12,"focusRev":"2026-11-15T09:00:00.000Z"}""", Plan.Json)!;
        Assert.Equal(12, response.PlanRev);
        Assert.Equal("2026-11-15T09:00:00.000Z", response.FocusRev);
        var old = JsonSerializer.Deserialize<PcSyncResponse>("""{"serverTime":"2026-11-15T10:00:00Z","lockEnabled":true}""", Plan.Json)!;
        Assert.Null(old.PlanRev);
        Assert.Null(old.FocusRev);
    }
}

public class CharFieldCadenceTests
{
    [Fact]
    public void Repos_a_quatre_images_par_seconde_vague_a_sept()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), CharFieldCadence.Next(motionEnabled: true, onBattery: false, pulsing: false));
        Assert.Equal(TimeSpan.FromMilliseconds(140), CharFieldCadence.Next(motionEnabled: true, onBattery: false, pulsing: true));
    }

    [Fact]
    public void Fige_sur_batterie_hors_vague_et_avec_animations_reduites()
    {
        Assert.Null(CharFieldCadence.Next(motionEnabled: true, onBattery: true, pulsing: false));
        Assert.Equal(CharFieldCadence.Pulse, CharFieldCadence.Next(motionEnabled: true, onBattery: true, pulsing: true));
        Assert.Null(CharFieldCadence.Next(motionEnabled: false, onBattery: false, pulsing: true));
    }
}
