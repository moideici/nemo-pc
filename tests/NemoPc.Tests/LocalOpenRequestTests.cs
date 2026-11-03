using NemoPc.Core.Focus;
using NemoPc.Core.Models;

namespace NemoPc.Tests;

public class LocalOpenRequestTests
{
    [Fact]
    public void Un_exercice_avec_etape_est_reconnu()
    {
        var t = LocalOpenRequest.ParsePath("/exercise/1C04d0aa3d584e94?step=3");
        Assert.Equal(new OpenTarget(OpenKind.Exercise, "exercise", "1c04d0aa3d584e94", 3), t);
        Assert.Equal("https://nemo.test/exercise/1c04d0aa3d584e94?step=3", t!.ExerciseUrl("https://nemo.test/"));
    }

    [Fact]
    public void La_cle_et_les_parametres_inconnus_sont_ignores_jamais_transmis()
    {
        var t = LocalOpenRequest.ParsePath("/exercise/1c04d0aa3d584e94?key=secret&x=1");
        Assert.NotNull(t);
        Assert.Null(t!.Step);
        Assert.Equal("https://nemo.test/exercise/1c04d0aa3d584e94", t.ExerciseUrl("https://nemo.test"));
    }

    [Theory]
    [InlineData("/planning", OpenKind.Planning)]
    [InlineData("/planning/", OpenKind.Planning)]
    [InlineData("/planning?key=abc", OpenKind.Planning)]
    [InlineData("/jalons", OpenKind.Jalons)]
    [InlineData("/", OpenKind.Session)]
    [InlineData("/?a=b", OpenKind.Session)]
    public void Les_pages_connues(string path, OpenKind kind) => Assert.Equal(kind, LocalOpenRequest.ParsePath(path)!.Kind);

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("exercise/1c04d0aa3d584e94")]
    [InlineData("https://evil.example/exercise/1c04d0aa3d584e94")]
    [InlineData("//evil.example/exercise/1c04d0aa3d584e94")]
    [InlineData("/exercise/1c04d0aa3d584e9")]
    [InlineData("/exercise/1c04d0aa3d584e94/extra")]
    [InlineData("/exercise/zzzzzzzzzzzzzzzz")]
    [InlineData("/exercise/../planning")]
    [InlineData("/admin")]
    [InlineData("/planning/x")]
    [InlineData("/planning#frag")]
    [InlineData("/planning\n")]
    [InlineData("/exercise/1c04d0aa3d584e94?step=<script>")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/%2e%2e/planning")]
    public void Tout_le_reste_est_refuse(string? path) => Assert.Null(LocalOpenRequest.ParsePath(path));

    [Fact]
    public void Une_etape_absurde_est_ignoree()
    {
        Assert.Null(LocalOpenRequest.ParsePath("/exercise/1c04d0aa3d584e94?step=99999")!.Step);
        Assert.Null(LocalOpenRequest.ParsePath("/exercise/1c04d0aa3d584e94?step=-1")!.Step);
    }

    [Fact]
    public void Le_corps_json()
    {
        Assert.Equal(OpenKind.Window, LocalOpenRequest.ParseBody("")!.Kind); // ancien site : pas de corps
        Assert.Equal(OpenKind.Window, LocalOpenRequest.ParseBody("{}")!.Kind);
        Assert.Equal(OpenKind.Planning, LocalOpenRequest.ParseBody("{\"path\":\"/planning\"}")!.Kind);
        Assert.Null(LocalOpenRequest.ParseBody("{\"path\":\"/admin\"}"));
        Assert.Null(LocalOpenRequest.ParseBody("{\"path\":42}"));
        Assert.Null(LocalOpenRequest.ParseBody("[1]"));
        Assert.Null(LocalOpenRequest.ParseBody("{pas du json"));
    }

    private static PlanSession Session(DateTimeOffset start, int minutes = 30) =>
        new() { Id = "s", StartsAt = start, EndsAt = start.AddMinutes(minutes), Minutes = minutes };

    [Fact]
    public void Le_lien_racine_lance_la_seance_proche_ou_en_cours_sinon_la_fenetre()
    {
        var now = new DateTimeOffset(2026, 11, 3, 17, 0, 0, TimeSpan.Zero);
        var root = new OpenTarget(OpenKind.Session);
        Assert.Equal("session", LocalOpenPlanner.Decide(root, false, Session(now.AddMinutes(20)), now, out var started).Launched);
        Assert.NotNull(started);
        Assert.Equal("session", LocalOpenPlanner.Decide(root, false, Session(now.AddMinutes(-10)), now, out _).Launched);
        Assert.Equal("window", LocalOpenPlanner.Decide(root, false, Session(now.AddMinutes(45)), now, out started).Launched);
        Assert.Null(started);
        Assert.Equal("window", LocalOpenPlanner.Decide(root, false, null, now, out _).Launched);
        Assert.Equal("window", LocalOpenPlanner.Decide(root, true, Session(now.AddMinutes(5)), now, out _).Launched);
    }

    [Fact]
    public void Pendant_un_verrou_aucun_exercice_n_est_ouvert()
    {
        var now = DateTimeOffset.UtcNow;
        var exercise = new OpenTarget(OpenKind.Exercise, "exercise", "1c04d0aa3d584e94");
        var outcome = LocalOpenPlanner.Decide(exercise, true, null, now, out _);
        Assert.False(outcome.Ok);
        Assert.Equal("{\"ok\":false,\"error\":\"locked\"}", outcome.ToJson());
        Assert.Equal("{\"ok\":true,\"launched\":\"exercise\"}", LocalOpenPlanner.Decide(exercise, false, null, now, out _).ToJson());
        Assert.Equal("planning", LocalOpenPlanner.Decide(new OpenTarget(OpenKind.Planning), true, null, now, out _).Launched);
    }
}
