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
    /// <param name="onExerciseReady">Appelé dès qu'un exercice devient l'exercice affiché (construit ou repris) —
    /// pour que l'appelant puisse le mémoriser (reprise après veille).</param>
    /// <param name="exerciseUrl">La séance jouable : le verrou ne démarre jamais sans elle, et rien n'est généré sous verrou.</param>
    /// <param name="reserveExerciseUrl">La réserve en cache : si la page ne charge jamais, ou pour « Autre série ».</param>
    /// <param name="requestPause">Demande une pause d'urgence (sortie d'urgence du profil, comme sur Android : 5 min, 2 par jour,
    /// compteur du serveur, repli local — voir <c>EmergencyExits</c>) ; null = pas de bouton de pause. Le créneau ne s'allonge JAMAIS.</param>
    /// <param name="pausesRemaining">Pauses restantes aujourd'hui (serveur, sinon compteur local), pour le libellé du bouton.</param>
    /// <param name="requestPause">Demande une pause d'urgence (sortie d'urgence du profil, comme sur Android : 5 min, 2 par jour,
    /// compteur du serveur, repli local — voir <c>EmergencyExits</c>) ; null = pas de bouton de pause. Le créneau ne s'allonge JAMAIS.</param>
    /// <param name="pausesRemaining">Pauses restantes aujourd'hui (serveur, sinon compteur local), pour le libellé du bouton.</param>
    /// <param name="devEscape">Esc x3 déverrouille : mode développement uniquement.</param>
    public async Task<LockEnd> RunAsync(
        LockSession session,
        string exerciseUrl,
        Action<string> onExerciseReady,
        bool devEscape = false,
        string? reserveExerciseUrl = null,
        Func<LockWindow, Task>? afterLoad = null,
        string? exerciseServerUrl = null,
        string? exerciseSignInToken = null,
        Action<LockWindow, string>? onExerciseLink = null,
        Action? onHomeRequested = null,
        Func<DateTimeOffset, Task<EmergencyOutcome>>? requestPause = null,
        Func<Task<int>>? pausesRemaining = null,
        Func<string, Task<SessionStatus?>>? checkStatus = null,
        LockClock? clock = null,
        Func<bool>? lockAuthorized = null, Action? onReleased = null, string? subject = null)
    {
        // Horloge du verrou : monotone (changer l'heure de Windows ne le raccourcit pas), ancrée sur l'heure du serveur si elle est connue.
        clock ??= new LockClock(DateTimeOffset.Now);
        DateTimeOffset Now() => clock.Now;
        CompletedExerciseId = null;
        if (IsLocked) throw new InvalidOperationException("Un verrou est déjà actif.");
        IsLocked = true;
        ResultsShown = false;
        Log.Info($"Verrou démarré pour la session {session.Session.Id}, jusqu'à {session.EndsAt.ToLocalTime():HH:mm:ss}.");

        var main = new LockWindow(locked: true, "Séance de révision") { ExerciseServerUrl = exerciseServerUrl, ExerciseSignInToken = exerciseSignInToken };
        main.SetLockEnd(session.EndsAt); // le lecteur de séance affiche le temps restant réel (PageLockContract)
        main.HomeRequested += () => onHomeRequested?.Invoke();
        if (onExerciseLink is not null) main.ExerciseOpenRequested += url => onExerciseLink(main, url);
        var initialHost = new Uri(exerciseUrl).Host;
        var covers = new List<CoverWindow>();
        var done = new TaskCompletionSource<LockEnd>();
        var exerciseShown = false;
        var triedReserve = false;
        var loadedOnce = false;
        // La réserve ouverte par CE verrou : sa fin ne compte que si elle a lieu pendant lui (voir Counts).
        string? reserveId = exerciseUrl == reserveExerciseUrl ? SessionStatusPolicy.ExerciseIdOf(reserveExerciseUrl) : null;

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

        // La réserve en cache : une seule fois par verrou.
        bool TryOpenReserve()
        {
            if (reserveExerciseUrl is null || triedReserve || reserveId is not null || done.Task.IsCompleted) return false;
            triedReserve = true;
            reserveId = SessionStatusPolicy.ExerciseIdOf(reserveExerciseUrl);
            session.OnAnotherExercise(); // ni le bandeau ni la page de la nouvelle série ne disent « non validée »
            main.SetLockEnd(session.EndsAt);
            OnReady(reserveExerciseUrl);
            main.SetAllowedHost(new Uri(reserveExerciseUrl).Host);
            _ = NavigateAndWaitLoadedAsync(reserveExerciseUrl);
            return true;
        }
        string AgainLabel() => reserveExerciseUrl is not null && !triedReserve && reserveId is null ? "Autre série" : "Recommencer";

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
                main.ShowNotice(ReleaseRule.RefusedLabel(session.EndsAt), AgainLabel(), offerFinish: false);
                return;
            }
            Log.Info("« Retour à Claude » pendant le verrou : la session n'est pas finie, le verrou continue.");
            main.ShowNotice($"Série pas finie : PC bloqué jusqu'à {session.EndsAt.ToLocalTime():HH:mm}.", AgainLabel(), offerFinish: false);
        };
        Action onFinish = End;

        void End()
        {
            if (done.Task.IsCompleted) return;
            onReleased?.Invoke();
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
            var claudeUrl = main.Assistant.NewChatUrl;
            var gone = false;
            void Back()
            {
                if (gone) return;
                gone = true;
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

        // « Recommencer » : la réserve si elle n'a pas servi, sinon la même séance rechargée. Aucune génération sous verrou.
        void Again()
        {
            if (done.Task.IsCompleted || TryOpenReserve()) return;
            _ = NavigateAndWaitLoadedAsync(main.CurrentUrl ?? exerciseUrl);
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
                    main.ShowNotice($"Série arrêtée : PC bloqué jusqu'à {session.EndsAt.ToLocalTime():HH:mm}.", AgainLabel(), offerFinish: false);
                }
                return;
            }
            CompletedExerciseId = shown;
            main.SetLockEnd(session.EndsAt); // nouvelle fin annoncée : la page oublie un refus précédent, la vérification repart
            _ = ConfirmWithServerAsync(shown);
        }
        // L'exercice REPRIS après un redémarrage de l'app est celui de CE créneau, même s'il a été publié avant le nouveau « début » du verrou (StartedAt repart à
        // l'heure du redémarrage) : il compte donc sans la condition de date de publication de SessionStatusPolicy.Releases.
        var resumedId = reserveId is null ? SessionStatusPolicy.ExerciseIdOf(exerciseUrl) : null;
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
                        main.ShowNotice(ReleaseRule.RefusedLabel(session.EndsAt), AgainLabel(), offerFinish: false);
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
                main.ShowNotice("Séance terminée mais pas validée.", AgainLabel(), offerFinish: false);
            }
        }
        main.ExitLabelReceived += label => { pageExitLabel = label; pageExitAt = Now(); };
        if (requestPause is not null)
        {
            main.EnablePause(LockPause.ButtonLabel(EmergencyExits.DefaultMinutes, null));
            main.PauseRequested += OnPauseRequested;
            if (pausesRemaining is not null) _ = LoadPausesLeftAsync();
        }
        main.RestartRequested += Again;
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
            loadedOnce = true;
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
            if (!loadedOnce && TryOpenReserve()) return;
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
        OnReady(exerciseUrl);
        main.Navigate(exerciseUrl);
        _ = CheckResumedAsync();
        if (afterLoad is not null) _ = afterLoad(main);

        return await done.Task;
    }
}
