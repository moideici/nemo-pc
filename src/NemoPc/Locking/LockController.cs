using System.Windows.Threading;
using NemoPc.Core.Locking;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Orchestre UN verrouillage à l'écran : fenêtre de révision + caches sur les autres écrans, compte à rebours,
/// maintien au premier plan, et fin par <see cref="LockSession"/> (session terminée ou heure de fin du créneau).
/// À utiliser depuis le thread de l'interface.
/// </summary>
internal sealed class LockController
{
    /// <summary>WebView2 doit être prêt dans ce délai, sinon on libère le PC (jamais un écran noir qui attend).</summary>
    private static readonly TimeSpan InitTimeout = TimeSpan.FromSeconds(20);

    public bool IsLocked { get; private set; }

    /// <param name="restartSession">Relance une série (après un arrêt volontaire) : renvoie la nouvelle URL, ou null.</param>
    /// <param name="devEscape">Esc x3 déverrouille : mode développement uniquement.</param>
    public async Task<LockEnd> RunAsync(LockSession session, string exerciseUrl, Func<Task<string?>> restartSession, bool devEscape = false, Func<LockWindow, Task>? afterLoad = null)
    {
        if (IsLocked) throw new InvalidOperationException("Un verrou est déjà actif.");
        IsLocked = true;
        Log.Info($"Verrou démarré pour la session {session.Session.Id}, jusqu'à {session.EndsAt.ToLocalTime():HH:mm:ss}.");

        var uri = new Uri(exerciseUrl);
        var main = new LockWindow(locked: true, "Session de révision");
        var covers = new List<CoverWindow>();
        var done = new TaskCompletionSource<LockEnd>();

        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var focus = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };

        void End()
        {
            if (done.Task.IsCompleted) return;
            tick.Stop();
            focus.Stop();
            main.AllowClose = true;
            foreach (var c in covers) c.AllowClose = true;
            main.Close();
            foreach (var c in covers) c.Close();
            IsLocked = false;
            Log.Info($"Verrou terminé : {session.Ended}.");
            done.TrySetResult(session.Ended);
        }

        // Les minuteurs partent AVANT tout le reste : quoi qu'il arrive ensuite (WebView2 qui traîne, page qui
        // plante), l'heure de fin du créneau libère toujours le PC.
        tick.Tick += (_, _) =>
        {
            var now = DateTimeOffset.Now;
            main.SetCountdown(session.Remaining(now), session.EndsAt);
            if (session.Tick(now) != LockEnd.None) End();
        };
        // Maintien au premier plan : friction (voir README) — l'utilisateur peut encore utiliser Ctrl+Alt+Suppr.
        focus.Tick += (_, _) =>
        {
            main.ApplyBounds();
            foreach (var c in covers) c.ApplyBounds();
            if (NativeMethods.GetForegroundWindow() != main.Handle) NativeMethods.ForceForeground(main.Handle);
        };
        tick.Start();
        focus.Start();

        main.ResultPosted += completed =>
        {
            if (session.Ended != LockEnd.None) return;
            var end = session.OnResultPosted(completed);
            if (end == LockEnd.Completed)
            {
                main.ShowNotice("Session terminée — bravo ! Le PC se déverrouille.", offerRestart: false);
                var release = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                release.Tick += (_, _) =>
                {
                    release.Stop();
                    End();
                };
                release.Start();
            }
            else
            {
                main.ShowNotice($"Série arrêtée avant la fin : le PC reste verrouillé jusqu'à {session.EndsAt.ToLocalTime():HH:mm}.", offerRestart: true);
            }
        };
        main.RestartRequested += async () =>
        {
            main.ShowNotice("Préparation d'une nouvelle série…", offerRestart: false);
            var url = await restartSession();
            if (url is null) main.ShowNotice("Impossible de préparer une série pour l'instant — réessaie.", offerRestart: true);
            else
            {
                main.ShowNotice("", offerRestart: false);
                main.Navigate(url);
            }
        };
        main.LoadFailed += () =>
        {
            Log.Warn("Page de révision inaccessible : le PC est libéré.");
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
        foreach (var screen in Forms.Screen.AllScreens.Where(s => s.DeviceName != primary.DeviceName))
            covers.Add(new CoverWindow(screen));
        main.Show();
        main.PlaceOn(primary);
        foreach (var c in covers)
        {
            c.Show();
            c.ApplyBounds();
        }
        main.Activate();
        NativeMethods.ForceForeground(main.Handle);

        try
        {
            var init = main.InitializeAsync(uri.Host);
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

        main.Navigate(exerciseUrl);
        if (afterLoad is not null) _ = afterLoad(main);

        return await done.Task;
    }
}
