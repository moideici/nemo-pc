using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using NemoPc.Core.Storage;
using NemoPc.Focus;
using NemoPc.Locking;

namespace NemoPc;

/// <summary>
/// Options de la ligne de commande. --tray : lancement au démarrage de Windows. Les options « test » servent à
/// vérifier le verrou sans attendre un vrai créneau. Elles n'existent QUE dans un build Debug (voir BuildFlags) : le
/// binaire Release installé chez l'élève les retire avant de lire les options (DevFlags.Filter).
///   --dev                    Esc x3 déverrouille
///   --test-lock N            verrouille N secondes sur --test-url, puis quitte
///   --test-url URL           page à afficher pendant le test
///   --test-free N            fenêtre de révision ORDINAIRE (hors verrou, comme « Réviser maintenant ») sur --test-url pendant N
///                            secondes, avec son double écran (bouton « 2 écrans »), puis quitte — sans serveur ni planning
///   --self-complete MS       après MS ms, poste un résultat « terminé » depuis la page (teste le déverrouillage)
///   --test-prewarm           construit une session EN ARRIERE-PLAN (comme StartBackgroundPreWarm, aucune
///                            fenêtre visible, aucun verrou) sans toucher au planning/état réel — vérifie que
///                            l'envoi automatique du message (voir ClaudeBuildPrompt) marche bien SANS
///                            personne devant l'écran ; l'exercice obtenu est ensuite mis en réserve hors
///                            ligne (voir --cache-reserve), jamais jeté
///   --preview NOM            aperçu d'une fenêtre à la charte (settings|resume|confirm|cover|lockbar|jacob), sans verrou ;
///                            avec --theme dark|light et --shot fichier.png (capture puis quitte) — voir UiPreview
///   --cache-reserve URL      pré-visite URL (service worker de nemo-https) et l'enregistre comme réserve
///                            hors ligne — rejouable seul, sans reconstruire une session via --test-prewarm
///   --test-limits SPEC       vérifie en vrai le suivi des limites de temps (fenêtre au premier plan, app
///                            ouverte, notification à 5 min, fermeture d'une app) SANS serveur ni fichier hosts :
///                            SPEC = « type:minutes:valeur » séparés par des virgules, ex.
///                            « app:1:notepad.exe,site:1:claude.ai » — voir RunTestLimitsAsync
/// « --apply-hosts » (interne, voir HostsBlocker) est intercepté encore plus tôt, dans Program.cs, avant
/// toute initialisation WPF — jamais vu ici.
/// </summary>
internal sealed record Options(bool Dev, bool Tray, int? TestLockSeconds, string? TestUrl, int? SelfCompleteMs, bool TestPrewarm, string? CacheReserveUrl, string? Preview = null, string? Shot = null, string? Theme = null, string? TestLimits = null, int? TestFreeSeconds = null, bool Watchdog = false)
{
    public static Options Parse(string[] rawArgs)
    {
        var args = Core.Startup.DevFlags.Filter(rawArgs, BuildFlags.DevToolsAllowed);
        string? Value(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        int? Int(string name) => int.TryParse(Value(name), out var n) ? n : null;
        // --watchdog (tâche « NemoPcGarde », voir Core.Startup.Watchdog) : se lance comme --tray, mais seulement pendant un créneau.
        var watchdog = args.Contains(Core.Startup.Watchdog.Argument);
        return new Options(args.Contains("--dev"), args.Contains("--tray") || watchdog, Int("--test-lock"), Value("--test-url"), Int("--self-complete"), args.Contains("--test-prewarm"), Value("--cache-reserve"), Value("--preview"), Value("--shot"), Value("--theme"), Value("--test-limits"), Int("--test-free"), watchdog);
    }
}

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;
    private TrayController? _tray;
    private SessionRunner? _runner;
    private FocusRunner? _focus;
    private HomeWindow? _home;
    private PhibyController? _phiby;
    private Jacob.JacobController? _jacob;
    private bool _ownsMutex;
    private string? _activationName;
    private EventWaitHandle? _activation;
    private RegisteredWaitHandle? _activationWait;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Exception non gérée", args.Exception);
            args.Handled = true; // un plantage pendant un créneau ne doit pas laisser l'app dans un état incohérent
        };

        // L'icône de la zone de notification et son menu sont en WinForms : une exception dans leurs callbacks ne passe
        // PAS par DispatcherUnhandledException mais par la boîte « Microsoft .NET Framework — Continuer / Quitter »,
        // sans trace dans le journal. On la journalise (avec la pile) et on continue, comme côté WPF.
        System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.CatchException);
        System.Windows.Forms.Application.ThreadException += (_, args) => Log.Error("Exception non gérée (WinForms / zone de notification)", args.Exception);

        var options = Options.Parse(e.Args);
        if (options.Theme is { } theme) Charte.IsDark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
        if (options.Preview is { } preview)
        {
            // Aperçu d'UI : pas de mutex d'instance unique (l'app installée peut tourner), aucun effet de bord.
            await UiPreview.RunAsync(preview, options.Shot);
            return;
        }
        var name = "NemoPc-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.DataDir)))[..16];
        _activationName = name + "-OpenHome";
        _singleInstance = new Mutex(true, name, out var first);
        _ownsMutex = first;
        if (!first)
        {
            if (!options.Tray && EventWaitHandle.TryOpenExisting(_activationName, out var signal))
            {
                using (signal) signal.Set();
            }
            if (!options.Watchdog) Log.Info("Déjà lancée : cette instance se ferme."); // la garde passe toutes les 2 min : pas de bruit au journal
            Shutdown();
            return;
        }
        if (options.Watchdog)
        {
            // L'app ne tournait pas : la garde ne la relance que pendant un créneau (ou un verrou interrompu), sinon « Quitter » reste respecté.
            var cached = new PlanCache(AppPaths.PlanCache).Load();
            if (!Core.Startup.Watchdog.ShouldRelaunch(cached?.Plan, new StateStore(AppPaths.State).LoadResumable(), DateTimeOffset.Now))
            {
                Shutdown();
                return;
            }
            Log.Warn("Garde du verrou : l'app ne tournait pas pendant un créneau — relancée.");
        }

        try
        {
            if (options.TestLockSeconds is { } seconds) await RunTestLockAsync(options, seconds);
            else if (options.TestFreeSeconds is { } freeSeconds && options.Dev) await RunTestFreeAsync(options, freeSeconds);
            else if (options.TestPrewarm) await RunTestPrewarmAsync();
            else if (options.CacheReserveUrl is { } reserveUrl) await RunCacheReserveAsync(reserveUrl);
            else if (options.TestLimits is { } limitsSpec) await RunTestLimitsAsync(limitsSpec);
            else RunNormal(options);
        }
        catch (Exception ex)
        {
            Log.Error("Échec du démarrage", ex);
            Shutdown(1);
        }
    }

    private void RunNormal(Options options)
    {
        var store = new ConfigStore(AppPaths.Config, new DpapiProtector(), allowHttp: BuildFlags.DevToolsAllowed);
        var config = ConfigFromEnvironment() ?? store.Load();
        // Verrou interrompu (app tuée, PC redémarré) puis repris : il garde le serveur de son début, pas celui écrit depuis dans config.json
        // (revue sécurité tour 3, C3 — sinon : tuer l'app, pointer config.json vers son propre serveur, relancer, « séance confirmée »).
        var resumeState = new StateStore(AppPaths.State);
        if (config is not null && resumeState.SessionLockOptIn && AppConfig.PinnedServerForResume(config.ServerUrl, resumeState.LoadResumable(), DateTimeOffset.Now) is { } pinned)
        {
            Log.Warn($"Serveur changé pendant un verrou en cours ({config.ServerUrl}) : le verrou repris reste sur {pinned}.");
            config = config with { ServerUrl = pinned };
        }
        var firstRun = config is null;
        if (config is null)
        {
            var dialog = new SettingsWindow(null);
            if (dialog.ShowDialog() != true || dialog.Result is null)
            {
                Shutdown();
                return;
            }
            config = dialog.Result;
            store.Save(config);
        }

        AssistantSite.Current = AssistantSite.From(config.Assistant ?? (firstRun ? null : store.Load()?.Assistant));
        config = config with { Assistant = AssistantSite.Current.Id };
        Log.Info("Assistant : " + AssistantSite.Current.Label);
        PrefsState.LoadCached(); // mode confort (thème forcé) appliqué AVANT la première fenêtre
        AppThemes.Apply();       // thème d'écran (série de jours connue) appliqué AVANT la première fenêtre
        AppThemes.StartDayWatcher(); // à minuit (Paris), une fête qui commence ou finit change le thème
        _tray = new TrayController();
        _runner = new SessionRunner(config, _tray, options.Dev);
        _focus = new FocusRunner(config, _tray, () => _runner.IsLocked, () => _runner.DeviceId);
        _focus.OpenHandler = _runner.HandleSiteOpen;
        var focusForSound = _focus;
        ReadySound.FocusActive = () => focusForSound.ModeActive;
        _runner.FocusConfigChanged += _focus.RefreshSoon; // mode concentration modifié sur le site : relu au sync suivant (voir ConfigRevisions)
        _tray.OnOpenHome = () =>
        {
            _home ??= new HomeWindow(_tray, _runner);
            _home.Open();
            Log.Info("Accueil Nemo ouvert.");
        };
        // Phiby, le compagnon de révision : raccourci global + panneau latéral (voir PhibyController).
        _phiby = new PhibyController(_tray, () => _runner.IsLocked,
            async () => (await _runner.GetOverviewAsync()).Name is { Length: > 0 } name ? name : null,
            openSection: section => Dispatcher.BeginInvoke(() =>
            {
                _home ??= new HomeWindow(_tray, _runner);
                _home.OpenSection(section);
            }),
            serverUrl: config.ServerUrl,
            sessionOpen: () => _runner.HasSessionWindow,
            homeworkOpen: () => _home?.VisibleSection == "Planning",
            openNemoLink: url => Dispatcher.BeginInvoke(() => _runner.OpenNemoLink(url)));
        _tray.OnOpenPhiby = _phiby.Open;
        _tray.OnAskPhiby = _phiby.Ask;
        // Jacob, le mode Devoirs de Phiby : liste EcoleDirecte, aide à paliers, relecture par l'IA (voir Jacob/JacobController).
        _jacob = new Jacob.JacobController(_tray, () => _runner.IsLocked, () => _runner.HasSessionWindow,
            async () => (await _runner.GetOverviewAsync()).Name is { Length: > 0 } jacobName ? jacobName : null,
            async () => (await _runner.GetOverviewAsync()).NextExam,
            openSection: section => Dispatcher.BeginInvoke(() =>
            {
                _home ??= new HomeWindow(_tray, _runner);
                _home.OpenSection(section);
            }));
        _tray.OnOpenJacob = _jacob.Open;
        _tray.JacobHotkeyText = () => _jacob.HotkeyText;
        _jacob.Start();
        // EcoleDirecte lu par ce PC (voir EcoleDirecte/EdRuntime) : rien ne part tant que l'élève ne s'est pas connecté lui-même.
        EcoleDirecte.EdRuntime.Start(config, _tray, section => Dispatcher.BeginInvoke(() =>
        {
            _home ??= new HomeWindow(_tray, _runner);
            _home.OpenSection(section);
        }));
        _tray.OnOpenSection = section => Dispatcher.BeginInvoke(() =>
        {
            _home ??= new HomeWindow(_tray, _runner);
            _home.OpenSection(section);
        });
        _tray.AiStatus = () => AiRuntime.SessionProviderIfNative() is { } provider ? provider.Label.Split(' ')[0] : "site " + AssistantSite.Current.Label;
        _tray.PhibyHotkeyText = () => _phiby.HotkeyText;
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, _activationName);
        _activationWait = ThreadPool.RegisterWaitForSingleObject(_activation,
            (_, _) => Dispatcher.BeginInvoke(() => _tray?.OnOpenHome?.Invoke()), null, Timeout.Infinite, executeOnlyOnce: false);
        _tray.OnAssistantChanged = assistant =>
        {
            if (assistant == AssistantSite.Current) return;
            try
            {
                store.SaveAssistant(assistant.Id, config);
                config = config with { Assistant = assistant.Id };
                AssistantSite.Current = assistant;
                Log.Info("Assistant changé : " + assistant.Label);
                _tray.Notify("Nemo", $"{assistant.Label} sera utilisé pour les prochaines séances, manuelles et programmées.");
            }
            catch (Exception ex)
            {
                Log.Error("Changement d'assistant impossible", ex);
                _tray.Notify("Nemo", UserMessage.Sentence("Impossible d'enregistrer le choix d'assistant", ex));
            }
        };
        _tray.OnSettings = () =>
        {
            var lockedAtOpen = _runner.IsLocked;
            var dialog = new SettingsWindow(store.Load() ?? config);
            var saved = dialog.ShowDialog() == true;
            // Pendant une session verrouillée, les réglages sont en lecture seule : changer de serveur ou de jeton libérerait le verrou.
            if (saved && (lockedAtOpen || _runner.IsLocked))
            {
                Log.Warn("Réglages modifiés pendant un verrou : non enregistrés.");
                _tray.Notify("Nemo", "Pendant une session verrouillée, les réglages sont en lecture seule : rien n'a été changé.");
                return;
            }
            if (saved && dialog.Result is { } updated)
            {
                store.Save(updated);
                var assistant = AssistantSite.From(updated.Assistant);
                var connectionChanged = updated.ServerUrl != config.ServerUrl || updated.Token != config.Token;
                config = config with { Assistant = assistant.Id };
                AssistantSite.Current = assistant;
                Log.Info("Assistant : " + assistant.Label);
                _tray.Notify("Nemo", connectionChanged
                    ? $"Assistant : {assistant.Label}. Relance l'application pour appliquer le changement de serveur ou de jeton."
                    : $"Assistant : {assistant.Label}. Choix appliqué aux prochaines séances, sans redémarrage.");
            }
        };
        _tray.OnQuit = () =>
        {
            if (_runner.IsLocked)
            {
                Log.Info("Quitter refusé : session verrouillée.");
                _tray.Notify("Nemo", "Pas pendant une session verrouillée : finis ta révision d'abord.");
                return;
            }
            _runner.Stop();
            _focus.Stop();
            _phiby?.Dispose();
            _jacob?.Dispose();
            EcoleDirecte.EdRuntime.Stop();
            _tray.Dispose();
            _home?.Exit();
            Shutdown();
        };

        _tray.OnUpdateNow = () =>
        {
            if (_runner.IsLocked) { _tray.Notify("Nemo", "Pas pendant une séance verrouillée : finis ta révision d'abord."); return; }
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (await SelfUpdater.StartAsync(config, (title, text) => _tray?.Notify(title, text), () => _runner.IsLocked)) _tray?.OnQuit?.Invoke();
            });
        };

        _tray.OnAutostartChanged = enabled =>
        {
            // Pendant un verrou, le démarrage avec Windows ne se coupe pas (sinon : redémarrer = verrou levé).
            if (!enabled && _runner.IsLocked)
            {
                try { Autostart.Set(true); } catch (Exception ex) { Log.Error("Démarrage automatique non rétabli", ex); }
                _tray.Notify("Nemo", "Pas pendant une session verrouillée : le démarrage avec Windows reste activé.");
                return;
            }
            _runner.SetAutostartOptOut(!enabled);
        };
        _runner.Start();
        _focus.Start();
        _phiby.Start();
        // Les modèles que chaque fournisseur propose changent (nouveaux, retirés) : relus en arrière-plan au plus une fois par 12 h.
        var modelsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        modelsTimer.Tick += (_, _) => { modelsTimer.Stop(); AiRuntime.RefreshStaleModelsInBackground(); };
        modelsTimer.Start();
        // Une fois le démarrage fini, ses allocations ne servent plus : un seul ramassage complet (puis plus rien) rend la mémoire au système.
        var settleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        settleTimer.Tick += (_, _) => { settleTimer.Stop(); GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true); };
        settleTimer.Start();
        WatchForUpdates();
        // Lancement normal : l'animation de démarrage, et l'accueil s'ouvre pendant qu'elle s'efface. Au démarrage de Windows (--tray) : rien, Nemo reste discret.
        if (BuildFlags.DevEnvironment("NEMO_SHOT_HOME") is { Length: > 0 } shotPath)
        {
            // Aperçu de développement : la VRAIE fenêtre principale (barre latérale comprise), sans animation de démarrage, écrite en PNG puis fermeture.
            _ = Dispatcher.BeginInvoke(async () =>
            {
                _home ??= new HomeWindow(_tray, _runner);
                await _home.ShotAsync(shotPath, BuildFlags.DevEnvironment("NEMO_SHOT_SECTION") ?? "Accueil", int.TryParse(BuildFlags.DevEnvironment("NEMO_SHOT_DELAY"), out var d) ? d : 2500);
                Shutdown();
            });
        }
        else if (!options.Tray) SplashWindow.Run(() => _tray.OnOpenHome?.Invoke());
        // Démarrage avec Windows : si ce n'est pas (ou plus) en place et que l'élève ne l'a pas refusé, on réessaie à CHAQUE
        // lancement — un premier essai raté (droits) ne doit pas laisser le PC non surveillé après chaque redémarrage.
        if (!firstRun && !options.Dev && !_runner.AutostartOptOut && !BuildFlags.PerfProbe)
        {
            try
            {
                if (!Autostart.IsEnabled())
                {
                    Autostart.Set(true);
                    Log.Info("Démarrage automatique réactivé (il n'était pas en place).");
                }
                else Autostart.EnsureGuard(); // la garde du verrou (versions d'avant le 16/11/2026 : absente)
            }
            catch (Exception ex)
            {
                Log.Error("Démarrage automatique toujours impossible — l'app ne se lancera pas toute seule au prochain démarrage de Windows", ex);
            }
        }
        // Résultat de la dernière mise à jour silencieuse : réussie, ou annulée avec retour à l'ancienne version.
        SelfUpdater.AnnounceResult((title, text) => _tray?.Notify(title, text));
        // « Quoi de neuf » : une fois par nouvelle version visible, jamais à la toute première installation (voir ReleaseNotes.Decide), jamais pendant un verrou.
        if (!options.Dev && !BuildFlags.PerfProbe)
        {
            var notesTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            notesTimer.Tick += (_, _) =>
            {
                notesTimer.Stop();
                if (!_runner.IsLocked) WhatsNew.ShowIfNeeded(firstRun);
            };
            notesTimer.Start();
        }
        if (firstRun && !options.Dev)
        {
            try
            {
                Autostart.Set(true); // l'app n'a de sens que si elle tourne au démarrage : activé par défaut, décochable dans le menu
            }
            catch (Exception ex)
            {
                Log.Error("Démarrage automatique non activé", ex);
            }
            _tray.Notify("Nemo est lancé", "Il tourne dans la barre des tâches (clic droit sur l'icône).");
        }
    }

    /// <summary>Une version plus récente existe ? Au démarrage puis quelques fois par jour (voir <see cref="UpdateWatcher"/>) ; jamais bloquant.</summary>
    private void WatchForUpdates()
    {
        var watcher = new UpdateWatcher(
            async () =>
            {
                var result = await UpdateState.CheckAsync();
                if (result is { } r) Log.Info($"Version installée : {UpdateState.Installed ?? "inconnue"} ({r.Status}, publiée {r.Version}).");
                return result;
            },
            () => _runner?.IsLocked == true,
            () => _runner?.UpdateNotified,
            version => _runner?.SaveUpdateNotified(version),
            status => _tray?.NotifyActionable("Nemo", status == UpdateStatus.Required ? "Mise à jour nécessaire. Clique pour installer." : "Mise à jour prête. Clique pour installer.", () => _tray?.OnUpdateNow?.Invoke()),
            () => DateTimeOffset.Now);
        async void Tick()
        {
            try { await watcher.TickAsync(); }
            catch (Exception ex) { Log.Warn("Contrôle de version impossible : " + ex.Message); }
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Tick();
    }

    /// <summary>
    /// Vérifie le double écran HORS verrou sans serveur ni planning : la même fenêtre que « Réviser maintenant » (LockWindow ordinaire,
    /// bandeau, FreeDualScreen) sur une page donnée, pendant N secondes. Réservé à --dev ; aucun résultat n'est envoyé par l'app.
    /// </summary>
    private async Task RunTestFreeAsync(Options options, int seconds)
    {
        var url = options.TestUrl ?? throw new InvalidOperationException("--test-free demande --test-url.");
        var server = new Uri(url).GetLeftPart(UriPartial.Authority);
        Log.Info($"TEST : fenêtre de révision ordinaire de {seconds} s sur {url}.");
        var window = new Locking.LockWindow(locked: false, "Nemo — révision") { AllowClose = true, ExerciseServerUrl = server };
        window.ShowBar();
        Locking.FreeDualScreen.Attach(window, server);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        await window.InitializeAsync(new Uri(url).Host);
        window.Navigate(url);
        await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        window.Close();
        Log.Info("TEST : fenêtre ordinaire fermée.");
        Shutdown(0);
    }

    /// <summary>Vérifie le verrou sans serveur ni planning : une fausse session de N secondes sur une page donnée.</summary>
    private async Task RunTestLockAsync(Options options, int seconds)
    {
        var url = options.TestUrl ?? throw new InvalidOperationException("--test-lock demande --test-url.");
        var start = DateTimeOffset.Now;
        var session = new PlanSession { Id = "test", Minutes = 1, StartsAt = start, EndsAt = start.AddSeconds(seconds) };
        var lockSession = new LockSession(session, start);
        Log.Info($"TEST : verrou de {seconds} s sur {url}.");
        var end = await new LockController().RunAsync(
            lockSession,
            waitForBuiltExerciseAsync: (_, _, _) => Task.FromResult<string?>(url), // pas exercicé : resumeExerciseUrl saute la construction
            onExerciseReady: _ => { },
            devEscape: options.Dev,
            resumeExerciseUrl: url,
            // Le serveur de la page testée : sans lui, la page n'est pas « de confiance » et la 2e fenêtre (double écran) ne s'ouvre jamais.
            exerciseServerUrl: new Uri(url).GetLeftPart(UriPartial.Authority),
            afterLoad: options.SelfCompleteMs is { } ms ? window => SelfCompleteAsync(window, ms) : null);
        Log.Info($"TEST : terminé ({end}).");
        Shutdown(end == LockEnd.None ? 1 : 0);
    }

    /// <summary>
    /// Outil de dev (voir --test-prewarm ci-dessus) : exerce EXACTEMENT le même chemin que
    /// StartBackgroundPreWarm (BackgroundBuilder, fenêtre hors écran, aucun verrou) SANS toucher au
    /// planning/état réel — pour vérifier que l'envoi automatique du message (voir
    /// ClaudeBuildPrompt.FillComposerScript) marche bien SANS personne devant l'écran pour appuyer sur
    /// Entrée, ni pour valider un appel d'outil MCP côté claude.ai. Réutilise la config déjà enregistrée
    /// (même serveur/jeton que l'app normale) et le même profil WebView2 (déjà connecté à claude.ai) — seul
    /// le planning/état réel n'est jamais lu ni écrit (l'exercice construit va en réserve hors ligne, voir
    /// CacheAsReserveAsync, jamais dans Handled/Warned/Resumable).
    /// </summary>
    private async Task RunTestPrewarmAsync()
    {
        var store = new ConfigStore(AppPaths.Config, new DpapiProtector());
        var config = store.Load() ?? throw new InvalidOperationException("Pas de configuration enregistrée.");
        AiRuntime.Config = config; // sans ça, le fournisseur natif choisi n'était jamais utilisé par cet outil (repli direct sur le site)
        var prefsState = new StateStore(AppPaths.State); // lecture seule : le fournisseur et le modèle choisis vivent dans l'état, comme dans SessionRunner
        AiRuntime.DeviceId = prefsState.DeviceId;
        ModelSettings.Load(prefsState.ModelPrefs);
        AiRuntime.Load(prefsState.AiPrefs);
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var api = new NemoApiClient(http, config);
        var pollInterval = TimeSpan.FromSeconds(5);
        var settleDelay = TimeSpan.FromSeconds(10);

        // Meme logique que SessionRunner.WaitForBuiltExerciseAsync (dupliquee ici car privee — scaffold
        // jetable, pas une raison de changer sa visibilite dans le code reel).
        async Task<string?> WaitAsync(DateTimeOffset since, Action<string?> onStatus, CancellationToken ct)
        {
            RecentExercise? latest = null;
            var quietUntil = DateTimeOffset.MaxValue;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var recent = await api.GetRecentExercisesAsync(since, ct);
                    onStatus(null);
                    if (recent.Count > 0 && (latest is null || recent[0].CreatedAt > latest.CreatedAt))
                    {
                        latest = recent[0];
                        quietUntil = DateTimeOffset.Now + settleDelay;
                        Log.Info($"TEST PREWARM : nouvelle publication vue ({recent[0].ExerciseUrl}), attente de stabilisation...");
                    }
                }
                catch (NemoApiException ex)
                {
                    Log.Warn("TEST PREWARM : vérification impossible (nouvel essai) : " + ex.Message);
                    onStatus(UserMessage.From(ex));
                }
                if (latest is not null && DateTimeOffset.Now >= quietUntil) return latest.ExerciseUrl;
                try { await Task.Delay(pollInterval, ct); } catch (OperationCanceledException) { break; }
            }
            return latest?.ExerciseUrl;
        }

        Log.Info("TEST PREWARM : démarrage (BackgroundBuilder, hors écran, comme un vrai préavis de 5 min)...");
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var url = await new BackgroundBuilder().BuildAsync(BuildReason.Scheduled, 30, DateTimeOffset.Now.AddMinutes(30), WaitAsync, cts.Token);
        Log.Info(url is not null ? $"TEST PREWARM : réussi -> {url}" : "TEST PREWARM : échec (aucun exercice construit dans le délai).");

        if (url is not null) await CacheAsReserveAsync(url);
        Shutdown(url is not null ? 0 : 1);
    }

    /// <summary>
    /// Outil de dev (voir --cache-reserve/--test-prewarm ci-dessus) : pré-visite <paramref name="url"/>
    /// (même mécanisme que RefreshReserveExerciseAsync, SessionRunner.cs) pour que le service worker de
    /// nemo-https le mette en cache, puis l'enregistre comme réserve hors ligne réelle — une simple URL
    /// stockée SANS pré-visite ne servirait à rien hors connexion (rien de mis en cache).
    /// Séparé de RunTestPrewarmAsync pour pouvoir la rejouer sur une URL déjà construite sans refaire
    /// construire une session entière par Claude (--cache-reserve URL, sans passer par --test-prewarm).
    /// </summary>
    private static async Task CacheAsReserveAsync(string url)
    {
        var cacheWindow = new LockWindow(locked: false, "Nemo — mise en cache")
        {
            AllowClose = true,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false
        };
        try
        {
            cacheWindow.Show();
            await cacheWindow.InitializeAsync(new Uri(url).Host);
            var loaded = new TaskCompletionSource();
            cacheWindow.PageLoaded += () => loaded.TrySetResult();
            cacheWindow.Navigate(url);
            await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            new StateStore(AppPaths.State).SaveReserveExercise(new ReserveExercise(url, DateTimeOffset.Now, Cached: loaded.Task.IsCompleted));
            Log.Info($"CACHE RESERVE : {url} pré-visité et enregistré comme réserve hors ligne.");
        }
        catch (Exception ex)
        {
            Log.Warn("CACHE RESERVE : mise en cache impossible : " + ex.Message);
        }
        finally
        {
            cacheWindow.AllowClose = true;
            cacheWindow.Close();
        }
    }

    private async Task RunCacheReserveAsync(string url)
    {
        await CacheAsReserveAsync(url);
        Shutdown(0);
    }

    /// <summary>
    /// Outil de dev (voir --test-limits ci-dessus) : fait tourner pour de vrai ce que FocusRunner fait pour les
    /// limites de temps — sonde Windows (<see cref="LimitProbe"/>), décompte (<see cref="LimitTracker"/>),
    /// notifications du tray, fermeture d'une app (<see cref="ProcessWatchdog.CloseByName"/>) — mais SANS serveur
    /// ni fichier hosts (donc sans élévation : pour un site épuisé, journalise seulement les domaines qui
    /// seraient bloqués). Jamais d'état écrit. S'arrête dès que tout est épuisé (ou après 10 min).
    /// </summary>
    private async Task RunTestLimitsAsync(string spec)
    {
        var limits = spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select((part, i) =>
        {
            var fields = part.Split(':', 3); // kind:minutes:valeur — la valeur peut contenir « : » (chemin Windows)
            if (fields.Length != 3 || !int.TryParse(fields[1], out var minutes)) throw new ArgumentException($"Limite « {part} » : attendu type:minutes:valeur.");
            return new Core.Focus.FocusLimit { Id = $"t{i}", Kind = fields[0], Minutes = minutes, Value = fields[2], Label = fields[2] };
        }).ToList();

        using var tray = new TrayController();
        var tracker = new Core.Focus.LimitTracker(null, DateTimeOffset.Now);
        var watchdog = new ProcessWatchdog();
        var deadline = DateTimeOffset.Now.AddMinutes(10);
        Log.Info($"TEST LIMITES : {limits.Count} limite(s) — " + string.Join(", ", limits.Select(l => $"{l.Kind} {l.Value} {l.Minutes} min")));

        var ticksAfterAllExhausted = 0;
        while (DateTimeOffset.Now < deadline && ticksAfterAllExhausted < 3)
        {
            var now = DateTimeOffset.Now;
            var active = Focus.LimitProbe.ActiveIds(limits);
            var events = tracker.Update(limits, active, now, paused: false);
            foreach (var l in limits)
                Log.Info($"TEST LIMITES : {l.Kind} {l.Value} — {(active.Contains(l.Id) ? "EN USAGE" : "inactif")}, reste {tracker.RemainingSeconds(l):0} s");
            foreach (var e in events)
            {
                Log.Info($"TEST LIMITES : événement {e.Kind} sur {e.Limit.Value} (reste {e.RemainingMinutes} min)");
                tray.Notify(e.Kind == Core.Focus.LimitEventKind.Warning ? "Limite de temps" : "Limite de temps atteinte",
                    e.Kind == Core.Focus.LimitEventKind.Warning ? $"Il te reste {e.RemainingMinutes} min sur {e.Limit.DisplayName} aujourd'hui." : $"{e.Limit.DisplayName} est bloqué jusqu'à demain.");
            }

            var exhausted = tracker.ExhaustedIds(limits);
            var apps = limits.Where(l => l.IsApp && exhausted.Contains(l.Id)).Select(l => Core.Focus.LimitTargets.ProcessName(l.Value)).ToList();
            if (apps.Count > 0) watchdog.CloseByName(apps);
            var domains = limits.Where(l => l.IsSite && exhausted.Contains(l.Id)).SelectMany(l => Core.Focus.LimitTargets.Domains(l.Value)).ToList();
            if (domains.Count > 0) Log.Info("TEST LIMITES : hosts bloquerait " + string.Join(", ", domains));

            ticksAfterAllExhausted = exhausted.Count == limits.Count ? ticksAfterAllExhausted + 1 : 0;
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        Log.Info("TEST LIMITES : terminé.");
        Shutdown(0);
    }

    /// <summary>Test de bout en bout du déverrouillage : la page poste elle-même un résultat, via sa vraie fonction nemoPostResult.</summary>
    private static async Task SelfCompleteAsync(LockWindow window, int delayMs)
    {
        await Task.Delay(delayMs);
        Log.Info("TEST : envoi d'un résultat terminé depuis la page.");
        var script = "nemoPostResult({type:'qcm',score:1,total:1,completed:true,answers:[]}).then(function(r){return r.status;})";
        Log.Info("TEST : réponse de la page = " + await window.RunScriptAsync(script));
    }

    private static AppConfig? ConfigFromEnvironment()
    {
        // Configuration sans fenêtre de réglages : développement seulement (ignorée en Release, voir BuildFlags).
        var url = AppConfig.NormalizeServerUrl(BuildFlags.DevEnvironment("NEMO_PC_URL"), allowHttp: true);
        var token = AppConfig.ExtractToken(BuildFlags.DevEnvironment("NEMO_PC_TOKEN"));
        return url is not null && token.Length > 0 ? new AppConfig(url, token) : null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activationWait?.Unregister(null);
        _activation?.Dispose();
        _tray?.Dispose();
        if (_ownsMutex) _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
