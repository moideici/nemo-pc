using System.Diagnostics;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>Le gel de l'écran de génération : un flux de jetons ne doit ni rendre le journal ni solliciter l'interface à chaque fragment.</summary>
public class GenerationScreenTests
{
    private static LlmEvent[] Flood(int fragments)
    {
        var events = new List<LlmEvent>();
        for (var i = 0; i < fragments; i++) events.Add(new TextDelta("mot "));
        for (var i = 0; i < fragments; i++) events.Add(new ToolArgsDelta("publish_session", "{\"q\":\"x\"},"));
        events.Add(new DoneEvent());
        return [.. events];
    }

    [Fact]
    public async Task Dix_mille_fragments_ne_declenchent_aucun_rendu_et_passent_vite()
    {
        var feed = new GenerationFeed();
        var renders = 0;
        var script = new Fakes.Script(Flood(10_000), Fakes.Say("Fini."));
        var loop = new AgentLoop(script, [new Fakes.Nemo()]);
        var watch = Stopwatch.StartNew();
        await loop.RunAsync("m", "medium", "s", [LlmMessage.User("q")], e => { if (feed.Add(e)) renders++; }, CancellationToken.None);
        watch.Stop();
        // seules les 2 lignes « appel au modèle » (début + fin) du tour sont des changements, pas les 20 000 fragments
        Assert.True(renders <= 4, $"{renders} changements du journal");
        Assert.Equal(["Appel au modèle (m)"], feed.Entries.Select(x => x.Text).Distinct());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public async Task Le_regroupeur_transforme_dix_mille_declenchements_en_une_poignee_d_executions()
    {
        var runs = 0;
        var coalescer = new ChangeCoalescer(() => { Interlocked.Increment(ref runs); }, TimeSpan.FromMilliseconds(50));
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++) coalescer.Trigger();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"déclencher bloque : {watch.Elapsed}");
        await Task.Delay(300);
        Assert.InRange(runs, 1, 3);
    }

    [Fact]
    public async Task Le_regroupeur_rejoue_un_tour_si_un_changement_arrive_pendant_l_action()
    {
        var runs = 0;
        var coalescer = new ChangeCoalescer(() => Interlocked.Increment(ref runs), TimeSpan.FromMilliseconds(20));
        coalescer.Trigger();
        await Task.Delay(120);
        coalescer.Trigger();
        await Task.Delay(120);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Le_rendu_du_journal_reste_rapide_avec_des_centaines_d_actions()
    {
        var feed = new GenerationFeed();
        for (var i = 0; i < 500; i++)
        {
            feed.Add(new AgentToolStarted("read_class_course", "{}"));
            feed.Add(new AgentToolFinished("read_class_course", true, "x"));
        }
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++) feed.Render();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }
}
