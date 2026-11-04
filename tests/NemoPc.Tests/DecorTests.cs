using System.Runtime.CompilerServices;
using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class DecorTests
{
    private const string Mini = """
        {"version":1,"scenes":{"fete-noel":{"name":"Sapin","frames":[{"caption":"vide","svg":"<svg/>"},{"caption":"un cadeau","svg":"<svg/>"},{"caption":"complet","svg":"<svg/>"}],
        "table":[[0,1],[1,2],[2,2]]},"fete-casse":{"name":"x","frames":[],"table":[]}}}
        """;

    private static string RealFile([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", "Assets", "decors.json.gz"));

    [Fact]
    public void Le_decor_suit_la_table_et_reste_borne()
    {
        var catalog = DecorCatalog.Parse(Mini);
        Assert.True(catalog.Has("fete-noel"));
        Assert.False(catalog.Has("fete-casse"));
        Assert.Equal("vide", catalog.FrameFor("fete-noel", DecorProgress.Zero)!.Caption);
        Assert.Equal("un cadeau", catalog.FrameFor("fete-noel", new DecorProgress(0, 1))!.Caption);
        Assert.Equal("complet", catalog.FrameFor("fete-noel", new DecorProgress(1, 1))!.Caption);
        Assert.Equal("complet", catalog.FrameFor("fete-noel", new DecorProgress(9999, 9999))!.Caption);
        Assert.Null(catalog.FrameFor("fete-inconnue", DecorProgress.Zero));
    }

    [Fact]
    public void Un_fichier_illisible_donne_un_catalogue_vide_sans_exception()
    {
        Assert.Empty(DecorCatalog.Parse("pas du json").SceneIds);
        Assert.Empty(DecorCatalog.Parse("{}").SceneIds);
        Assert.Empty(DecorCatalog.LoadGzip(new MemoryStream([1, 2, 3])).SceneIds);
    }

    [Fact]
    public void Les_21_fetes_ont_un_decor_dans_le_fichier_embarque_et_il_progresse()
    {
        using var stream = File.OpenRead(RealFile());
        var catalog = DecorCatalog.LoadGzip(stream);
        Assert.Equal(21, catalog.SceneIds.Count);
        foreach (var ev in NativeThemeEvents.Catalog)
        {
            Assert.True(catalog.Has(ev.Id), ev.Id);
            var empty = catalog.FrameFor(ev.Id, DecorProgress.Zero)!;
            var full = catalog.FrameFor(ev.Id, new DecorProgress(DecorCatalog.FullAnswers, DecorCatalog.FullExercises))!;
            Assert.StartsWith("<svg", full.Svg);
            Assert.NotEqual(empty.Svg, full.Svg);
        }
    }

    [Fact]
    public void Le_sapin_gagne_des_boules_et_des_cadeaux()
    {
        using var stream = File.OpenRead(RealFile());
        var catalog = DecorCatalog.LoadGzip(stream);
        Assert.Equal("Ton sapin : 0 boules, 0 cadeaux", catalog.FrameFor("fete-noel", DecorProgress.Zero)!.Caption);
        Assert.Equal("Ton sapin : 7 boules, 3 cadeaux", catalog.FrameFor("fete-noel", new DecorProgress(14, 3))!.Caption);
    }

    [Fact]
    public void La_progression_se_lit_dans_les_preferences_du_serveur()
    {
        var prefs = """{"prefs":{"theme":"auto","decor:fete-noel:2026":"{\"answers\":14,\"exercises\":3}","decor:fete-paques:2026":{"answers":4,"exercises":1},"decor:fete-x:2026":"nimportequoi"}}""";
        var parsed = DecorProgress.ParsePrefs(prefs);
        Assert.Equal(3, parsed.Count);
        Assert.Equal(new DecorProgress(14, 3), parsed["decor:fete-noel:2026"]);
        Assert.Equal(new DecorProgress(4, 1), parsed["decor:fete-paques:2026"]);
        Assert.Equal(DecorProgress.Zero, parsed["decor:fete-x:2026"]);
        Assert.Empty(DecorProgress.ParsePrefs("pas du json"));
        Assert.Equal("decor:fete-noel:2026", DecorProgress.Key("fete-noel", 2026));
    }

    [Fact]
    public void La_fusion_prend_le_maximum_et_ne_fait_jamais_reculer()
    {
        var local = new Dictionary<string, DecorProgress> { ["decor:fete-noel:2026"] = new(10, 5) };
        var remote = new Dictionary<string, DecorProgress> { ["decor:fete-noel:2026"] = new(14, 3), ["decor:fete-paques:2026"] = new(2, 0) };
        var merged = DecorProgress.MergeAll(local, remote);
        Assert.Equal(new DecorProgress(14, 5), merged["decor:fete-noel:2026"]);
        Assert.Equal(new DecorProgress(2, 0), merged["decor:fete-paques:2026"]);
        Assert.Equal(new DecorProgress(10, 5), local["decor:fete-noel:2026"]); // la copie de départ n'est pas modifiée
    }

    [Fact]
    public void La_copie_locale_survit_a_l_enregistrement_des_preferences()
    {
        var prefs = new LocalPrefsData { Decor = new Dictionary<string, DecorProgress> { ["decor:fete-noel:2026"] = new(14, 3) } };
        var back = LocalPrefsData.Parse(prefs.Serialize());
        Assert.Equal(new DecorProgress(14, 3), back.Decor["decor:fete-noel:2026"]);
        Assert.Empty(LocalPrefsData.Parse("{}").Decor);
    }
}
