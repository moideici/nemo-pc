using NemoPc.Core.Ai;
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

    /// <summary>L'exercice dont la fin a été annoncée sur CE PC pendant le dernier verrou (envoyé avec « créneau fait », que le serveur vérifie).</summary>
    public string? CompletedExerciseId { get; private set; }

    /// <summary>Attente avant de recharger une page injoignable (voir <see cref="LockSession.ShouldAbortOnUnreachable"/>).</summary>
    private static readonly TimeSpan UnreachableRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Intervalle des demandes de confirmation au serveur tant que la fin n'est pas confirmée (hors ligne : indéfiniment).</summary>
    private static readonly TimeSpan ConfirmRetryDelay = TimeSpan.FromSeconds(15);
    /// <summary>Réponses « en cours » / « aucun résultat » tolérées (dernier résultat encore en route) avant d'abandonner.</summary>
    private const int ConfirmMaxPending = 12;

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
        string? exerciseSignInToken = null,
        Action<LockWindow, string>? onExerciseLink = null,
        Action? onHomeRequested = null,
        Func<DateTimeOffset, Task<EmergencyOutcome>>? requestPause = null,
        Func<Task<int>>? pausesRemaining = null,
        Func<string, Task<SessionStatus?>>? checkStatus = null,
        LockClock? clock = null,
        Func<Action<string>, IDisposable>? watchPendingPreview = null,
        Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>>? waitForSlotAsync = null,
        Func<bool>? lockAuthorized = null, Action? onReleased = null, Action? cancelPendingBuild = null)
    {
        // Horloge du verrou : monotone (changer l'heure de Windows ne le raccourcit pas), ancrée sur l'heure du serveur si elle est connue.
        clock ??= new LockClock(DateTimeOffset.Now);
        DateTimeOffset Now() => clock.Now;
        CompletedExerciseId = null;
        if (IsLocked) throw new InvalidOperationException("Un verrou est déjà actif.");
        IsLocked = true;
        ClaudeConversationUrl = null;
        ResultsShown = false;
        Log.Info($"Verrou démarré pour la session {session.Session.Id}, jusqu'à {session.EndsAt.ToLocalTime():HH:mm:ss}.");

        var main = new LockWindow(locked: true, "Séance de révision") { ExerciseServerUrl = exerciseServerUrl, ExerciseSignInToken = exerciseSignInToken };
        main.SetLockEnd(session.EndsAt); // le lecteur de séance affiche le temps restant réel (PageLockContract)
        main.HomeRequested += () => onHomeRequested?.Invoke();
        if (onExerciseLink is not null) main.ExerciseOpenRequested += url => onExerciseLink(main, url);
        var initialHost = resumeExerciseUrl is not null ? new Uri(resumeExerciseUrl).Host
            : pendingBuild is not null && waitingPageUrl is not null ? new Uri(waitingPageUrl).Host
            : main.Assistant.Host;
        var covers = new List<CoverWindow>();
        var done = new TaskCompletionSource<LockEnd>();
        var buildPhaseCts = new CancellationTokenSource();
        CancellationTokenSource? activeBuild = null;
        var exerciseShown = false;
        var triedReserve = false;
        string? reserveId = null; // réserve ouverte par CE verrou : sa fin compte (voir Counts)

        var unreachableNotice = false;
        var unreachableTries = 0;
        string? pageExitLabel = null, shownExitLabel = null;
        var pageExitAt = DateTimeOffset.MinValue;
        var confirming = false;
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
            reserveId = SessionStatusPolicy.ExerciseIdOf(reserveExerciseUrl);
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
        // Double écran (voir DualCoordinator, commun avec les fenêtres hors verrou) : l'énoncé et les documents (tâche complexe), ou le
        // suivi et les outils (exercice ordinaire), sur l'autre écran ; les écrans restants sont couverts.
        DualCoordinator dual = null!; // RefreshCovers (ci-dessous) lit la 2e fenêtre : déclaré avant d'être créé
        dual = new DualCoordinator(main, exerciseServerUrl, new DualHost
        {
            Ended = () => done.Task.IsCompleted,
            Suspended = () => pause.Active,
            MainScreen = () => mainScreenDeviceName,
            Locked = true,
            CoverOn = device => covers.FirstOrDefault(c => c.DeviceName == device),
            ReleaseCover = cover =>
            {
                if (!covers.Remove(cover)) return;
                cover.AllowClose = true;
                cover.Close();
            },
            RefreshCovers = RefreshCovers
        });
        void ApplyDualPlan() => dual.Apply();
        // Boutons « Retour à Claude » (page) et principal du bandeau : réassignés quand la page de résultats prend le relais.
        Action onBack = () =>
        {
            // Séance finie (confirmée ou en attente du serveur) : la même phrase que la page ; sinon série arrêtée, le verrou continue, on le DIT.
            if (session.WaitingRelease || session.AwaitingConfirmation)
            {
                main.ShowNotice(session.ExitLabel(Now()), null, false);
                return;
            }
            // Fin refusée par le serveur : on redit le refus (avant : « confirmation en attente… », faux, ou « Série pas finie »).
            if (session.Refused)
            {
                main.ShowNotice(ReleaseRule.RefusedLabel(session.EndsAt), "Nouvelle série", offerFinish: false);
                return;
            }
            Log.Info("« Retour à Claude » pendant le verrou : la session n'est pas finie, le verrou continue.");
            main.ShowNotice($"Série pas finie : le PC reste verrouillé jusqu'à {session.EndsAt.ToLocalTime():HH:mm}. Trop dur ? Tu peux recommencer plus facile.", "Recommencer plus facile", offerFinish: false);
        };
        Action onFinish = End;

        void End()
        {
            if (done.Task.IsCompleted) return;
            onReleased?.Invoke();
            buildPhaseCts.Cancel();
            hogs.Dispose();
            tick.Stop();
            focus.Stop();
            armTimer.Stop();
            noteTimer.Stop();
            ClosePauseWindow();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            main.AllowClose = true;
            foreach (var c in covers) c.AllowClose = true;
            dual.Close();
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
            onReleased?.Invoke();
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
            foreach (var c in covers)
            {
                c.AllowClose = true;
                c.Close();
            }
            covers.Clear();
            dual.Close();
            main.SetDual("all", false);
            main.EnterResultsMode(session.Ended switch
            {
                _ when session.FinishedElsewhere => "Séance finie sur un autre appareil : le PC est libéré, ta page reste ouverte.",
                LockEnd.AuthorityLost => "Le verrou est levé : tu peux continuer ta séance librement.",
                LockEnd.SlotEnded => $"Créneau terminé : tu peux sortir. « Retour à {main.Assistant.Label} » quand tu veux.",
                _ => $"Séance terminée — bravo ! Lis ton bilan, puis « Retour à {main.Assistant.Label} » pour le débrief."
            });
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
            Log.Info($"Verrou terminé : {session.Ended} — page laissée ouverte, PC libéré.");
            done.TrySetResult(session.Ended == LockEnd.None ? LockEnd.Completed : session.Ended);
        }

        // Ecran branché/débranché EN PLEIN VERROU (portable posé sur un dock, projecteur relié...) : sans ça, les
        // écrans de couverture étaient fixés une fois pour toutes au démarrage — un écran fraîchement branché
        // restait utilisable pendant tout le reste de la session.
        void RefreshCovers()
        {
            if (done.Task.IsCompleted || pause.Active) return; // en pause aucune fenêtre ne reparaît : EndPause refait le point
            // L'écran de la 2e fenêtre n'est libéré de sa couverture qu'une fois sa page vraiment chargée (jamais d'écran libre un instant).
            var keep = ScreenLayout.CoverNames(ScreensInfo(), mainScreenDeviceName, dual.Side?.DeviceName, dual.Side is { Ready: true });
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
        List<ScreenInfo> ScreensInfo() => Forms.Screen.AllScreens
            .Select(s => new ScreenInfo(s.DeviceName, new NemoPc.Core.Ai.PixelRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height), s.Primary)).ToList();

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
            dual.ApplyBounds();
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
            dual.Hide();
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
            dual.Show();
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
                var now = Now();
                var refusal = pause.Check(session, now);
                if (refusal != PauseRefusal.None)
                {
                    NotePause(LockPause.RefusalText(refusal));
                    return;
                }
                if (!pauseArmed)
                {
                    pauseArmed = true;
                    main.SetPauseLabel(LockPause.ConfirmLabel);
                    armTimer.Stop();
                    armTimer.Start();
                    return;
                }
                armTimer.Stop();
                pauseArmed = false;
                if (!pause.TryBeginRequest(session, now)) return;
                main.SetPauseLabel(LockPause.RequestingLabel, enabled: false);
                EmergencyOutcome outcome;
                try { outcome = await requestPause(now); }
                finally { pause.EndRequest(); }
                if (done.Task.IsCompleted) return;
                if (outcome.Remaining is { } left) pausesLeft = left;
                if (!outcome.Allowed)
                {
                    Log.Info("Pause refusée : " + outcome.Kind);
                    NotePause(LockPause.DeniedLabel(outcome.Kind == EmergencyKind.Denied));
                    return;
                }
                if (session.Ended != LockEnd.None) return;
                BeginPause(Now(), outcome.Minutes, outcome.Kind == EmergencyKind.GrantedLocal);
            }
            catch (Exception ex)
            {
                Log.Warn("Pause impossible : " + ex.Message);
                if (!done.Task.IsCompleted) NotePause(LockPause.FailedLabel);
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

        async Task EnterBuildPhaseAsync(BuildReason reason, bool forceSite = false, string? prefer = null, AssistantSite? site = null)
        {
            if (done.Task.IsCompleted) return;
            activeBuild?.Cancel();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(buildPhaseCts.Token);
            activeBuild = attempt;
            try
            {
                onRestart = () => _ = EnterBuildPhaseAsync(reason); // "ça n'avance pas, relancer" pendant CETTE construction
                var since = DateTimeOffset.Now;
                // Première construction d'un vrai créneau : rattachée à ce créneau (le serveur ne prend que SON lien, pas la dernière
                // publication venue d'ailleurs). Pas pour « Recommencer »/« Nouvelle série » : le créneau a déjà un lien, il faut une nouvelle séance.
                var slotBound = reason == BuildReason.Scheduled && waitForSlotAsync is not null;
                var waitForBuilt = slotBound ? waitForSlotAsync! : waitForBuiltExerciseAsync;
                var prompt = ClaudeBuildPrompt.BuildPromptText(reason, session.Session.Minutes, session.EndsAt, subject, slot: slotBound ? session.Session.Id : null);
                string? url = null;

                // Fournisseur natif choisi et prêt : le modèle construit la session sans le site de l'assistant (aucune page claude.ai à l'écran).
                // S'il échoue, on retombe tout de suite sur le site : le PC ne reste jamais devant un écran d'attente pour rien.
                using var native = forceSite ? null : NativeBuildRun.TryStart(prompt, background: false, slot: slotBound ? session.Session.Id : null, title: $"Séance de {session.Session.StartsAt.ToLocalTime():HH:mm}", prefer: prefer);

                // « Changer de fournisseur » : arrête proprement la construction (rien de publié à moitié, pas de doublon), puis relance la même séance (même créneau) avec l'autre.
                var switching = false;
                Action<string> onSwitch = id =>
                {
                    if (switching || AiProviders.Find(id) is not { } target) return;
                    switching = true;
                    _ = SwitchAsync(target);
                };
                async Task SwitchAsync(ProviderInfo target)
                {
                    if (native is not null && await ProviderSwitch.StopAsync(native, () => NativeBuildRun.ProbeAsync(waitForBuilt, since)) is { Kind: SwitchKind.AlreadyPublished })
                    {
                        switching = false; // la séance existe : le suivi en cours l'ouvre, rien à relancer
                        return;
                    }
                    if (done.Task.IsCompleted) return;
                    // Sous verrou seul Claude (site) peut s'ouvrir : la liste ne propose pas ChatGPT (site) dans ce cas.
                    _ = EnterBuildPhaseAsync(reason, forceSite: !target.IsNative, prefer: target.IsNative ? target.Id : null, site: target.Id == AiProviders.ChatGptWeb ? AssistantSite.ChatGpt : AssistantSite.Claude);
                }
                main.ProviderSwitchRequested += onSwitch;
                using var switchHook = new Unsubscribe(() => main.ProviderSwitchRequested -= onSwitch);
                if (native is null) main.SetGenerationSource(() => (main.Assistant.Id == AssistantSite.ChatGpt.Id ? AiProviders.ChatGptWeb : AiProviders.ClaudeWeb, main.Assistant.Label));
                if (native is not null)
                {
                    var ticket = main.ShowGenerationWaiting();
                    main.SetGenerationSource(() => (native.ProviderId, native.ShortLabel));
                    // Le texte que le modèle écrit s'affiche en direct derrière l'écran d'attente (avant, rien n'était branché sous verrou).
                    native.PreviewChanged += text => main.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => main.PreviewGeneration(ticket, text));
                    using var nativeProgress = new BuildProgressNotice((text, retry) => main.ShowNotice(text, retry, false), label: native.ProviderLabel);
                    using var linked = native.LinkTo(attempt.Token);
                    try
                    {
                        url = await main.WaitForExerciseAsync(exerciseServerUrl, since, nativeProgress.ReportStatus, native.OrPublished(waitForBuilt), linked.Token);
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
                    main.HideGenerationWaiting(); // l'aperçu d'une pré-construction native échouée ne doit pas recouvrir le site
                    // Repli par le site : toujours Claude (le connecteur Nemo y marche, y compris en offre gratuite ; sur ChatGPT gratuit il est indisponible).
                    var siteChoice = forceSite ? site ?? AssistantSite.Claude : AssistantSite.Claude;
                    if ((native is not null || forceSite) && main.Assistant.Id != siteChoice.Id) main.UseAssistant(siteChoice);
                    main.SetGenerationSource(() => (main.Assistant.Id == AssistantSite.ChatGpt.Id ? AiProviders.ChatGptWeb : AiProviders.ClaudeWeb, main.Assistant.Label));
                    main.SetAllowedHost(main.Assistant.Host);
                    main.ShowNotice($"{(native?.Failure is { } nativeFailure ? $"{native.ProviderLabel} : {nativeFailure.Brief}. " : "")}Ouverture de {main.Assistant.Label} pour préparer ta séance…", null, false);
                    since = DateTimeOffset.Now;
                    await NavigateAndWaitLoadedAsync(main.Assistant.NewChatUrl);
                    if (done.Task.IsCompleted || attempt.IsCancellationRequested) return;

                    var pick = ModelSettings.PickFor(main.Assistant, background: false);
                    _ = main.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(main.Assistant.Adapt(prompt), pick));
                    ModelSettings.ReportLater(main, pick, "session verrouillée");

                    progress = new BuildProgressNotice((text, retry) => main.ShowNotice(text, retry, false), main.Assistant);
                    try
                    {
                        url = await main.WaitForExerciseAsync(exerciseServerUrl, since, progress.ReportStatus, waitForBuilt, attempt.Token);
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
                cancelPendingBuild?.Invoke(); // sinon les deux constructions tournaient et la première était jetée
                _ = EnterBuildPhaseAsync(BuildReason.Scheduled);
            };
            main.SetAllowedHost(new Uri(waitingPageUrl).Host);
            main.ShowNotice("Ta séance se prépare en arrière-plan…", BuildProgressNotice.RetryLabel, false);
            await NavigateAndWaitLoadedAsync(waitingPageUrl);
            if (done.Task.IsCompleted) return;

            // Pré-construction native en cours : dès que le modèle écrit, l'écran d'attente avec le texte en direct remplace la page d'attente.
            Action<string> switchProvider = id =>
            {
                if (done.Task.IsCompleted || abandoned || AiProviders.Find(id) is not { } target) return;
                abandoned = true;
                cancelPendingBuild?.Invoke(); // la pré-construction s'arrête (son annulation passe par le même chemin propre) avant la relance
                _ = EnterBuildPhaseAsync(BuildReason.Scheduled, forceSite: !target.IsNative, prefer: target.IsNative ? target.Id : null, site: target.Id == AiProviders.ChatGptWeb ? AssistantSite.ChatGpt : AssistantSite.Claude);
            };
            main.ProviderSwitchRequested += switchProvider;
            // Les lignes du journal arrivent par BeginInvoke, parfois après la publication : la fenêtre les refuse dès la réussite (ticket fermé).
            var ticket = main.ExpectGeneration();
            using var previewWatch = watchPendingPreview?.Invoke(text => main.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (!done.Task.IsCompleted && !abandoned) main.PreviewGeneration(ticket, text);
            }));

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
            main.ProviderSwitchRequested -= switchProvider;
            if (done.Task.IsCompleted || abandoned) return;
            if (url is null)
            {
                _ = EnterBuildPhaseAsync(BuildReason.Scheduled); // pas de construction prête : comportement normal
                return;
            }

            main.HideGenerationWaiting();
            main.ShowNotice("", null, false);
            OnReady(url);
            main.SetAllowedHost(new Uri(url).Host);
            await NavigateAndWaitLoadedAsync(url);
        }

        // Les minuteurs partent AVANT tout le reste : quoi qu'il arrive ensuite (WebView2 qui traîne, page qui
        // plante), l'heure de fin du créneau libère toujours le PC.
        tick.Tick += (_, _) =>
        {
            var now = Now();
            if (lockAuthorized is not null && !lockAuthorized())
            {
                session.ReleaseAuthority();
                if (exerciseShown) ReleaseToResults();
                else End();
                return;
            }
            main.SetCountdown(session.Remaining(now), session.EndsAt);
            if (session.Tick(now) != LockEnd.None)
            {
                // Une page de séance est affichée (finie ici, finie sur un autre appareil, ou créneau terminé en pleine question) : on la LAISSE
                // à l'écran, PC libéré (avant, la fin sur un autre appareil fermait la page en cours). Pas de page : on ferme.
                if (EndOfSessionPolicy.KeepPage(exerciseShown)) ReleaseToResults();
                else End();
                return;
            }
            // Pause d'urgence : le compte à rebours de la petite fenêtre ; la fin du créneau (testée juste au-dessus) prime toujours.
            if (pause.Active)
            {
                pauseWindow?.Update(pause.Remaining(now));
                if (pause.Tick(now)) EndPause("Pause terminée.");
            }
            // Séance finie : UNE phrase, celle de la page si elle vient de la donner (événement « exit »), sinon la même règle ici.
            if (session.WaitingRelease || session.AwaitingConfirmation)
            {
                var label = pageExitLabel is { } text && now - pageExitAt < TimeSpan.FromSeconds(3) && text.StartsWith("Fini", StringComparison.Ordinal) ? text : session.ExitLabel(now);
                if (label != shownExitLabel)
                {
                    shownExitLabel = label;
                    main.ShowNotice(label, null, false);
                }
            }
        };
        // Maintien au premier plan : friction (voir README) — l'utilisateur peut encore utiliser Ctrl+Alt+Suppr.
        focus.Tick += (_, _) =>
        {
            main.ApplyBounds();
            // La 2e fenêtre AVANT les couvertures : tant qu'elle charge, la couverture de son écran reste devant (jamais d'écran vide).
            dual.ApplyBounds();
            foreach (var c in covers) c.ApplyBounds();
            // Un clic sur l'énoncé (onglet de document, zoom) ou Alt+K (calculatrice du 2e écran) lui donne le focus : on le laisse,
            // la réponse reprend la main au clic suivant.
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground != main.Handle && !dual.Owns(foreground)) NativeMethods.ForceForeground(main.Handle);
        };
        tick.Start();
        focus.Start();

        // Fin annoncée par la page (résultat posté OU enregistré localement) : jamais une libération, une VÉRIFICATION du serveur.
        // Un résultat d'un AUTRE exercice (file d'envoi rejouée) est ignoré (critique tour 2, C1) ; completed:false = arrêt volontaire.
        void OnPageResult(PageResult result)
        {
            if (session.Ended != LockEnd.None) return;
            var shown = SessionStatusPolicy.ExerciseIdOf(main.CurrentUrl);
            if (shown is null || (result.ExerciseId is { } id && id != shown))
            {
                Log.Warn($"Fin annoncée pour l'exercice {result.ExerciseId ?? "?"}, alors que {shown ?? "aucun exercice"} est affiché : ignorée.");
                return;
            }
            if (!session.OnPageFinished(result.Completed, Now()))
            {
                if (result.Completed == false)
                {
                    onRestart = () => _ = EnterBuildPhaseAsync(BuildReason.EarlyStopRestart);
                    main.ShowNotice($"Série arrêtée avant la fin : le PC reste verrouillé jusqu'à {session.EndsAt.ToLocalTime():HH:mm}. Trop dur ? Recommence plus facile, sur les mêmes notions.", "Recommencer plus facile", offerFinish: false);
                }
                return;
            }
            CompletedExerciseId = shown;
            onRestart = () => _ = EnterBuildPhaseAsync(BuildReason.EarlyStopRestart);
            main.SetLockEnd(session.EndsAt); // nouvelle fin annoncée : la page oublie un refus précédent, la vérification repart
            _ = ConfirmWithServerAsync(shown);
        }
        // L'exercice REPRIS après un redémarrage de l'app est celui de CE créneau, même s'il a été publié avant le nouveau « début » du verrou (StartedAt repart à
        // l'heure du redémarrage) : il compte donc sans la condition de date de publication de SessionStatusPolicy.Releases.
        var resumedId = SessionStatusPolicy.ExerciseIdOf(resumeExerciseUrl);
        bool Counts(SessionStatus? status, string exerciseId) =>
            SessionStatusPolicy.Releases(status, exerciseId, session.Session.Id, session.StartedAt)
            || (resumedId is not null && exerciseId == resumedId && status is { Confirmed: true, SinceCompletedMs: not null } && status.ExerciseId == exerciseId)
            || SessionStatusPolicy.ReleasesReserve(status, exerciseId, reserveId, session.StartedAt, Now());
        // Demande au serveur si la séance affichée est VRAIMENT finie (GET /api/session/:id/status) : seule une fin confirmée, de la séance
        // de ce verrou, avance la sortie (règle ReleaseRule). Réseau coupé : on redemande indéfiniment, le verrou tient.
        async Task ConfirmWithServerAsync(string exerciseId)
        {
            if (confirming || checkStatus is null) return;
            confirming = true;
            try
            {
                var pending = 0;
                while (!done.Task.IsCompleted && session.Ended == LockEnd.None && session.FinishedAt is null)
                {
                    var status = await checkStatus(exerciseId);
                    if (done.Task.IsCompleted || session.Ended != LockEnd.None) return;
                    if (Counts(status, exerciseId))
                    {
                        session.OnServerConfirmed(SessionStatusPolicy.FinishedAt(Now(), status!.SinceCompletedMs), Now());
                        Log.Info($"Fin de la séance {exerciseId} confirmée par le serveur : sortie à {session.ReleaseAt.ToLocalTime():HH:mm:ss}.");
                        main.SetLockEnd(session.EndsAt, session.ReleaseAt); // la page affiche la même heure de sortie
                        return;
                    }
                    if (status is not null && (SessionStatusPolicy.Definitive(status) || status.Confirmed == true || ++pending > ConfirmMaxPending))
                    {
                        Log.Warn($"Séance {exerciseId} non confirmée par le serveur ({status.Reason ?? "pas la séance de ce verrou"}) : le PC reste verrouillé jusqu'à l'heure de fin.");
                        session.OnServerRefused(); // plus d'« en attente » : ni dans la barre, ni par « Retour », ni comme séance faite à la fin
                        shownExitLabel = null;
                        main.ShowNotice(ReleaseRule.RefusedLabel(session.EndsAt), "Nouvelle série", offerFinish: false);
                        main.SetLockEnd(session.EndsAt, null, new PageLockContract.Refusal(status.Reason)); // la page dit le même refus (refused:{reason})
                        return;
                    }
                    await Task.Delay(ConfirmRetryDelay);
                }
            }
            finally { confirming = false; }
        }
        main.ResultPosted += OnPageResult;
        main.LocalResult += OnPageResult;
        // Filet (18/11/2026) : si l'app redémarre en plein créneau, elle reprend l'exercice DÉJÀ fini ; sa page est restaurée « terminée » et n'envoie plus aucun
        // événement de fin — le PC ne demandait donc jamais au serveur, « Retour à ChatGPT » répondait « la séance n'est pas finie » et l'élève tournait en rond.
        // Tant que la fin n'est pas confirmée, on redemande donc le statut de l'exercice affiché toutes les 20 s (même vérification que ConfirmWithServerAsync).
        async Task PollShownExerciseAsync()
        {
            while (!done.Task.IsCompleted && session.Ended == LockEnd.None && session.FinishedAt is null)
            {
                await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(20)));
                if (done.Task.IsCompleted || session.Ended != LockEnd.None || session.FinishedAt is not null) return;
                if (confirming || checkStatus is null) continue;
                var shown = SessionStatusPolicy.ExerciseIdOf(main.CurrentUrl);
                if (shown is null) continue;
                try
                {
                    var status = await checkStatus(shown);
                    if (done.Task.IsCompleted || session.Ended != LockEnd.None || session.FinishedAt is not null) return;
                    if (!Counts(status, shown)) continue;
                    CompletedExerciseId = shown;
                    session.OnServerConfirmed(SessionStatusPolicy.FinishedAt(Now(), status!.SinceCompletedMs), Now());
                    Log.Info($"Fin de la séance {shown} confirmée par le serveur (vérification périodique) : sortie à {session.ReleaseAt.ToLocalTime():HH:mm:ss}.");
                    main.SetLockEnd(session.EndsAt, session.ReleaseAt);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn("Vérification périodique de la fin impossible : " + ex.Message);
                }
            }
        }
        _ = PollShownExerciseAsync();
        // Séance rouverte alors qu'elle était DÉJÀ finie (faite avant l'heure) : sa page n'envoie plus d'événement. Validée, on libère tout de
        // suite ; pas validée, l'élève a quelque chose à faire (une nouvelle série) au lieu d'un bilan sous verrou.
        async Task CheckResumedAsync()
        {
            if (resumedId is null || checkStatus is null) return;
            var status = await checkStatus(resumedId);
            if (done.Task.IsCompleted || session.Ended != LockEnd.None || session.FinishedAt is not null || confirming) return;
            if (Counts(status, resumedId))
            {
                CompletedExerciseId = resumedId;
                session.OnServerConfirmed(SessionStatusPolicy.FinishedAt(Now(), status!.SinceCompletedMs), Now());
                main.SetLockEnd(session.EndsAt, session.ReleaseAt);
            }
            else if (status is { Finished: true, Confirmed: not true })
            {
                onRestart = () => _ = EnterBuildPhaseAsync(BuildReason.EarlyStopRestart);
                main.ShowNotice("Cette séance est terminée mais pas validée : fais-en une autre.", "Nouvelle série", offerFinish: false);
            }
        }
        main.ExitLabelReceived += label => { pageExitLabel = label; pageExitAt = Now(); };
        if (requestPause is not null)
        {
            main.EnablePause(LockPause.ButtonLabel(EmergencyExits.DefaultMinutes, null));
            main.PauseRequested += OnPauseRequested;
            if (pausesRemaining is not null) _ = LoadPausesLeftAsync();
        }
        main.RestartRequested += () => onRestart();
        main.FinishRequested += () => onFinish();
        main.BackToClaudeRequested += () => onBack();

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
            dual.OnSessionEnd();
        };
        // La page dit si elle est une tâche complexe, relais entre les deux pages, « Tout regrouper » / « Séparer » : DualCoordinator.
        main.OfflineReadyChanged += ready => session.OfflineReady = ready;

        main.PendingResultsChanged += pending =>
        {
            if (pending > 0) Log.Info($"{pending} résultat(s) de la page en attente d'envoi.");
        };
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
            // Coupure réseau : le verrou TIENT toujours (rapport M12 : avant, couper le réseau avant le créneau libérait le PC en ~12 s),
            // exercice affiché ou non ; on réessaie (5 s, puis jusqu'à 30 s), la réserve hors ligne a déjà été tentée, la pause d'urgence
            // reste disponible et l'heure de fin libère de toute façon.
            if (!session.ShouldAbortOnUnreachable(Now()))
            {
                unreachableTries++;
                Log.Warn(session.OfflineReady
                    ? "Connexion perdue (parcours déjà en mémoire) : nouvel essai, le PC reste verrouillé."
                    : "Connexion perdue : nouvel essai, le PC reste verrouillé.");
                unreachableNotice = true;
                main.ShowNotice($"Pas de connexion : le verrou tient jusqu'à {session.EndsAt.ToLocalTime():HH:mm}. Nouvelle tentative…", null, false);
                var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Min(30, UnreachableRetryDelay.TotalSeconds * unreachableTries)) };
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
            string.IsNullOrWhiteSpace(subject) ? $"{Math.Max(1, (int)Math.Round((session.EndsAt - Now()).TotalMinutes))} min de révision" : $"{subject.Trim()} · {Math.Max(1, (int)Math.Round((session.EndsAt - Now()).TotalMinutes))} min");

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

        if (done.Task.IsCompleted) return await done.Task;
        if (resumeExerciseUrl is not null)
        {
            OnReady(resumeExerciseUrl);
            main.Navigate(resumeExerciseUrl);
            _ = CheckResumedAsync();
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
