using System.Windows.Threading;
using Microsoft.Win32;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Orchestre UN verrouillage à l'écran : fenêtre de révision + caches sur les autres écrans, compte à rebours,
/// maintien au premier plan, et fin par <see cref="LockSession"/> (session terminée ou heure de fin du créneau).
/// Deux phases dans la même fenêtre verrouillée : construction (Claude, via le MCP nemo, prépare la session) puis
/// exercice (la page publiée) — <see cref="EnterBuildPhaseAsync"/> est le seul chemin qui (re)lance la première,
/// que ce soit au tout début, après un arrêt anticipé (« Nouvelle série ») ou après une session finie
/// (« Réitérer ») : plus aucune génération à froid dans le flux verrouillé.
/// À utiliser depuis le thread de l'interface.
/// </summary>
internal sealed class LockController
{
    /// <summary>WebView2 doit être prêt dans ce délai, sinon on libère le PC (jamais un écran noir qui attend).</summary>
    private static readonly TimeSpan InitTimeout = TimeSpan.FromSeconds(20);
    /// <summary>Chargement de la page de la 2e fenêtre (documents ou outils) avant de retirer la couverture de son écran.</summary>
    private static readonly TimeSpan SideLoadTimeout = TimeSpan.FromSeconds(20);
    /// <summary>Après un chargement raté de la 2e fenêtre (changement de rôle ou d'étape), délai avant le nouvel essai.</summary>
    private static readonly TimeSpan SideRetryDelay = TimeSpan.FromSeconds(10);

    /// <summary>Une navigation (claude.ai ou la page d'exercice) doit charger dans ce délai ; au-delà, on tente
    /// quand même la suite (l'injection du prompt reboucle déjà si l'éditeur n'est pas encore là) plutôt que de
    /// bloquer indéfiniment — un vrai échec de chargement est de toute façon rattrapé par <c>LoadFailed</c>.</summary>
    private static readonly TimeSpan NavigationTimeout = TimeSpan.FromSeconds(15);

    public bool IsLocked { get; private set; }

    /// <summary>L'adresse de la conversation Claude qui a construit la session du DERNIER verrou (null si la session
    /// venait d'ailleurs : reprise, réserve hors ligne, pré-construction silencieuse). Sert à rouvrir cette
    /// conversation à la fin de la session — c'est là que Claude reçoit le résultat et débriefe.</summary>
    public string? ClaudeConversationUrl { get; private set; }

    /// <summary>Vrai si le DERNIER verrou s'est terminé sur la page de résultats laissée ouverte (session finie sur CE PC) :
    /// c'est alors son bouton « Retour à Claude » qui ouvre Claude, pas l'appelant (voir SessionRunner).</summary>
    public bool ResultsShown { get; private set; }

    /// <summary>Attente avant de recharger une page injoignable (voir <see cref="LockSession.ShouldAbortOnUnreachable"/>).</summary>
    private static readonly TimeSpan UnreachableRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Au bout de combien de temps sans confirmation du serveur on explique à l'élève que son résultat est
    /// seulement enregistré (sinon le message clignoterait à chaque fin de session, réseau normal).</summary>
    private static readonly TimeSpan LocalCompletionNoticeDelay = TimeSpan.FromSeconds(3);

    /// <param name="session">La session programmée (bornes du verrou).</param>
    /// <param name="waitForBuiltExerciseAsync">Attend qu'un exercice/parcours ait été publié depuis l'instant
    /// donné (poll du serveur nemo) ; renvoie son URL, ou null si annulé.</param>
    /// <param name="onExerciseReady">Appelé dès qu'un exercice devient l'exercice affiché (construit ou repris) —
    /// pour que l'appelant puisse le mémoriser (reprise après veille).</param>
    /// <param name="resumeExerciseUrl">Si fourni, saute la phase de construction et verrouille directement dessus
    /// (reprise d'une session interrompue).</param>
    /// <param name="pendingBuild">Si fourni (et <paramref name="resumeExerciseUrl"/> absent), une construction a
    /// déjà été lancée EN ARRIÈRE-PLAN avant le verrou (pré-construction ~5 min avant, voir SessionRunner) :
    /// affiche <paramref name="waitingPageUrl"/> le temps de l'attendre, au lieu de (re)passer par claude.ai.
    /// Si elle échoue/est annulée, repli sur la phase de construction normale.</param>
    /// <param name="reserveExerciseUrl">Filet de secours hors ligne (voir SessionRunner.RefreshReserveExerciseAsync) :
    /// utilisé SEULEMENT si la construction échoue totalement (page Claude injoignable dès le départ, ou aucun
    /// exercice jamais publié) et qu'aucun exercice n'a encore été affiché — jamais à la place d'une construction
    /// qui aboutit normalement.</param>
    /// <param name="requestPause">Demande une pause d'urgence (sortie d'urgence du profil, comme sur Android : 5 min, 2 par jour,
    /// compteur du serveur, repli local — voir <c>EmergencyExits</c>) ; null = pas de bouton de pause. Le créneau ne s'allonge JAMAIS.</param>
    /// <param name="pausesRemaining">Pauses restantes aujourd'hui (serveur, sinon compteur local), pour le libellé du bouton.</param>
    /// <param name="requestPause">Demande une pause d'urgence (sortie d'urgence du profil, comme sur Android : 5 min, 2 par jour,
    /// compteur du serveur, repli local — voir <c>EmergencyExits</c>) ; null = pas de bouton de pause. Le créneau ne s'allonge JAMAIS.</param>
    /// <param name="pausesRemaining">Pauses restantes aujourd'hui (serveur, sinon compteur local), pour le libellé du bouton.</param>
    /// <param name="devEscape">Esc x3 déverrouille : mode développement uniquement.</param>
    /// <param name="subject">Matière demandée (session lancée depuis /planning) : ajoutée à chaque prompt de
    /// construction de CE verrou, « Réitérer » et « Nouvelle série » compris — l'élève reste sur sa matière.</param>
    public async Task<LockEnd> RunAsync(
        LockSession session,
        Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> waitForBuiltExerciseAsync,
        Action<string> onExerciseReady,
        bool devEscape = false,
        string? resumeExerciseUrl = null,
        Func<Task<string?>>? pendingBuild = null,
        string? waitingPageUrl = null,
        string? reserveExerciseUrl = null,
        Func<LockWindow, Task>? afterLoad = null,
        string? subject = null,
        string? exerciseServerUrl = null,
        Action? onGenerated = null,
        Action<LockWindow, string>? onExerciseLink = null,
        Action? onHomeRequested = null,
        Func<DateTimeOffset, Task<EmergencyOutcome>>? requestPause = null,
        Func<Task<int>>? pausesRemaining = null)
    {
        if (IsLocked) throw new InvalidOperationException("Un verrou est déjà actif.");
        IsLocked = true;
        ClaudeConversationUrl = null;
        ResultsShown = false;
        Log.Info($"Verrou démarré pour la session {session.Session.Id}, jusqu'à {session.EndsAt.ToLocalTime():HH:mm:ss}.");

        var main = new LockWindow(locked: true, "Session de révision") { ExerciseServerUrl = exerciseServerUrl };
        main.SetLockEnd(session.EndsAt); // le lecteur de séance affiche le temps restant réel (PageLockContract)
        main.HomeRequested += () => onHomeRequested?.Invoke();
        if (onExerciseLink is not null) main.ExerciseOpenRequested += url => onExerciseLink(main, url);
        var initialHost = resumeExerciseUrl is not null ? new Uri(resumeExerciseUrl).Host
            : pendingBuild is not null && waitingPageUrl is not null ? new Uri(waitingPageUrl).Host
            : main.Assistant.Host;
        var covers = new List<CoverWindow>();
        // Double écran des tâches complexes : l'énoncé et les documents passent sur l'autre écran (voir DualScreen).
        DocsWindow? docs = null;
        // Ce que la page principale dit d'elle-même, rattaché au document qui l'a dit (voir WorkspaceTracker).
        var workspace = new WorkspaceTracker();
        SideDecision? lastSide = null; // dernière décision journalisée (on ne réécrit pas la même à chaque événement)
        var dualMerged = false; // l'élève a regroupé sur un écran : tient pour la session
        var done = new TaskCompletionSource<LockEnd>();
        var buildPhaseCts = new CancellationTokenSource();
        CancellationTokenSource? activeBuild = null;
        var exerciseShown = false;
        var triedReserve = false;

        var unreachableNotice = false;
        var localNoticeShown = false;
        // La session a été finie SUR CETTE PAGE (résultat posté ou enregistré localement) : à la fin, on garde la page de
        // résultats au lieu de tout fermer. Faux pour une fin venue d'ailleurs (verrou partagé libéré par un autre PC).
        var finishedHere = false;
        // État affiché par le bandeau et les écrans secondaires (un écran branché en cours de route le reprend).
        string stageSubject = "", stageSpec = "";
        int answersCorrect = 0, answersWrong = 0, answerStreak = 0;

        void OnReady(string url)
        {
            exerciseShown = true;
            session.OfflineReady = false; // un AUTRE exercice : sa page annoncera elle-même quand son parcours est en mémoire
            onExerciseReady(url);
        }

        /// <summary>Retient la conversation Claude qui vient de construire la session (la page est encore claude.ai,
        /// juste avant de basculer sur l'exercice) : c'est celle qu'on rouvrira à la fin.</summary>
        void RememberConversation()
        {
            if (main.Assistant.ConversationUrl(main.CurrentUrl) is { } conversation) ClaudeConversationUrl = conversation;
        }

        /// <summary>Bascule sur la réserve hors ligne si la construction échoue totalement — jamais si un exercice
        /// a déjà été affiché une fois (un incident réseau après coup est déjà couvert par le service worker de
        /// nemo-https, pas par la réserve), et une seule fois par verrou (pas de boucle si la réserve elle-même
        /// est injoignable).</summary>
        bool TryFallbackToReserve()
        {
            if (reserveExerciseUrl is null || triedReserve || exerciseShown || done.Task.IsCompleted) return false;
            triedReserve = true;
            Log.Warn("Construction impossible : repli sur la réserve hors ligne.");
            OnReady(reserveExerciseUrl);
            main.SetAllowedHost(new Uri(reserveExerciseUrl).Host);
            _ = NavigateAndWaitLoadedAsync(reserveExerciseUrl);
            return true;
        }

        // Jeux et programmes qui tournent « à vie » derrière le verrou : fermés (voir HogWatchdog).
        var hogs = new NemoPc.Focus.HogWatchdog();
        hogs.Start();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var focus = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        // Pause d'urgence : les fenêtres du verrou sont masquées, seule la petite fenêtre de pause reste (voir BeginPause).
        var pause = new LockPause();
        PauseWindow? pauseWindow = null;
        int? pausesLeft = null;
        var pauseArmed = false; // premier appui = « Confirmer la pause ? », second appui (4 s) = la demande
        var armTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        var noteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };

        string mainScreenDeviceName = ""; // écran de la fenêtre principale (voir RefreshCovers)
        DispatcherTimer? displayDebounce = null; // changements d'écrans regroupés (voir OnDisplaySettingsChanged)
        DocsWindow? opening = null; // 2e fenêtre en cours d'ouverture (voir OpenDocsAsync)
        DispatcherTimer? sideRetry = null; // nouvel essai après un chargement raté de la 2e fenêtre
        DispatcherTimer NewSideRetry()
        {
            var t = new DispatcherTimer { Interval = SideRetryDelay };
            t.Tick += (_, _) => { t.Stop(); ApplyDualPlan(); };
            return t;
        }
        // Boutons « Retour à Claude » (page) et principal du bandeau : réassignés quand la page de résultats prend le relais.
        Action onBack = () =>
        {
            // Série arrêtée avant la fin : le verrou continue, on le DIT (un bouton muet serait pire).
            Log.Info("« Retour à Claude » pendant le verrou : la session n'est pas finie, le verrou continue.");
            main.ShowNotice($"Série pas finie : le PC reste verrouillé jusqu'à {session.EndsAt.ToLocalTime():HH:mm} (ou relance une série).", "Nouvelle série", offerFinish: false);
        };
        Action onFinish = End;

        void End()
        {
            if (done.Task.IsCompleted) return;
            buildPhaseCts.Cancel();
            hogs.Dispose();
            tick.Stop();
            focus.Stop();
            armTimer.Stop();
            noteTimer.Stop();
            ClosePauseWindow();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            sideRetry?.Stop();
            main.AllowClose = true;
            foreach (var c in covers) c.AllowClose = true;
            CloseDocs();
            main.Close();
            foreach (var c in covers) c.Close();
            IsLocked = false;
            Log.Info($"Verrou terminé : {session.Ended}.");
            done.TrySetResult(session.Ended);
        }

        /// <summary>Session menée au bout ICI : le PC est libéré (écrans secondaires rendus, plus de premier plan forcé),
        /// mais la page de résultats reste à l'écran, avec « Retour à Claude » (bandeau et page) pour le débrief.</summary>
        void ReleaseToResults()
        {
            if (done.Task.IsCompleted) return;
            buildPhaseCts.Cancel();
            hogs.Dispose();
            tick.Stop();
            focus.Stop();
            main.SetLockEnd(null); // PC libéré : la page n'affiche plus de verrou ni ne bloque ses sorties
            armTimer.Stop();
            noteTimer.Stop();
            if (pause.Active || pauseWindow is not null)
            {
                pause.Resume();
                ClosePauseWindow();
                main.Show(); // masquée par la pause : la page de résultats doit se voir
            }
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            sideRetry?.Stop();
            foreach (var c in covers)
            {
                c.AllowClose = true;
                c.Close();
            }
            covers.Clear();
            CloseDocs();
            main.SetDual("all", false);
            main.EnterResultsMode($"Session terminée — bravo ! Lis ton bilan, puis « Retour à {main.Assistant.Label} » pour le débrief.");
            var claudeUrl = ClaudeConversationUrl ?? main.Assistant.NewChatUrl;
            var gone = false;
            void Back()
            {
                if (gone) return;
                gone = true;
                Log.Info(ClaudeConversationUrl is null ? "Retour à Claude : nouvelle conversation." : "Retour à Claude : conversation de la session.");
                main.GoToClaude(claudeUrl);
            }
            onBack = Back;
            onFinish = Back;
            IsLocked = false;
            ResultsShown = true;
            Log.Info("Verrou terminé : Completed — page de résultats laissée ouverte, PC libéré.");
            done.TrySetResult(LockEnd.Completed);
        }

        // Ecran branché/débranché EN PLEIN VERROU (portable posé sur un dock, projecteur relié...) : sans ça, les
        // écrans de couverture étaient fixés une fois pour toutes au démarrage — un écran fraîchement branché
        // restait utilisable pendant tout le reste de la session.
        void RefreshCovers()
        {
            if (done.Task.IsCompleted || pause.Active) return; // en pause aucune fenêtre ne reparaît : EndPause refait le point
            // L'écran de la 2e fenêtre n'est libéré de sa couverture qu'une fois sa page vraiment chargée (jamais d'écran libre un instant).
            var keep = ScreenLayout.CoverNames(ScreensInfo(), mainScreenDeviceName, docs?.DeviceName, docs is { Ready: true });
            var wanted = Forms.Screen.AllScreens.Where(s => keep.Contains(s.DeviceName)).ToList();
            for (var i = covers.Count - 1; i >= 0; i--)
            {
                if (wanted.Any(s => s.DeviceName == covers[i].DeviceName)) continue;
                covers[i].AllowClose = true;
                covers[i].Close();
                covers.RemoveAt(i);
            }
            foreach (var s in wanted.Where(s => !covers.Any(c => c.DeviceName == s.DeviceName)))
            {
                var cover = new CoverWindow(s);
                cover.ApplyState(stageSubject, stageSpec, answersCorrect, answersWrong, answerStreak);
                covers.Add(cover);
                cover.Show();
                cover.ApplyBounds();
            }
        }
        void CloseDocs()
        {
            if (docs is null) return;
            var d = docs;
            docs = null;
            d.AllowClose = true;
            d.Close();
        }

        List<ScreenInfo> ScreensInfo() => Forms.Screen.AllScreens
            .Select(s => new ScreenInfo(s.DeviceName, new NemoPc.Core.Ai.PixelRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height), s.Primary)).ToList();

        // Applique le plan double écran (voir DualScreen) : la question sur l'écran principal ; sur le plus grand des autres,
        // les documents (tâche complexe) ou le suivi et les outils (exercice ordinaire). Une seule 2e fenêtre, qui change de rôle
        // sans se fermer ; ce qu'elle doit faire est décidé par SideWindowPlanner (logique pure, testée). Jamais d'élève sans question
        // ni sans documents : la page principale garde tout tant que l'autre écran ne montre pas déjà ce qu'il faut.
        void ApplyDualPlan()
        {
            if (done.Task.IsCompleted || pause.Active) return;
            var screens = ScreensInfo();
            var others = screens.Count(s => s.Name != mainScreenDeviceName);
            var url = main.CurrentUrl;
            var kind = workspace.KindFor(url);
            var plan = DualScreen.Plan(screens, mainScreenDeviceName, kind, dualMerged);
            var sideUrl = plan.Split ? DualScreen.SideUrl(url, exerciseServerUrl, plan.Side) : null;
            var sideScreen = plan.Split ? Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == plan.DocsScreen) : null;
            if (sideScreen is null) sideUrl = null;
            var decision = SideWindowPlanner.Decide(plan, sideUrl, docs?.State(opening == docs) ?? SideState.Closed);
            LogSideDecision(decision, kind, url);
            switch (decision.Action)
            {
                case SideActionKind.Close:
                    CloseDocs();
                    break;
                case SideActionKind.Open:
                    CloseDocs(); // celle d'un autre écran, s'il y en a une : jamais deux 2e fenêtres
                    var w = new DocsWindow(sideScreen!, decision.Role);
                    docs = w;
                    var covered = covers.FirstOrDefault(c => c.DeviceName == sideScreen!.DeviceName);
                    w.SyncReceived += json => main.SendDualSync(json);
                    w.MergeRequested += () =>
                    {
                        if (docs != w) return;
                        Log.Info("Double écran : « Tout sur un seul écran » cliqué sur le 2e écran.");
                        dualMerged = true;
                        ApplyDualPlan();
                    };
                    // Chargement fini sans que personne l'attende (plus lent que 20 s, rechargement après un plantage) : on refait le point.
                    w.PageLoaded += _ => { if (docs == w && opening != w && !w.Busy) ApplyDualPlan(); };
                    w.Show();
                    w.ApplyBounds();
                    covered?.ApplyBounds(); // la couverture repasse DEVANT la fenêtre qui charge : l'écran n'est jamais vide ni libre
                    _ = OpenDocsAsync(w, covered, sideUrl!);
                    break;
                case SideActionKind.Switch:
                    _ = SwitchSideAsync(docs!, decision.Role, sideUrl!);
                    break;
            }
            // « work » seulement si l'autre écran montre DÉJÀ l'énoncé ou les outils ; sinon tout reste dans la page.
            main.SetDual(decision.MainRole, others > 0);
            RefreshCovers();
        }

        void LogSideDecision(SideDecision d, WorkspaceKind kind, string? url)
        {
            if (lastSide is not null && lastSide.Action == d.Action && lastSide.Role == d.Role && lastSide.Screen == d.Screen
                && lastSide.Url == d.Url && lastSide.MainRole == d.MainRole) return;
            lastSide = d;
            var role = d.Role == SideRole.None ? "aucun" : DualScreen.RoleName(d.Role);
            Log.Info($"Double écran : {d.Action} — {d.Reason} ; 2e fenêtre {role}{(d.Screen is null ? "" : " sur " + d.Screen)} ; page {(kind == WorkspaceKind.Problem ? "problème" : "ordinaire")}"
                + $" ({url ?? "aucune"}) ; principale « {d.MainRole} »{(dualMerged ? " ; regroupé par l'élève" : "")}.");
        }

        // Même fenêtre, autre rôle ou autre exercice : le rôle d'abord (la page suivante naît avec), puis la page.
        async Task SwitchSideAsync(DocsWindow w, SideRole role, string url)
        {
            try
            {
                var loaded = await w.SwitchAsync(role, url, SideLoadTimeout);
                if (docs != w) return;
                if (loaded) { ApplyDualPlan(); return; } // la page principale a pu changer pendant le chargement ; refait aussi « work »/« all » et les couvertures
                // Échec : tout reste dans la page principale, la couverture revient sur l'écran, et on réessaie plus tard (jamais en boucle serrée).
                Log.Warn($"2e fenêtre lente à charger ({DualScreen.RoleName(role)}, {url}) : la page principale garde tout, la couverture revient ; nouvel essai dans {SideRetryDelay.TotalSeconds:0} s.");
                main.SetDual("all", Forms.Screen.AllScreens.Length > 1);
                RefreshCovers();
                sideRetry ??= NewSideRetry();
                sideRetry.Stop();
                sideRetry.Start();
            }
            catch (Exception ex) { Log.Warn("Changement de la 2e fenêtre impossible : " + ex.Message); }
        }

        async Task OpenDocsAsync(DocsWindow w, CoverWindow? covered, string url)
        {
            opening = w;
            try
            {
                var init = w.InitializeAsync(new Uri(url).Host);
                if (await Task.WhenAny(init, Task.Delay(InitTimeout)) != init) throw new TimeoutException("WebView2 de la 2e fenêtre pas prêt.");
                await init;
                // Trois essais : au démarrage (réseau qui revient, blocage de sites qui redémarre) le premier chargement échoue souvent.
                var loaded = false;
                for (var attempt = 1; attempt <= 3 && !loaded && docs == w && !done.Task.IsCompleted; attempt++)
                {
                    var target = DualScreen.SideUrl(main.CurrentUrl, exerciseServerUrl, w.Role) ?? url;
                    loaded = await w.NavigateAndWaitAsync(target, SideLoadTimeout);
                    if (!loaded && attempt < 3) { Log.Warn($"2e fenêtre : chargement échoué, essai {attempt}/3."); await Task.Delay(TimeSpan.FromSeconds(2)); }
                }
                if (docs != w || done.Task.IsCompleted) return;
                if (!loaded) throw new TimeoutException("Page de la 2e fenêtre pas chargée après 3 essais.");
                // La couverture de cet écran n'est retirée qu'une fois la page chargée : l'écran n'est jamais libre un instant.
                if (covered is not null && covers.Remove(covered))
                {
                    covered.AllowClose = true;
                    covered.Close();
                }
                opening = null;
                ApplyDualPlan(); // rôle ou exercice ont pu changer pendant l'ouverture ; finit par RefreshCovers
            }
            catch (Exception ex)
            {
                opening = null;
                Log.Warn("2e fenêtre impossible : tout est regroupé sur l'écran principal. " + ex.Message);
                if (docs == w) { dualMerged = true; ApplyDualPlan(); }
                else { w.AllowClose = true; w.Close(); }
            }
        }

        // Écran branché, débranché, résolution ou écran principal changés EN PLEIN VERROU. L'événement arrive sur un fil du
        // système (pas celui des fenêtres : créer ou fermer une fenêtre depuis là levait une exception) et souvent en rafale :
        // on repasse sur le fil des fenêtres et on attend 400 ms que ça se calme.
        void OnDisplaySettingsChanged(object? sender, EventArgs e) => main.Dispatcher.BeginInvoke(() =>
        {
            if (done.Task.IsCompleted) return;
            if (displayDebounce is null)
            {
                displayDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                displayDebounce.Tick += (_, _) => { displayDebounce.Stop(); OnDisplaysSettled(); };
            }
            displayDebounce.Stop();
            displayDebounce.Start();
        });
        void OnDisplaysSettled()
        {
            if (done.Task.IsCompleted) return;
            // La question garde son écran tant qu'il existe ; sinon elle passe sur l'écran principal restant.
            var resolved = ScreenLayout.ResolveMain(ScreensInfo(), mainScreenDeviceName);
            if (resolved is not null && resolved != mainScreenDeviceName && Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == resolved) is { } screen)
            {
                Log.Info($"Écran de la question débranché : passage sur {resolved}.");
                mainScreenDeviceName = resolved;
                main.PlaceOn(screen);
            }
            Log.Info("Écrans changés : " + string.Join(" ; ", Forms.Screen.AllScreens.Select(sc => $"{sc.DeviceName} {sc.Bounds.Width}×{sc.Bounds.Height} en ({sc.Bounds.X},{sc.Bounds.Y}){(sc.Primary ? " principal" : "")}")) + ".");
            main.ApplyBounds();
            docs?.ApplyBounds();
            foreach (var c in covers) c.ApplyBounds();
            ApplyDualPlan(); // ferme ce qui n'a plus d'écran, ouvre ce qu'il faut, puis refait les couvertures
            RefreshCovers(); // aussi en pause (ApplyDualPlan ne fait rien en pause)
        }

        // ---- Pause d'urgence ----
        void ClosePauseWindow()
        {
            if (pauseWindow is not { } w) return;
            pauseWindow = null;
            w.AllowClose = true;
            w.Close();
        }
        void RefreshPauseLabel() => main.SetPauseLabel(LockPause.ButtonLabel(EmergencyExits.DefaultMinutes, pausesLeft));
        void NotePause(string text)
        {
            armTimer.Stop();
            pauseArmed = false;
            main.SetPauseLabel(text, enabled: false);
            noteTimer.Stop();
            noteTimer.Start();
        }
        armTimer.Tick += (_, _) =>
        {
            armTimer.Stop();
            pauseArmed = false;
            RefreshPauseLabel();
        };
        noteTimer.Tick += (_, _) =>
        {
            noteTimer.Stop();
            RefreshPauseLabel();
        };

        void BeginPause(DateTimeOffset now, int minutes, bool local)
        {
            var until = pause.Grant(session, now, minutes);
            Log.Info($"Pause d'urgence jusqu'à {until.ToLocalTime():HH:mm:ss} ({(local ? "compteur local" : "serveur")}) ; le créneau finit toujours à {session.EndsAt.ToLocalTime():HH:mm:ss}.");
            focus.Stop();
            hogs.Stop();
            var w = new PauseWindow(mainScreenDeviceName, session.EndsAt);
            pauseWindow = w;
            w.ResumeRequested += () => EndPause("Reprise anticipée de la pause.");
            w.Update(pause.Remaining(now));
            w.Show();
            main.Hide();
            foreach (var c in covers) c.Hide();
            docs?.Hide();
        }

        void EndPause(string reason)
        {
            if (!pause.Active && pauseWindow is null) return;
            pause.Resume();
            ClosePauseWindow();
            Log.Info(reason + " Le verrou reprend.");
            if (done.Task.IsCompleted) return;
            main.Show();
            main.ApplyBounds();
            if (docs is not null) { docs.Show(); docs.ApplyBounds(); }
            foreach (var c in covers) { c.Show(); c.ApplyBounds(); } // après la 2e fenêtre : si elle charge encore, la couverture reste devant
            ApplyDualPlan(); // des écrans ont pu changer pendant la pause (finit par RefreshCovers)
            hogs.Start();
            focus.Start();
            main.Activate();
            NativeMethods.ForceForeground(main.Handle);
        }

        async void OnPauseRequested()
        {
            if (requestPause is null || done.Task.IsCompleted) return;
            try
            {
                var now = DateTimeOffset.Now;
                var refusal = pause.Check(session, now);
                if (refusal != PauseRefusal.None)
                {
                    NotePause(LockPause.RefusalText(refusal));
                    return;
                }
                if (!pauseArmed)
                {
                    pauseArmed = true;
                    main.SetPauseLabel("Confirmer la pause ?");
                    armTimer.Stop();
                    armTimer.Start();
                    return;
                }
                armTimer.Stop();
                pauseArmed = false;
                if (!pause.TryBeginRequest(session, now)) return;
                main.SetPauseLabel("Pause…", enabled: false);
                EmergencyOutcome outcome;
                try { outcome = await requestPause(now); }
                finally { pause.EndRequest(); }
                if (done.Task.IsCompleted) return;
                if (outcome.Remaining is { } left) pausesLeft = left;
                if (!outcome.Allowed)
                {
                    Log.Info("Pause refusée : " + outcome.Kind);
                    NotePause(outcome.Kind == EmergencyKind.Denied ? "Plus de pause aujourd'hui (2 par jour)" : "Plus de pause aujourd'hui");
                    return;
                }
                if (session.Ended != LockEnd.None) return;
                BeginPause(DateTimeOffset.Now, outcome.Minutes, outcome.Kind == EmergencyKind.GrantedLocal);
            }
            catch (Exception ex)
            {
                Log.Warn("Pause impossible : " + ex.Message);
                if (!done.Task.IsCompleted) NotePause("Pause impossible, réessaie");
            }
        }

        async Task LoadPausesLeftAsync()
        {
            try
            {
                var n = await pausesRemaining!();
                if (done.Task.IsCompleted) return;
                pausesLeft = n;
                if (!pauseArmed && !noteTimer.IsEnabled) RefreshPauseLabel();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("Pauses restantes illisibles : " + ex.Message); }
        }

        /// <summary>Navigue et attend le chargement (ou le délai, ou la fin du verrou) — jamais un blocage indéfini.</summary>
        async Task NavigateAndWaitLoadedAsync(string url)
        {
            var loaded = new TaskCompletionSource();
            void OnLoaded() => loaded.TrySetResult();
            main.PageLoaded += OnLoaded;
            try
            {
                main.Navigate(url);
                await Task.WhenAny(loaded.Task, done.Task, Task.Delay(NavigationTimeout));
            }
            finally
            {
                main.PageLoaded -= OnLoaded;
            }
        }

        var onRestart = () => { }; // réassigné selon la phase (item 3) : relancer la construction, ou Réitérer/Nouvelle série

        async Task EnterBuildPhaseAsync(BuildReason reason)
        {
            if (done.Task.IsCompleted) return;
            activeBuild?.Cancel();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(buildPhaseCts.Token);
            activeBuild = attempt;
            try
            {
                onRestart = () => _ = EnterBuildPhaseAsync(reason); // "ça n'avance pas, relancer" pendant CETTE construction
                var since = DateTimeOffset.Now;
                var prompt = ClaudeBuildPrompt.BuildPromptText(reason, session.Session.Minutes, session.EndsAt, subject);
                string? url = null;

                // Fournisseur natif choisi et prêt : le modèle construit la session sans le site de l'assistant (aucune page claude.ai à l'écran).
                // S'il échoue, on retombe tout de suite sur le site : le PC ne reste jamais devant un écran d'attente pour rien.
                using var native = NativeBuildRun.TryStart(prompt, background: false);
                if (native is not null)
                {
                    main.ShowGenerationWaiting();
                    using var nativeProgress = new BuildProgressNotice(text => main.ShowNotice(text, "Relancer", false), label: native.ProviderLabel);
                    using var linked = native.LinkTo(attempt.Token);
                    try
                    {
                        url = await main.WaitForExerciseAsync(exerciseServerUrl, since, nativeProgress.ReportStatus, waitForBuiltExerciseAsync, linked.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        if (attempt.IsCancellationRequested) return; // fin de créneau pendant la construction
                    }
                    if (done.Task.IsCompleted || attempt.IsCancellationRequested) return;
                    if (url is null)
                    {
                        Log.Warn("Construction native sans résultat : repli sur le site de l'assistant.");
                        main.HideGenerationWaiting();
                    }
                }

                BuildProgressNotice? progress = null;
                if (url is null)
                {
                    main.SetAllowedHost(main.Assistant.Host);
                    main.ShowNotice($"Ouverture de {main.Assistant.Label} pour préparer ta session…", "Relancer", false);
                    since = DateTimeOffset.Now;
                    await NavigateAndWaitLoadedAsync(main.Assistant.NewChatUrl);
                    if (done.Task.IsCompleted || attempt.IsCancellationRequested) return;

                    var pick = ModelSettings.PickFor(main.Assistant, background: false);
                    _ = main.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(main.Assistant.Adapt(prompt), pick));
                    ModelSettings.ReportLater(main, pick, "session verrouillée");

                    progress = new BuildProgressNotice(text => main.ShowNotice(text, "Relancer", false), main.Assistant);
                    try
                    {
                        url = await main.WaitForExerciseAsync(exerciseServerUrl, since, progress.ReportStatus, waitForBuiltExerciseAsync, attempt.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        progress.Dispose();
                        return; // fin de créneau pendant la construction : End() a déjà été déclenché par le tick
                    }
                    if (done.Task.IsCompleted || attempt.IsCancellationRequested) { progress.Dispose(); return; }
                    if (url is null)
                    {
                        progress.Dispose();
                        TryFallbackToReserve(); // rien n'a jamais pu être publié : le bouton "Relancer" reste sinon la seule option
                        return;
                    }
                }

                // Arrete le minuteur AVANT d'effacer le bandeau (pas apres, via le `using` en fin de methode) :
                // sinon une derniere estampille toutes les 5 s pouvait retomber PENDANT le long
                // NavigateAndWaitLoadedAsync ci-dessous (jusqu'a NavigationTimeout = 15 s) et reecrire "Claude
                // prepare ta session… (m:ss)" PAR-DESSUS le bandeau tout juste vide — plus rien ne l'effacait
                // ensuite, l'exercice restait fige derriere un bandeau perime alors qu'il etait deja pret et
                // utilisable (constate en pratique : capture d'ecran montrant l'exercice charge sous le bandeau).
                progress?.Dispose();
                main.HideGenerationWaiting();
                main.ShowNotice("", null, false);
                RememberConversation();
                OnReady(url);
                main.SetAllowedHost(new Uri(url).Host);
                await NavigateAndWaitLoadedAsync(url);
                if (!done.Task.IsCompleted && !attempt.IsCancellationRequested) onGenerated?.Invoke();
            }
            finally
            {
                if (ReferenceEquals(activeBuild, attempt)) activeBuild = null;
            }
        }

        async Task AwaitPendingBuildAsync(Func<Task<string?>> pending)
        {
            if (done.Task.IsCompleted || waitingPageUrl is null) return;
            // Contrairement à EnterBuildPhaseAsync (bouton "Relancer" visible dès le départ), cette construction
            // démarrée AVANT le verrou (pré-construction silencieuse, voir SessionRunner.StartBackgroundPreWarm)
            // n'offrait ICI aucun recours si elle restait bloquée sans jamais lever d'exception ni s'annuler
            // (le seul filet, BackgroundBuildTimeout dans SessionRunner, est de 20 min) — constaté en pratique :
            // écran d'attente figé, aucun bouton, rien à faire d'autre qu'attendre. `abandoned` évite qu'un
            // résultat tardif de CETTE construction (si elle finit par aboutir après coup) n'écrase la
            // construction fraîche démarrée par le clic sur "Relancer".
            var abandoned = false;
            onRestart = () =>
            {
                abandoned = true;
                _ = EnterBuildPhaseAsync(BuildReason.Scheduled);
            };
            main.SetAllowedHost(new Uri(waitingPageUrl).Host);
            main.ShowNotice("Ta session se prépare en arrière-plan…", "Relancer", false);
            await NavigateAndWaitLoadedAsync(waitingPageUrl);
            if (done.Task.IsCompleted) return;

            string? url;
            try
            {
                url = await pending();
            }
            // Y COMPRIS OperationCanceledException (délai de 20 min dépassé, voir BackgroundBuildTimeout dans
            // SessionRunner) : documenté plus haut ("si elle échoue/est annulée, repli sur la construction
            // normale"), mais l'exclure ici laissait l'exception partir dans le vide (tâche jamais attendue) —
            // l'écran d'attente restait bloqué indéfiniment, sans le bouton "Relancer" de la construction normale.
            catch (Exception ex)
            {
                Log.Warn("Construction en arrière-plan en échec, repli sur la construction normale : " + ex.Message);
                url = null;
            }
            if (done.Task.IsCompleted || abandoned) return;
            if (url is null)
            {
                _ = EnterBuildPhaseAsync(BuildReason.Scheduled); // pas de construction prête : comportement normal
                return;
            }

            main.ShowNotice("", null, false);
            OnReady(url);
            main.SetAllowedHost(new Uri(url).Host);
            await NavigateAndWaitLoadedAsync(url);
            if (!done.Task.IsCompleted) onGenerated?.Invoke();
        }

        // Les minuteurs partent AVANT tout le reste : quoi qu'il arrive ensuite (WebView2 qui traîne, page qui
        // plante), l'heure de fin du créneau libère toujours le PC.
        tick.Tick += (_, _) =>
        {
            var now = DateTimeOffset.Now;
            main.SetCountdown(session.Remaining(now), session.EndsAt);
            if (session.Tick(now) != LockEnd.None)
            {
                // Finie ici (y compris hors ligne, une fois la grâce écoulée) : on garde la page de résultats ; sinon on ferme.
                if (session.Ended == LockEnd.Completed && finishedHere) ReleaseToResults();
                else End();
                return;
            }
            // Pause d'urgence : le compte à rebours de la petite fenêtre ; la fin du créneau (testée juste au-dessus) prime toujours.
            if (pause.Active)
            {
                pauseWindow?.Update(pause.Remaining(now));
                if (pause.Tick(now)) EndPause("Pause terminée.");
            }
            // Session finie côté élève mais réseau coupé/lent : on lui explique pourquoi le PC ne se libère pas tout de suite.
            if (!localNoticeShown && session.LocalCompletionAt is { } at && now - at >= LocalCompletionNoticeDelay)
            {
                localNoticeShown = true;
                main.ShowNotice("Session terminée — connexion perdue : ton résultat est enregistré et partira dès qu'elle revient. Le PC se libère dans quelques secondes.", null, false);
            }
        };
        // Maintien au premier plan : friction (voir README) — l'utilisateur peut encore utiliser Ctrl+Alt+Suppr.
        focus.Tick += (_, _) =>
        {
            main.ApplyBounds();
            // La 2e fenêtre AVANT les couvertures : tant qu'elle charge, la couverture de son écran reste devant (jamais d'écran vide).
            docs?.ApplyBounds();
            foreach (var c in covers) c.ApplyBounds();
            // Un clic sur l'énoncé (onglet de document, zoom) lui donne le focus : on le laisse, la réponse reprend la main au clic suivant.
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground != main.Handle && (docs is null || foreground != docs.Handle)) NativeMethods.ForceForeground(main.Handle);
        };
        tick.Start();
        focus.Start();

        main.ResultPosted += completed =>
        {
            if (session.Ended != LockEnd.None) return;
            var end = session.OnResultPosted(completed, DateTimeOffset.Now);
            if (end == LockEnd.Completed)
            {
                // Avant : la fenêtre se fermait au tick suivant (250 ms) et Claude s'ouvrait — la page de résultats n'était
                // jamais vue. Désormais le PC est libéré mais la page reste, avec « Retour à Claude ».
                finishedHere = true;
                ReleaseToResults();
            }
            else if (session.FinishedTooEarly)
            {
                // Tout est fait mais il reste plus de 30 min : pas de libération anticipée, on enchaîne (libération à EndsAt - 30 min).
                finishedHere = true;
                var releaseAt = session.EndsAt - LockSession.EarlyReleaseWindow;
                onRestart = () => _ = EnterBuildPhaseAsync(BuildReason.EarlyStopRestart);
                main.ShowNotice($"Série terminée ! Il reste du temps : le PC se libère à {releaseAt.ToLocalTime():HH:mm} (30 min avant la fin). Lance une nouvelle série pour continuer.", "Nouvelle série", offerFinish: false);
            }
            else
            {
                onRestart = () => _ = EnterBuildPhaseAsync(BuildReason.EarlyStopRestart);
                main.ShowNotice($"Série arrêtée avant la fin : le PC reste verrouillé jusqu'à {session.EndsAt.ToLocalTime():HH:mm}.", "Nouvelle série", offerFinish: false);
            }
        };
        if (requestPause is not null)
        {
            main.EnablePause(LockPause.ButtonLabel(EmergencyExits.DefaultMinutes, null));
            main.PauseRequested += OnPauseRequested;
            if (pausesRemaining is not null) _ = LoadPausesLeftAsync();
        }
        main.RestartRequested += () => onRestart();
        main.FinishRequested += () => onFinish();
        main.BackToClaudeRequested += () => onBack();
        main.LocalResult += completed =>
        {
            if (completed != false) finishedHere = true;
        };
        // Logo et bandeau vivants : la fenêtre principale réagit d'elle-même (LockWindow.OnAnswer...), on relaie aux
        // écrans secondaires et on retient l'état pour un écran branché en cours de route.
        main.AnswerReceived += (correct, streak) =>
        {
            if (correct) answersCorrect++;
            else answersWrong++;
            answerStreak = streak;
            foreach (var c in covers) c.OnAnswer(correct, streak);
        };
        main.TransitionReceived += () =>
        {
            foreach (var c in covers) c.OnTransition();
        };
        main.StageReceived += (subject, spec, announce) =>
        {
            if (string.IsNullOrWhiteSpace(subject)) return;
            stageSubject = subject;
            stageSpec = spec;
            foreach (var c in covers) c.OnStage(subject, spec, announce);
        };
        main.SessionEndReceived += () =>
        {
            foreach (var c in covers) c.OnSessionEnd();
            workspace.Reset();
            if (docs is not null) ApplyDualPlan();
        };
        // La page dit si elle est une tâche complexe (documents + réponse) : seulement alors, et seulement avec un second écran,
        // l'énoncé passe sur l'autre écran. Un changement de page qui n'est plus un exercice ferme la fenêtre des documents.
        // L'annonce n'est retenue que si elle vient du document affiché, et « problem » tient pour tout le document (WorkspaceTracker).
        main.WorkspaceReceived += (kind, source) =>
        {
            var verdict = workspace.Announce(source, kind);
            Log.Info($"Page : « {(kind == WorkspaceKind.Problem ? "problem" : "single")} » annoncé par {source ?? "?"} — {verdict switch
            {
                WorkspaceVerdict.Accepted => "retenu",
                WorkspaceVerdict.Unchanged => "déjà su",
                WorkspaceVerdict.OtherDocument => $"ignoré (autre document que {workspace.Document ?? "?"})",
                _ => "ignoré (le document a déjà dit « problem »)"
            }}.");
            if (verdict == WorkspaceVerdict.Accepted) ApplyDualPlan();
        };
        main.DualSyncReceived += json => docs?.SendSync(json);
        // « Tout regrouper ici » et « Séparer sur 2 écrans » envoient le même message : l'intention se lit dans ce que la page montre.
        main.DualMergeRequested += () =>
        {
            dualMerged = SideWindowPlanner.MergedAfterClick(main.DualRole);
            Log.Info($"Double écran : {(dualMerged ? "« Tout regrouper »" : "« Séparer sur 2 écrans »")} cliqué sur l'écran principal.");
            ApplyDualPlan();
        };
        main.OfflineReadyChanged += ready => session.OfflineReady = ready;
        main.LocalResult += completed => session.OnLocalResult(completed, DateTimeOffset.Now);
        main.PendingResultsChanged += pending =>
        {
            if (pending > 0) Log.Info($"{pending} résultat(s) de la page en attente d'envoi.");
        };
        // Chaque nouveau document redit s'il est une tâche complexe : d'ici là, page ordinaire (avant, un problème laissait
        // la fenêtre des documents ouverte sur les étapes suivantes, qui ne sont pas des problèmes). Synchrone : jamais après l'annonce.
        main.DocumentStarted += url => workspace.NewDocument(url);
        main.SameDocumentNavigated += url => workspace.SameDocument(url);
        main.PageLoaded += () =>
        {
            session.OnPageReachable();
            // Toute page chargée refait le plan : exercice -> 2e fenêtre (outils ou documents) ; attente, assistant -> couverture.
            ApplyDualPlan();
            if (unreachableNotice)
            {
                unreachableNotice = false;
                main.ShowNotice("", null, false);
            }
        };
        main.LoadFailed += () =>
        {
            if (TryFallbackToReserve()) return;
            // Un exercice est DÉJÀ affiché : une coupure en pleine session ne libère plus le PC ni ne fait perdre la
            // session (comme elle le faisait le 28/09 : « Page inaccessible : le PC est libéré » 8 s après la coupure). Le
            // parcours est en général déjà en mémoire (voir LockSession.OfflineReady) ; sinon, un délai de grâce avant de
            // renoncer. Avant qu'un exercice ait été affiché (construction Claude, réserve), on libère comme avant :
            // il n'y a alors aucune session à protéger.
            if (exerciseShown && !session.ShouldAbortOnUnreachable(DateTimeOffset.Now))
            {
                Log.Warn(session.OfflineReady
                    ? "Connexion perdue (parcours déjà en mémoire) : nouvel essai, le PC reste verrouillé."
                    : "Connexion perdue : nouvel essai avant de libérer le PC.");
                unreachableNotice = true;
                main.ShowNotice("Connexion perdue — nouvelle tentative…", null, false);
                var retry = new DispatcherTimer { Interval = UnreachableRetryDelay };
                retry.Tick += (_, _) =>
                {
                    retry.Stop();
                    if (!done.Task.IsCompleted) main.Retry();
                };
                retry.Start();
                return;
            }
            Log.Warn("Page inaccessible : le PC est libéré.");
            session.Abort();
            End();
        };
        if (devEscape)
            main.EnableDevEscape(() =>
            {
                Log.Warn("Échappatoire de développement utilisée.");
                session.Abort();
                End();
            });

        // WebView2 ne s'initialise que dans une fenêtre déjà affichée.
        var primary = Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        mainScreenDeviceName = primary.DeviceName;
        foreach (var screen in Forms.Screen.AllScreens.Where(s => s.DeviceName != primary.DeviceName))
            covers.Add(new CoverWindow(screen));
        main.Show();
        main.PlaceOn(primary);
        foreach (var c in covers)
        {
            c.Show();
            c.ApplyBounds();
        }
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        main.Activate();
        NativeMethods.ForceForeground(main.Handle);
        // Le départ de la session : une courte animation par-dessus le verrou (jamais de focus volé, un clic la ferme).
        SessionIntroWindow.Play(locked: true, "C'est parti !",
            string.IsNullOrWhiteSpace(subject) ? $"{Math.Max(1, (int)Math.Round((session.EndsAt - DateTimeOffset.Now).TotalMinutes))} min de révision" : $"{subject.Trim()} · {Math.Max(1, (int)Math.Round((session.EndsAt - DateTimeOffset.Now).TotalMinutes))} min");

        try
        {
            var init = main.InitializeAsync(initialHost);
            if (await Task.WhenAny(init, Task.Delay(InitTimeout)) != init) throw new TimeoutException($"WebView2 pas prêt après {InitTimeout.TotalSeconds:0} s.");
            await init; // relance l'exception éventuelle
        }
        catch (Exception ex)
        {
            Log.Error("Affichage de la page impossible : le PC est libéré", ex);
            session.Abort();
            End();
            throw; // jamais de verrou sans page à afficher
        }

        if (resumeExerciseUrl is not null)
        {
            OnReady(resumeExerciseUrl);
            main.Navigate(resumeExerciseUrl);
        }
        else if (pendingBuild is not null)
        {
            _ = AwaitPendingBuildAsync(pendingBuild);
        }
        else
        {
            _ = EnterBuildPhaseAsync(BuildReason.Scheduled);
        }
        if (afterLoad is not null) _ = afterLoad(main);

        return await done.Task;
    }
}
