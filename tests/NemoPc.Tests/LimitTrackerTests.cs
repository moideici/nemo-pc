using NemoPc.Core.Focus;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class LimitTrackerTests
{
    private static FocusLimit Limit(string id, int minutes, string kind = "site", string value = "youtube.com", string label = "YouTube") =>
        new() { Id = id, Kind = kind, Value = value, Label = label, Minutes = minutes };

    private static readonly IReadOnlySet<string> None = new HashSet<string>();
    private static IReadOnlySet<string> Only(params string[] ids) => ids.ToHashSet();

    /// <summary>Fait tourner le suivi pendant <paramref name="seconds"/> secondes par pas de 5 s (le rythme réel),
    /// la cible étant en usage tout du long ; renvoie tous les événements dans l'ordre.</summary>
    private static List<LimitEvent> Use(LimitTracker tracker, IReadOnlyList<FocusLimit> limits, ref DateTimeOffset now, int seconds, params string[] active)
    {
        var events = new List<LimitEvent>();
        for (var elapsed = 0; elapsed < seconds; elapsed += 5)
        {
            now = now.AddSeconds(5);
            events.AddRange(tracker.Update(limits, Only(active), now, paused: false));
        }
        return events;
    }

    [Fact]
    public void Le_temps_n_est_compte_que_pour_les_cibles_en_cours_d_usage()
    {
        var limits = new[] { Limit("yt", 30), Limit("game", 60, "app", "Ryujinx.exe", "Ryujinx") };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false); // amorce l'horloge
        Use(tracker, limits, ref now, 60, "yt");

        Assert.Equal(60, tracker.UsedSeconds(limits[0]), 0.5);
        Assert.Equal(0, tracker.UsedSeconds(limits[1]));
        Assert.Equal(29 * 60, tracker.RemainingSeconds(limits[0]), 0.5);
    }

    [Fact]
    public void Previent_a_cinq_minutes_restantes_une_seule_fois()
    {
        var limits = new[] { Limit("yt", 30) };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);

        var events = Use(tracker, limits, ref now, 25 * 60 - 5, "yt"); // reste 5 min + 5 s : pas encore
        Assert.Empty(events);

        events = Use(tracker, limits, ref now, 10, "yt"); // franchit 5 min restantes
        var warning = Assert.Single(events);
        Assert.Equal(LimitEventKind.Warning, warning.Kind);
        Assert.Equal(5, warning.RemainingMinutes);
        Assert.Equal("yt", warning.Limit.Id);

        events = Use(tracker, limits, ref now, 120, "yt"); // jamais deux fois
        Assert.Empty(events);
    }

    [Fact]
    public void Bloque_quand_le_temps_est_ecoule_et_ne_le_dit_qu_une_fois()
    {
        var limits = new[] { Limit("yt", 10) };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);

        var events = Use(tracker, limits, ref now, 10 * 60 + 60, "yt"); // 1 min de trop
        Assert.Equal(new[] { LimitEventKind.Warning, LimitEventKind.Exhausted }, events.Select(e => e.Kind));
        Assert.Equal(0, events[1].RemainingMinutes);
        Assert.Contains("yt", tracker.ExhaustedIds(limits));
        Assert.Equal(0, tracker.RemainingSeconds(limits[0]));
        // le compteur plafonne a la limite : un usage au-dela ne s'accumule pas
        Assert.Equal(600, tracker.UsedSeconds(limits[0]), 0.5);
    }

    [Fact]
    public void Une_limite_tres_courte_previent_a_la_moitie_de_sa_duree()
    {
        var limits = new[] { Limit("yt", 4) }; // 240 s : le preavis de 5 min serait deja depasse
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);

        var events = Use(tracker, limits, ref now, 100, "yt");
        Assert.Empty(events); // 140 s restantes > 120 s
        events = Use(tracker, limits, ref now, 30, "yt");
        Assert.Equal(LimitEventKind.Warning, Assert.Single(events).Kind);
    }

    [Fact]
    public void En_pause_rien_n_est_compte_ni_rattrape()
    {
        var limits = new[] { Limit("yt", 30) };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);

        for (var i = 0; i < 12; i++)
        {
            now = now.AddSeconds(5);
            Assert.Empty(tracker.Update(limits, Only("yt"), now, paused: true)); // verrou de revision / bypass
        }
        Assert.Equal(0, tracker.UsedSeconds(limits[0]));

        now = now.AddSeconds(5);
        tracker.Update(limits, Only("yt"), now, paused: false);
        Assert.Equal(5, tracker.UsedSeconds(limits[0]), 0.5); // seulement le pas courant, pas la minute de pause
    }

    [Fact]
    public void Un_long_trou_de_veille_ne_compte_que_pour_un_pas_maximal()
    {
        var limits = new[] { Limit("yt", 30) };
        var tracker = new LimitTracker(null, Now);
        tracker.Update(limits, Only("yt"), Now, paused: false);
        tracker.Update(limits, Only("yt"), Now.AddHours(3), paused: false); // PC endormi 3 h
        Assert.Equal(30, tracker.UsedSeconds(limits[0]), 0.5);
    }

    [Fact]
    public void Le_compteur_repart_de_zero_chaque_jour()
    {
        var limits = new[] { Limit("yt", 10) };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);
        Use(tracker, limits, ref now, 10 * 60 + 60, "yt");
        Assert.Contains("yt", tracker.ExhaustedIds(limits));

        var tomorrow = now.AddDays(1);
        tracker.Update(limits, None, tomorrow, paused: false);
        Assert.Empty(tracker.ExhaustedIds(limits));
        Assert.Equal(600, tracker.RemainingSeconds(limits[0]));

        // et les notifications se redeclenchent le lendemain
        now = tomorrow;
        var events = Use(tracker, limits, ref now, 10 * 60 + 60, "yt");
        Assert.Contains(events, e => e.Kind == LimitEventKind.Exhausted);
    }

    [Fact]
    public void L_etat_survit_a_un_redemarrage_dans_la_journee_sans_renotifier()
    {
        var limits = new[] { Limit("yt", 10) };
        var first = new LimitTracker(null, Now);
        var now = Now;
        first.Update(limits, None, now, paused: false);
        Use(first, limits, ref now, 10 * 60 + 30, "yt");

        var second = new LimitTracker(first.Snapshot(), now);
        Assert.Contains("yt", second.ExhaustedIds(limits));
        Assert.Empty(second.Update(limits, None, now.AddSeconds(5), paused: false)); // deja signale : pas de doublon
        Assert.Equal(first.UsedSeconds(limits[0]), second.UsedSeconds(limits[0]));
    }

    [Fact]
    public void Un_etat_d_un_autre_jour_est_ignore_au_chargement()
    {
        var limits = new[] { Limit("yt", 10) };
        var yesterday = new LimitTracker(null, Now.AddDays(-1));
        var past = Now.AddDays(-1);
        yesterday.Update(limits, None, past, paused: false);
        Use(yesterday, limits, ref past, 10 * 60 + 30, "yt");

        var today = new LimitTracker(yesterday.Snapshot(), Now);
        Assert.Empty(today.ExhaustedIds(limits));
        Assert.Equal(600, today.RemainingSeconds(limits[0]));
    }

    [Fact]
    public void Augmenter_la_limite_en_cours_de_journee_debloque_et_rearme_les_notifications()
    {
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        var tight = new[] { Limit("yt", 10) };
        tracker.Update(tight, None, now, paused: false);
        Use(tracker, tight, ref now, 10 * 60 + 30, "yt");
        Assert.Contains("yt", tracker.ExhaustedIds(tight));

        var raised = new[] { Limit("yt", 30) }; // modifiee sur /planning, relue par le prochain rafraichissement
        now = now.AddSeconds(5);
        Assert.Empty(tracker.Update(raised, None, now, paused: false));
        Assert.Empty(tracker.ExhaustedIds(raised));

        // il faut a nouveau epuiser le temps supplementaire : la notification de fin revient
        var events = Use(tracker, raised, ref now, 21 * 60, "yt");
        Assert.Contains(events, e => e.Kind == LimitEventKind.Exhausted);
    }

    [Fact]
    public void Abaisser_la_limite_sous_le_temps_deja_passe_bloque_aussitot()
    {
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        var loose = new[] { Limit("yt", 60) };
        tracker.Update(loose, None, now, paused: false);
        Use(tracker, loose, ref now, 20 * 60, "yt");

        var tight = new[] { Limit("yt", 10) };
        now = now.AddSeconds(5);
        var events = tracker.Update(tight, None, now, paused: false);
        Assert.Equal(LimitEventKind.Exhausted, Assert.Single(events).Kind);
        Assert.Contains("yt", tracker.ExhaustedIds(tight));
    }

    [Fact]
    public void Les_etats_de_plusieurs_limites_sont_independants()
    {
        var limits = new[] { Limit("yt", 10), Limit("game", 10, "app", "Ryujinx.exe", "Ryujinx") };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);
        Use(tracker, limits, ref now, 10 * 60 + 30, "yt");

        Assert.Equal(new[] { "yt" }, tracker.ExhaustedIds(limits));
        Assert.Equal(600, tracker.RemainingSeconds(limits[1]));
    }

    [Fact]
    public void L_usage_est_persiste_par_le_StateStore()
    {
        using var dir = new TempDir();
        var limits = new[] { Limit("yt", 30) };
        var tracker = new LimitTracker(null, Now);
        var now = Now;
        tracker.Update(limits, None, now, paused: false);
        Use(tracker, limits, ref now, 25 * 60, "yt");

        var store = new StateStore(dir.File("focus-state.json"));
        Assert.Null(store.LoadLimitUsage());
        store.SaveLimitUsage(tracker.Snapshot());

        var reloaded = new StateStore(dir.File("focus-state.json")).LoadLimitUsage();
        Assert.NotNull(reloaded);
        var restored = new LimitTracker(reloaded, now);
        Assert.Equal(tracker.UsedSeconds(limits[0]), restored.UsedSeconds(limits[0]), 0.5);
        Assert.Equal(DateTimeOffset.Parse(now.ToString("o")).ToString("yyyy-MM-dd"), reloaded!.Day);
    }
}

public class LimitTargetsTests
{
    [Theory]
    [InlineData("Ryujinx.exe", "Ryujinx")]
    [InlineData("ryujinx", "ryujinx")]
    [InlineData("  \"C:\\Games\\Ryujinx\\Ryujinx.EXE\"  ", "Ryujinx")]
    [InlineData("D:/jeux/steam.exe", "steam")]
    [InlineData("", "")]
    public void Nom_de_processus_sans_chemin_ni_extension(string value, string expected) =>
        Assert.Equal(expected, LimitTargets.ProcessName(value));

    [Theory]
    [InlineData("youtube.com", "youtube.com")]
    [InlineData("WWW.YouTube.com", "www.youtube.com")]
    [InlineData("https://www.youtube.com/watch?v=abc#t=1", "www.youtube.com")]
    [InlineData("http://user:pass@example.org:8080/x", "example.org")]
    [InlineData("youtube.com.", "youtube.com")]
    public void Hote_normalise_meme_depuis_une_adresse_complete(string value, string expected) =>
        Assert.Equal(expected, LimitTargets.Host(value));

    [Fact]
    public void Domaines_avec_et_sans_www()
    {
        Assert.Equal(new[] { "youtube.com", "www.youtube.com" }, LimitTargets.Domains("youtube.com"));
        Assert.Equal(new[] { "www.youtube.com", "youtube.com" }, LimitTargets.Domains("https://www.youtube.com/"));
        Assert.Empty(LimitTargets.Domains("   "));
    }

    [Theory]
    [InlineData("youtube.com", "youtube")]
    [InlineData("www.youtube.com", "youtube")]
    [InlineData("music.youtube.com", "youtube")]
    [InlineData("https://m.facebook.com/home", "facebook")]
    [InlineData("bbc.co.uk", "bbc")]
    [InlineData("www.bbc.co.uk", "bbc")]
    [InlineData("x.com", "x")]
    [InlineData("localhost", "localhost")]
    [InlineData("", "")]
    public void Mot_de_marque_cherche_dans_le_titre_de_la_fenetre(string value, string expected) =>
        Assert.Equal(expected, LimitTargets.TitleKeyword(value));

    [Theory]
    [InlineData("Les meilleures videos - YouTube — Zen Browser", "youtube", true)]
    [InlineData("YouTube", "youtube", true)]
    [InlineData("(9) youtube", "youtube", true)]
    [InlineData("Home / X", "x", true)]
    [InlineData("Excel - budget.xlsx", "x", false)] // « x » n'est pas un mot entier
    [InlineData("youtube-dl : release notes", "youtube", true)] // le tiret borne le mot
    [InlineData("Mon youtubeur prefere", "youtube", false)]
    [InlineData("Documentation - Nemo", "youtube", false)]
    [InlineData("", "youtube", false)]
    [InlineData("YouTube", "", false)]
    public void Correspondance_de_titre_par_mot_entier(string title, string keyword, bool expected) =>
        Assert.Equal(expected, LimitTargets.TitleMatches(title, keyword));
}
