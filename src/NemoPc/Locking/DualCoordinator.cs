using System.Windows.Threading;
using NemoPc.Core.Locking;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Ce que le double écran demande à la fenêtre qui l'accueille : le verrou (couvertures, pause) ou une fenêtre ordinaire hors verrou
/// (aucune couverture). Logique de couverture : jamais d'écran libre pendant un verrou ; hors verrou, l'autre écran reste à l'élève.
/// </summary>
internal sealed class DualHost
{
    /// <summary>Verrou fini ou fenêtre principale fermée : plus rien à faire.</summary>
    public required Func<bool> Ended { get; init; }
    /// <summary>Pause (verrou) ou fenêtre réduite (hors verrou) : on ne rouvre rien pour l'instant.</summary>
    public required Func<bool> Suspended { get; init; }
    /// <summary>Écran de la fenêtre principale (celle de la question).</summary>
    public required Func<string> MainScreen { get; init; }
    /// <summary>Pendant un verrou : 2e fenêtre au premier plan absolu, sans barre des tâches (comme les couvertures).</summary>
    public required bool Locked { get; init; }
    /// <summary>Couverture actuellement sur cet écran (verrou), sinon null.</summary>
    public Func<string, CoverWindow?> CoverOn { get; init; } = _ => null;
    /// <summary>Retire et ferme cette couverture : la 2e fenêtre a chargé sa page.</summary>
    public Action<CoverWindow> ReleaseCover { get; init; } = _ => { };
    /// <summary>Refait les couvertures (verrou) ; rien hors verrou.</summary>
    public Action RefreshCovers { get; init; } = () => { };
    /// <summary>Le choix « un écran / deux écrans » a changé (hors verrou : retenu pour les prochaines fenêtres).</summary>
    public Action<bool> MergedChanged { get; init; } = _ => { };
}

/// <summary>
/// Double écran, d'un seul tenant, pour le verrou ET pour les fenêtres ordinaires (« Réviser maintenant », révision du jour) :
/// la question sur l'écran de la fenêtre principale ; sur le plus grand des autres, une 2e fenêtre qui montre les documents (tâche
/// complexe) ou le suivi et les outils (exercice ordinaire). Une seule 2e fenêtre, qui change de rôle sans se fermer (SideWindowPlanner,
/// logique pure, testée). Les deux pages ne se parlent que par ce relais : chaque message est trié (<see cref="DualScreen.SanitizeSync"/>)
/// avec la fenêtre qui l'envoie, et les commandes « calc » / « draft » / « jump » déplacent aussi le focus du clavier (la page ne le peut pas).
/// Extrait de LockController le 15/11/2026 pour servir aussi hors verrou (mêmes rôles, même regroupement / séparation).
/// </summary>
internal sealed class DualCoordinator
{
    private static readonly TimeSpan InitTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SideLoadTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SideRetryDelay = TimeSpan.FromSeconds(10);

    private readonly LockWindow _main;
    private readonly string? _serverUrl;
    private readonly DualHost _host;
    private DocsWindow? _opening; // 2e fenêtre en cours d'ouverture (voir OpenAsync)
    private DispatcherTimer? _retry; // nouvel essai après un chargement raté de la 2e fenêtre
    private SideDecision? _lastSide; // dernière décision journalisée

    public DualCoordinator(LockWindow main, string? serverUrl, DualHost host, bool merged = false)
    {
        _main = main;
        _serverUrl = serverUrl;
        _host = host;
        Merged = merged;
        // Ce que la page principale dit d'elle-même, rattaché au document qui l'a dit (voir WorkspaceTracker).
        main.DocumentStarted += url => Workspace.NewDocument(url);
        main.SameDocumentNavigated += url => Workspace.SameDocument(url);
        main.WorkspaceReceived += (kind, source) =>
        {
            var verdict = Workspace.Announce(source, kind);
            Log.Info($"Page : « {(kind == WorkspaceKind.Problem ? "problem" : "single")} » annoncé par {source ?? "?"} — {verdict switch
            {
                WorkspaceVerdict.Accepted => "retenu",
                WorkspaceVerdict.Unchanged => "déjà su",
                WorkspaceVerdict.OtherDocument => $"ignoré (autre document que {Workspace.Document ?? "?"})",
                _ => "ignoré (le document a déjà dit « problem »)"
            }}.");
            if (verdict == WorkspaceVerdict.Accepted) Apply();
        };
        main.DualSyncReceived += json => Relay(json, toSide: true);
        // « Tout regrouper » et « Séparer sur 2 écrans » envoient le même message : l'intention se lit dans ce que la page montre.
        main.DualMergeRequested += () =>
        {
            SetMerged(SideWindowPlanner.MergedAfterClick(main.DualRole));
            Log.Info($"Double écran : {(Merged ? "« Tout regrouper »" : "« Séparer sur 2 écrans »")} cliqué sur l'écran principal.");
            Apply();
        };
    }

    public WorkspaceTracker Workspace { get; } = new();
    /// <summary>L'élève a tout regroupé sur un écran (tient pour la session, ou pour la fenêtre hors verrou).</summary>
    public bool Merged { get; private set; }
    /// <summary>La 2e fenêtre, ouverte ou en cours d'ouverture.</summary>
    public DocsWindow? Side { get; private set; }

    private void SetMerged(bool merged)
    {
        if (Merged == merged) return;
        Merged = merged;
        _host.MergedChanged(merged);
    }

    /// <summary>Bascule « un écran / deux écrans » (bouton natif de la fenêtre hors verrou).</summary>
    public void Toggle()
    {
        SetMerged(!Merged);
        Log.Info($"Double écran : {(Merged ? "tout sur un écran" : "deux écrans")} (bouton de la fenêtre).");
        Apply();
    }

    /// <summary>Regroupe de force (échec d'ouverture) sans toucher au choix retenu de l'élève.</summary>
    private void FallBackToOne()
    {
        Merged = true;
        Apply();
    }

    /// <summary>L'exercice est fini côté page : plus de tâche complexe.</summary>
    public void OnSessionEnd()
    {
        Workspace.Reset();
        if (Side is not null) Apply();
    }

    public void Close()
    {
        _retry?.Stop();
        if (Side is null) return;
        var d = Side;
        Side = null;
        d.AllowClose = true;
        d.Close();
    }

    /// <summary>Recale la 2e fenêtre sur son écran (changement d'écrans, minuteur du verrou).</summary>
    public void ApplyBounds() => Side?.ApplyBounds();

    public void Hide() => Side?.Hide();
    public void Show()
    {
        if (Side is null) return;
        Side.Show();
        Side.ApplyBounds();
    }

    /// <summary>Le clavier est-il dans l'une des deux fenêtres ? (le verrou ramène sinon le focus sur la question)</summary>
    public bool Owns(IntPtr foreground) => Side is { } s && foreground == s.Handle;

    private static List<ScreenInfo> ScreensInfo() => Forms.Screen.AllScreens
        .Select(s => new ScreenInfo(s.DeviceName, new NemoPc.Core.Ai.PixelRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height), s.Primary)).ToList();

    /// <summary>Nombre d'écrans en plus de celui de la question.</summary>
    public int OtherScreens() => ScreensInfo().Count(s => s.Name != _host.MainScreen());

    // Relais entre les deux pages. Le message est trié avec la fenêtre qui l'envoie (« work » pour la principale) : une page ne peut pas
    // se faire passer pour l'autre. Les commandes déplacent aussi le clavier : Alt+K sur la question → calculatrice du 2e écran.
    private void Relay(string json, bool toSide)
    {
        var sender = toSide ? "work" : Side is { } w ? DualScreen.RoleName(w.Role) : null;
        if (DualScreen.SanitizeSync(json, sender) is not { } clean) return;
        if (toSide) Side?.SendSync(clean);
        else _main.SendDualSync(clean);
        var command = DualScreen.CommandOf(clean);
        switch (DualScreen.FocusTarget(command, Side?.Role ?? SideRole.None))
        {
            case "side" when Side is { Ready: true } side && _main.DualRole == "work":
                Log.Info($"Double écran : « {command} » demandé sur l'écran principal, focus sur le 2e écran.");
                side.FocusPage();
                break;
            case "main":
                _main.FocusPage();
                break;
        }
    }

    // Applique le plan double écran (voir DualScreen) : jamais d'élève sans question ni sans documents — la page principale garde tout
    // tant que l'autre écran ne montre pas déjà ce qu'il faut.
    public void Apply()
    {
        if (_host.Ended() || _host.Suspended()) return;
        var screens = ScreensInfo();
        var mainScreen = _host.MainScreen();
        var others = screens.Count(s => s.Name != mainScreen);
        var url = _main.CurrentUrl;
        var kind = Workspace.KindFor(url);
        var plan = DualScreen.Plan(screens, mainScreen, kind, Merged);
        var sideUrl = plan.Split ? DualScreen.SideUrl(url, _serverUrl, plan.Side) : null;
        var sideScreen = plan.Split ? Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == plan.DocsScreen) : null;
        if (sideScreen is null) sideUrl = null;
        var decision = SideWindowPlanner.Decide(plan, sideUrl, Side?.State(_opening == Side) ?? SideState.Closed);
        LogDecision(decision, kind, url);
        switch (decision.Action)
        {
            case SideActionKind.Close:
                Close();
                break;
            case SideActionKind.Open:
                Close(); // celle d'un autre écran, s'il y en a une : jamais deux 2e fenêtres
                var w = new DocsWindow(sideScreen!, decision.Role, _host.Locked);
                Side = w;
                var covered = _host.CoverOn(sideScreen!.DeviceName);
                w.SyncReceived += json => { if (Side == w) Relay(json, toSide: false); };
                w.MergeRequested += () =>
                {
                    if (Side != w) return;
                    Log.Info("Double écran : « Tout sur un seul écran » cliqué sur le 2e écran.");
                    SetMerged(true);
                    Apply();
                };
                // Chargement fini sans que personne l'attende (plus lent que 20 s, rechargement après un plantage) : on refait le point.
                w.PageLoaded += _ => { if (Side == w && _opening != w && !w.Busy) Apply(); };
                // La page de la 2e fenêtre a pris le clavier en se chargeant : il revient à la question (essai réel du 15/11, 0.1.142).
                w.FocusTaken += () =>
                {
                    if (Side != w || _host.Ended()) return;
                    Log.Info("Double écran : la 2e fenêtre a pris le clavier en se chargeant ; retour à la question.");
                    _main.FocusPage();
                };
                w.Show();
                w.ApplyBounds();
                covered?.ApplyBounds(); // la couverture repasse DEVANT la fenêtre qui charge : l'écran n'est jamais vide ni libre
                _ = OpenAsync(w, covered, sideUrl!);
                break;
            case SideActionKind.Switch:
                _ = SwitchAsync(Side!, decision.Role, sideUrl!);
                break;
        }
        // « work » seulement si l'autre écran montre DÉJÀ l'énoncé ou les outils ; sinon tout reste dans la page.
        _main.SetDual(decision.MainRole, others > 0);
        _main.SetDualToggle(others > 0 && DualScreen.SideUrl(url, _serverUrl, SideRole.Aside) is not null, decision.MainRole == "work");
        _host.RefreshCovers();
    }

    private void LogDecision(SideDecision d, WorkspaceKind kind, string? url)
    {
        if (_lastSide is not null && _lastSide.Action == d.Action && _lastSide.Role == d.Role && _lastSide.Screen == d.Screen
            && _lastSide.Url == d.Url && _lastSide.MainRole == d.MainRole) return;
        _lastSide = d;
        var role = d.Role == SideRole.None ? "aucun" : DualScreen.RoleName(d.Role);
        Log.Info($"Double écran{(_host.Locked ? "" : " (hors verrou)")} : {d.Action} — {d.Reason} ; 2e fenêtre {role}{(d.Screen is null ? "" : " sur " + d.Screen)} ; page {(kind == WorkspaceKind.Problem ? "problème" : "ordinaire")}"
            + $" ({url ?? "aucune"}) ; principale « {d.MainRole} »{(Merged ? " ; regroupé par l'élève" : "")}.");
    }

    // Même fenêtre, autre rôle ou autre exercice : le rôle d'abord (la page suivante naît avec), puis la page.
    private async Task SwitchAsync(DocsWindow w, SideRole role, string url)
    {
        try
        {
            var loaded = await w.SwitchAsync(role, url, SideLoadTimeout);
            if (Side != w) return;
            if (loaded) { Apply(); return; } // la page principale a pu changer pendant le chargement ; refait aussi « work »/« all » et les couvertures
            // Échec : tout reste dans la page principale, la couverture revient sur l'écran, et on réessaie plus tard (jamais en boucle serrée).
            Log.Warn($"2e fenêtre lente à charger ({DualScreen.RoleName(role)}, {url}) : la page principale garde tout ; nouvel essai dans {SideRetryDelay.TotalSeconds:0} s.");
            _main.SetDual("all", Forms.Screen.AllScreens.Length > 1);
            _host.RefreshCovers();
            if (_retry is null)
            {
                _retry = new DispatcherTimer { Interval = SideRetryDelay };
                _retry.Tick += (_, _) => { _retry.Stop(); Apply(); };
            }
            _retry.Stop();
            _retry.Start();
        }
        catch (Exception ex) { Log.Warn("Changement de la 2e fenêtre impossible : " + ex.Message); }
    }

    private async Task OpenAsync(DocsWindow w, CoverWindow? covered, string url)
    {
        _opening = w;
        try
        {
            var init = w.InitializeAsync(new Uri(url).Host);
            if (await Task.WhenAny(init, Task.Delay(InitTimeout)) != init) throw new TimeoutException("WebView2 de la 2e fenêtre pas prêt.");
            await init;
            // Trois essais : au démarrage (réseau qui revient, blocage de sites qui redémarre) le premier chargement échoue souvent.
            var loaded = false;
            for (var attempt = 1; attempt <= 3 && !loaded && Side == w && !_host.Ended(); attempt++)
            {
                var target = DualScreen.SideUrl(_main.CurrentUrl, _serverUrl, w.Role) ?? url;
                loaded = await w.NavigateAndWaitAsync(target, SideLoadTimeout);
                if (!loaded && attempt < 3) { Log.Warn($"2e fenêtre : chargement échoué, essai {attempt}/3."); await Task.Delay(TimeSpan.FromSeconds(2)); }
            }
            if (Side != w || _host.Ended()) return;
            if (!loaded) throw new TimeoutException("Page de la 2e fenêtre pas chargée après 3 essais.");
            // La couverture de cet écran n'est retirée qu'une fois la page chargée : l'écran n'est jamais libre un instant.
            if (covered is not null) _host.ReleaseCover(covered);
            _opening = null;
            Apply(); // rôle ou exercice ont pu changer pendant l'ouverture ; finit par RefreshCovers
        }
        catch (Exception ex)
        {
            _opening = null;
            Log.Warn("2e fenêtre impossible : tout est regroupé sur l'écran principal. " + ex.Message);
            if (Side == w) FallBackToOne();
            else { w.AllowClose = true; w.Close(); }
        }
    }
}
