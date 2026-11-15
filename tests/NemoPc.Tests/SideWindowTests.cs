using NemoPc.Core.Ai;
using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>
/// 2e fenêtre sans faille (essai réel du 15/11/2026, 0.1.109) : rôle décidé d'après l'annonce du document affiché, machine à états
/// de la 2e fenêtre, « Tout regrouper » / « Séparer ».
/// </summary>
public class SideWindowTests
{
    private const string Server = "https://nemo.example.org";
    private const string Step8 = "https://nemo.example.org/exercise/0123456789abcdef?step=8&lockEnds=1763218320000";
    private const string Step9 = "https://nemo.example.org/exercise/0123456789abcdef?step=9&lockEnds=1763218320000";
    private const string Step10 = "https://nemo.example.org/exercise/0123456789abcdef?step=10&lockEnds=1763218320000";
    private static ScreenInfo Main => new(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), true);
    private static ScreenInfo Side => new(@"\\.\DISPLAY2", new PixelRect(1920, 177, 1360, 768), false);
    private static ScreenInfo Other => new(@"\\.\DISPLAY3", new PixelRect(-1024, 0, 1024, 768), false);

    // ---- Annonces de la page (WorkspaceTracker) ----

    [Fact]
    public void Probleme_puis_single_du_gabarit_commun_dans_le_meme_document_reste_un_probleme()
    {
        // Page de problème : problem.js dit « problem », puis main.js (gabarit de TOUTES les pages, exécuté après) dit « single ».
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        Assert.Equal(WorkspaceVerdict.Accepted, t.Announce(Step9, WorkspaceKind.Problem));
        Assert.Equal(WorkspaceVerdict.ProblemSticks, t.Announce(Step9, WorkspaceKind.Single));
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9));
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9 + "#pane=work")); // l'ancre ne change pas le document
    }

    [Fact]
    public void Ordre_inverse_single_puis_probleme_donne_aussi_un_probleme()
    {
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        Assert.Equal(WorkspaceVerdict.Unchanged, t.Announce(Step9, WorkspaceKind.Single));
        Assert.Equal(WorkspaceVerdict.Accepted, t.Announce(Step9, WorkspaceKind.Problem));
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9));
    }

    [Fact]
    public void Etape_suivante_repart_en_page_ordinaire_et_l_ancienne_page_ne_parle_plus()
    {
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        t.Announce(Step9, WorkspaceKind.Problem);
        t.NewDocument(Step10); // naissance du document suivant (ContentLoading), AVANT tout script de la page
        Assert.Equal(WorkspaceKind.Single, t.KindFor(Step10));
        // L'ancienne page dit encore quelque chose en se fermant (pagehide), après la naissance de la nouvelle : ignoré.
        Assert.Equal(WorkspaceVerdict.OtherDocument, t.Announce(Step9, WorkspaceKind.Problem));
        Assert.Equal(WorkspaceVerdict.OtherDocument, t.Announce(Step9, WorkspaceKind.Single));
        Assert.Equal(WorkspaceKind.Single, t.KindFor(Step10));
    }

    [Fact]
    public void Arrivee_sur_un_probleme_l_annonce_n_est_jamais_effacee_par_la_remise_a_zero()
    {
        // Bug du 15/11 : la remise à zéro (début de navigation) partait en différé et passait APRÈS l'annonce de la nouvelle page.
        // Désormais elle a lieu à la naissance du document, toujours avant ses scripts ; une annonce de ce document la suit.
        var t = new WorkspaceTracker();
        t.NewDocument(Step8);
        t.Announce(Step8, WorkspaceKind.Single);
        t.NewDocument(Step9);
        t.Announce(Step9, WorkspaceKind.Problem);
        t.Announce(Step8, WorkspaceKind.Single); // « pagehide » de l'étape 8 qui arrive en retard
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9));
    }

    [Fact]
    public void Adresse_affichee_pas_encore_a_jour_page_ordinaire()
    {
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        t.Announce(Step9, WorkspaceKind.Problem);
        Assert.Equal(WorkspaceKind.Single, t.KindFor(Step10));
        Assert.Equal(WorkspaceKind.Single, t.KindFor(null));
    }

    [Fact]
    public void Rechargement_de_la_meme_page_repart_de_zero_puis_redit_probleme()
    {
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        t.Announce(Step9, WorkspaceKind.Problem);
        t.NewDocument(Step9);
        Assert.Equal(WorkspaceKind.Single, t.KindFor(Step9));
        t.Announce(Step9, WorkspaceKind.Problem);
        t.Announce(Step9, WorkspaceKind.Single);
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9));
    }

    [Fact]
    public void Meme_document_autre_adresse_l_annonce_tient()
    {
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        t.Announce(Step9, WorkspaceKind.Problem);
        t.SameDocument(Step9.Replace("step=9", "step=9&doc=2"));
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9.Replace("step=9", "step=9&doc=2")));
        Assert.Equal(WorkspaceVerdict.ProblemSticks, t.Announce(Step9.Replace("step=9", "step=9&doc=2"), WorkspaceKind.Single));
    }

    [Fact]
    public void Fin_de_l_exercice_et_premiere_annonce_sans_naissance_vue()
    {
        var t = new WorkspaceTracker();
        Assert.Equal(WorkspaceVerdict.Accepted, t.Announce(Step9, WorkspaceKind.Problem)); // document adopté
        Assert.Equal(WorkspaceKind.Problem, t.KindFor(Step9));
        t.Reset();
        Assert.Equal(WorkspaceKind.Single, t.KindFor(Step9));
        Assert.Null(WorkspaceTracker.Key("pas une adresse"));
        Assert.Equal(WorkspaceVerdict.OtherDocument, t.Announce(null, WorkspaceKind.Problem));
    }

    // ---- Machine à états de la 2e fenêtre (SideWindowPlanner) ----

    private static string Url(string page, SideRole role) => DualScreen.SideUrl(page, Server, role)!;
    private static DualPlan PlanFor(WorkspaceKind kind, bool merged = false, params ScreenInfo[] screens) =>
        DualScreen.Plan(screens.Length == 0 ? [Main, Side] : screens, Main.Name, kind, merged);

    [Fact]
    public void Ouverture_puis_attente_puis_page_principale_en_work_seulement_une_fois_prete()
    {
        var plan = PlanFor(WorkspaceKind.Problem);
        var url = Url(Step9, SideRole.Docs);
        var open = SideWindowPlanner.Decide(plan, url, SideState.Closed);
        Assert.Equal(SideActionKind.Open, open.Action);
        Assert.Equal(SideRole.Docs, open.Role);
        Assert.Equal(Side.Name, open.Screen);
        Assert.Equal("all", open.MainRole); // rien encore sur l'autre écran : tout reste dans la page

        var opening = SideWindowPlanner.Decide(plan, url, new SideState(SidePhase.Opening, Side.Name, SideRole.Docs));
        Assert.Equal(SideActionKind.Wait, opening.Action);
        Assert.Equal("all", opening.MainRole);

        var ready = SideWindowPlanner.Decide(plan, url, new SideState(SidePhase.Ready, Side.Name, SideRole.Docs, url, Loaded: true));
        Assert.Equal(SideActionKind.Keep, ready.Action);
        Assert.Equal("work", ready.MainRole);
    }

    [Fact]
    public void Essai_du_15_11_probleme_regroupe_puis_separe_rouvre_les_documents_pas_les_outils()
    {
        var t = new WorkspaceTracker();
        t.NewDocument(Step9);
        t.Announce(Step9, WorkspaceKind.Problem);
        t.Announce(Step9, WorkspaceKind.Single); // main.js
        // « Tout regrouper » : la 2e fenêtre se ferme, tout est dans la page.
        var merged = SideWindowPlanner.Decide(PlanFor(t.KindFor(Step9), merged: true), null, new SideState(SidePhase.Ready, Side.Name, SideRole.Docs, Url(Step9, SideRole.Docs), true));
        Assert.Equal(SideActionKind.Close, merged.Action);
        Assert.Equal("all", merged.MainRole);
        // « Séparer sur 2 écrans » : la 2e fenêtre revient avec l'énoncé et les documents (#pane=docs), jamais en « outils ».
        var plan = PlanFor(t.KindFor(Step9));
        var split = SideWindowPlanner.Decide(plan, DualScreen.SideUrl(Step9, Server, plan.Side), SideState.Closed);
        Assert.Equal(SideActionKind.Open, split.Action);
        Assert.Equal(SideRole.Docs, split.Role);
        Assert.EndsWith("#pane=docs", split.Url);
    }

    [Fact]
    public void Etape_suivante_ordinaire_meme_fenetre_passe_aux_outils()
    {
        var shown = Url(Step9, SideRole.Docs);
        var plan = PlanFor(WorkspaceKind.Single);
        var d = SideWindowPlanner.Decide(plan, Url(Step10, SideRole.Aside), new SideState(SidePhase.Ready, Side.Name, SideRole.Docs, shown, true));
        Assert.Equal(SideActionKind.Switch, d.Action);
        Assert.Equal(SideRole.Aside, d.Role);
        Assert.Equal("all", d.MainRole);
    }

    [Fact]
    public void Outils_a_jour_d_une_etape_a_l_autre_sans_rechargement_documents_rechargent()
    {
        var aside = new SideState(SidePhase.Ready, Side.Name, SideRole.Aside, Url(Step9, SideRole.Aside), true);
        Assert.Equal(SideActionKind.Keep, SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Single), Url(Step10, SideRole.Aside), aside).Action);
        var docs = new SideState(SidePhase.Ready, Side.Name, SideRole.Docs, Url(Step9, SideRole.Docs), true);
        Assert.Equal(SideActionKind.Switch, SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Problem), Url(Step10, SideRole.Docs), docs).Action);
    }

    [Fact]
    public void Jamais_deux_chargements_a_la_fois()
    {
        var loading = new SideState(SidePhase.Loading, Side.Name, SideRole.Aside, Url(Step9, SideRole.Docs), true);
        var d = SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Problem), Url(Step10, SideRole.Docs), loading);
        Assert.Equal(SideActionKind.Wait, d.Action);
        Assert.Equal("all", d.MainRole);
    }

    [Fact]
    public void Chargement_rate_nouvel_essai_et_tout_reste_dans_la_page()
    {
        var url = Url(Step9, SideRole.Docs);
        var d = SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Problem), url, new SideState(SidePhase.Ready, Side.Name, SideRole.Docs, url, Loaded: false));
        Assert.Equal(SideActionKind.Switch, d.Action);
        Assert.Equal("all", d.MainRole);
    }

    [Fact]
    public void Ecran_debranche_ou_change_ou_page_sans_exercice()
    {
        var ready = new SideState(SidePhase.Ready, Side.Name, SideRole.Aside, Url(Step9, SideRole.Aside), true);
        // Écran du 2e débranché : plus de 2e écran -> fermer.
        Assert.Equal(SideActionKind.Close, SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Single, false, Main), Url(Step9, SideRole.Aside), ready).Action);
        // Un plus grand écran branché : la fenêtre change d'écran (fermer + ouvrir, jamais deux).
        var bigger = new ScreenInfo(@"\\.\DISPLAY4", new PixelRect(3280, 0, 2560, 1440), false);
        var moved = SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Single, false, Main, Side, bigger), Url(Step9, SideRole.Aside), ready);
        Assert.Equal(SideActionKind.Open, moved.Action);
        Assert.Equal(bigger.Name, moved.Screen);
        // Page d'attente ou assistant (pas d'URL de 2e fenêtre) : fermer ; rien d'ouvert : rien à faire.
        Assert.Equal(SideActionKind.Close, SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Single), null, ready).Action);
        Assert.Equal(SideActionKind.Keep, SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Single), null, SideState.Closed).Action);
        // Un 3e écran ne change rien à l'écran choisi (le plus grand des autres).
        Assert.Equal(SideActionKind.Keep, SideWindowPlanner.Decide(PlanFor(WorkspaceKind.Single, false, Main, Other, Side), Url(Step10, SideRole.Aside), ready).Action);
    }

    [Fact]
    public void Regrouper_et_separer_se_lisent_dans_ce_que_montre_la_page()
    {
        Assert.True(SideWindowPlanner.MergedAfterClick("work"));  // « Tout regrouper ici »
        Assert.False(SideWindowPlanner.MergedAfterClick("all"));  // « Séparer sur 2 écrans »
    }
}
