using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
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
/// « --apply-hosts » (interne, voir HostsBlocker) est intercepté encore plus tôt, dans Program.cs, avant
/// toute initialisation WPF — jamais vu ici.
/// </summary>
internal sealed record Options(bool Dev, bool Tray, int? TestLockSeconds, string? TestUrl, int? SelfCompleteMs)
{
    public static Options Parse(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        int? Int(string name) => int.TryParse(Value(name), out var n) ? n : null;
        return new Options(args.Contains("--dev"), args.Contains("--tray"), Int("--test-lock"), Value("--test-url"), Int("--self-complete"));
    }
}

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;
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
        var name = "NemoPc-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.DataDir)))[..16];
        _singleInstance = new Mutex(true, name, out var first);
        if (!first)
        {
            Log.Info("Déjà lancée : cette instance se ferme.");
            Shutdown();
            return;
        }

        try
        {
            if (options.TestLockSeconds is { } seconds) await RunTestLockAsync(options, seconds);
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

        _tray = new TrayController();
        _runner = new SessionRunner(config, _tray, options.Dev);
        _focus = new FocusRunner(config, _tray, () => _runner.IsLocked);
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

        _runner.Start();
        _focus.Start();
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
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
