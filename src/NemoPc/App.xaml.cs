using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using NemoPc.Core.Startup;
using NemoPc.Core.Storage;
using NemoPc.Focus;
using NemoPc.Locking;

namespace NemoPc;

/// <summary>
/// Options de la ligne de commande. --tray : lancement au démarrage de Windows. Les options « test » servent à
/// vérifier le verrou sans attendre un vrai créneau (elles n'existent que pour le développement) :
///   --dev                    Esc x3 déverrouille
///   --test-lock N            verrouille N secondes sur --test-url, puis quitte
///   --test-url URL           page à afficher pendant le test
///   --self-complete MS       après MS ms, poste un résultat « terminé » depuis la page (teste le déverrouillage)
///   --test-prewarm           construit une session EN ARRIERE-PLAN (comme StartBackgroundPreWarm, aucune
///                            fenêtre visible, aucun verrou) sans toucher au planning/état réel — vérifie que
///                            l'envoi automatique du message (voir ClaudeBuildPrompt) marche bien SANS
///                            personne devant l'écran ; l'exercice obtenu est ensuite mis en réserve hors
///                            ligne (voir --cache-reserve), jamais jeté
///   --preview NOM            aperçu d'une fenêtre à la charte (settings|resume|confirm|cover|lockbar), sans verrou ;
///                            avec --theme dark|light et --shot fichier.png (capture puis quitte) — voir UiPreview
///   --cache-reserve URL      pré-visite URL (service worker de nemo-https) et l'enregistre comme réserve
///                            hors ligne — rejouable seul, sans reconstruire une session via --test-prewarm
/// « --apply-hosts » (interne, voir HostsBlocker) est intercepté encore plus tôt, dans Program.cs, avant
/// toute initialisation WPF — jamais vu ici.
/// </summary>
internal sealed record Options(bool Dev, bool Tray, int? TestLockSeconds, string? TestUrl, int? SelfCompleteMs, bool TestPrewarm, string? CacheReserveUrl, string? Preview = null, string? Shot = null, string? Theme = null)
{
    public static Options Parse(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        int? Int(string name) => int.TryParse(Value(name), out var n) ? n : null;
        return new Options(args.Contains("--dev"), args.Contains("--tray"), Int("--test-lock"), Value("--test-url"), Int("--self-complete"), args.Contains("--test-prewarm"), Value("--cache-reserve"), Value("--preview"), Value("--shot"), Value("--theme"));
    }
}

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;
    private bool _ownsSingleInstance;
    private EventWaitHandle? _wake;
    private TrayController? _tray;
    private SessionRunner? _runner;
    private FocusRunner? _focus;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Exception non gérée", args.Exception);
            args.Handled = true; // un plantage pendant un créneau ne doit pas laisser l'app dans un état incohérent
        };

        var options = Options.Parse(e.Args);
        if (options.Theme is { } theme) Charte.IsDark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
        if (options.Preview is { } preview)
        {
            // Aperçu d'UI : pas de mutex d'instance unique (l'app installée peut tourner), aucun effet de bord.
            await UiPreview.RunAsync(preview, options.Shot);
            return;
        }
        var name = "NemoPc-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.DataDir)))[..16];
        _singleInstance = new Mutex(true, name, out var first);
        _ownsSingleInstance = first;
        if (!first)
        {
            // Lancée à la main (menu Démarrer…) alors qu'elle tourne déjà : on réveille l'instance en cours, qui ouvre le planning.
            var woke = SecondLaunch.WantsToShowRunningInstance(e.Args) && WakeRunningInstance(SecondLaunch.WakeEventName(name));
            Log.Info(woke ? "Déjà lancée : l'instance en cours a été réveillée, cette instance se ferme." : "Déjà lancée : cette instance se ferme.");
            Shutdown();
            return;
        }
        // L'événement existe avant tout le reste : un second lancement pendant le démarrage trouve déjà de quoi réveiller (le signal attend).
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, SecondLaunch.WakeEventName(name));

        try
        {
            if (options.TestLockSeconds is { } seconds) await RunTestLockAsync(options, seconds);
            else if (options.TestPrewarm) await RunTestPrewarmAsync();
            else if (options.CacheReserveUrl is { } reserveUrl) await RunCacheReserveAsync(reserveUrl);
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
        var store = new ConfigStore(AppPaths.Config, new DpapiProtector());
        var config = ConfigFromEnvironment() ?? store.Load();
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
        Log.Info("Assistant : " + AssistantSite.Current.Label);
        _tray = new TrayController();
        _runner = new SessionRunner(config, _tray, options.Dev);
        _focus = new FocusRunner(config, _tray, () => _runner.IsLocked, () => _runner.DeviceId);
        _tray.OnSettings = () =>
        {
            var dialog = new SettingsWindow(config);
            if (dialog.ShowDialog() == true && dialog.Result is { } updated)
            {
                store.Save(updated);
                _tray.Notify("Nemo", "Paramètres enregistrés : relance l'application pour les appliquer.");
            }
        };
        _tray.OnQuit = () =>
        {
            if (_runner.IsLocked) return;
            _runner.Stop();
            _focus.Stop();
            _tray.Dispose();
            Shutdown();
        };

        _tray.OnAutostartChanged = enabled => _runner.SetAutostartOptOut(!enabled);
        StartWakeListener();
        _runner.Start();
        _focus.Start();
        // Démarrage avec Windows : si ce n'est pas (ou plus) en place et que l'élève ne l'a pas refusé, on réessaie à CHAQUE
        // lancement — un premier essai raté (droits) ne doit pas laisser le PC non surveillé après chaque redémarrage.
        if (!firstRun && !options.Dev && !_runner.AutostartOptOut)
        {
            try
            {
                if (!Autostart.IsEnabled())
                {
                    Autostart.Set(true);
                    Log.Info("Démarrage automatique réactivé (il n'était pas en place).");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Démarrage automatique toujours impossible — l'app ne se lancera pas toute seule au prochain démarrage de Windows", ex);
            }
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

    /// <summary>Signale à l'instance en cours qu'on a relancé l'app à la main. Faux si elle n'écoute pas (encore) : on se ferme sans bruit.</summary>
    private static bool WakeRunningInstance(string eventName)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(eventName);
            return handle.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Un second lancement manuel arrive : comme un double-clic sur l'icône, on ouvre le planning (et on dit que Nemo tourne déjà).</summary>
    private void StartWakeListener()
    {
        var wake = _wake;
        if (wake is null) return;
        var thread = new Thread(() =>
        {
            while (true)
            {
                try { wake.WaitOne(); } catch (ObjectDisposedException) { return; }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _tray?.Notify("Nemo tourne déjà", "Il vit dans la barre des tâches (icône près de l'horloge). J'ouvre ton planning.");
                        _tray?.OnOpenPlanning?.Invoke();
                    }));
                }
                catch (Exception ex) { Log.Error("Réveil par un second lancement impossible", ex); }
            }
        }) { IsBackground = true, Name = "NemoWake" };
        thread.Start();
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
                    onStatus(ex.Message);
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
            new StateStore(AppPaths.State).SaveReserveExercise(new ReserveExercise(url, DateTimeOffset.Now));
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
        var url = AppConfig.NormalizeServerUrl(Environment.GetEnvironmentVariable("NEMO_PC_URL"));
        var token = AppConfig.ExtractToken(Environment.GetEnvironmentVariable("NEMO_PC_TOKEN"));
        return url is not null && token.Length > 0 ? new AppConfig(url, token) : null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        // Seule l'instance qui POSSÈDE le mutex le rend : une seconde instance (« Déjà lancée ») levait une exception ici.
        _wake?.Dispose();
        if (_ownsSingleInstance) _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
