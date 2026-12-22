using System.Media;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>Le son « séance prête » (ressource intégrée), joué sur un autre fil : la construction n'attend jamais le haut-parleur.</summary>
internal static class ReadySound
{
    /// <summary>Le mode Concentration est-il actif ? Branché par l'app (le son est alors coupé).</summary>
    public static Func<bool> FocusActive { get; set; } = () => false;

    /// <summary>Appelé quand une séance vient d'être publiée.</summary>
    public static void PlayIfWanted()
    {
        if (!ReadySoundPolicy.ShouldPlay(published: true, AiRuntime.Prefs.ReadySound, FocusActive(), PrefsState.QuietNow())) return;
        _ = Task.Run(() =>
        {
            try
            {
                using var stream = typeof(ReadySound).Assembly.GetManifestResourceStream("seance-prete.wav");
                if (stream is null) return;
                using var player = new SoundPlayer(stream);
                player.PlaySync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException)
            {
                Log.Warn("Son « séance prête » non joué : " + ex.Message);
            }
        });
    }
}
