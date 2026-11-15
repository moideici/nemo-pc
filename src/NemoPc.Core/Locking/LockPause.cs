namespace NemoPc.Core.Locking;

public enum PauseRefusal { None, AlreadyPaused, RequestInFlight, NotLocked, SlotEnding }

/// <summary>
/// Pause d'urgence pendant un verrou de révision — la même que sur Android : une « sortie d'urgence » du PROFIL (2 par jour,
/// 5 minutes, compteur partagé entre appareils, <c>POST /api/emergency/use</c>, voir <c>EmergencyExits</c>). Le serveur décide
/// si elle est accordée ; ici seulement l'état local, sans interface (testable seul) :
/// - la pause NE REPOUSSE PAS l'heure de fin du créneau (<see cref="LockSession.EndsAt"/> ne bouge jamais) : elle est tronquée
///   à cette heure, et l'heure de fin libère le PC même pendant une pause ;
/// - une seule pause à la fois, et une seule demande en vol (double clic = une seule sortie consommée) ;
/// - pas de pause dans la dernière minute : autant attendre la fin.
/// </summary>
public sealed class LockPause
{
    public static readonly TimeSpan MinRemaining = TimeSpan.FromMinutes(1);

    private bool _inFlight;

    /// <summary>Fin de la pause en cours (null = pas en pause).</summary>
    public DateTimeOffset? Until { get; private set; }

    public bool Active => Until is not null;

    /// <summary>Pauses prises pendant CE verrou (le compteur du jour, lui, est celui du serveur).</summary>
    public int Taken { get; private set; }

    public TimeSpan Remaining(DateTimeOffset now) => Until is { } u && u > now ? u - now : TimeSpan.Zero;

    /// <summary>Peut-on demander une pause maintenant ? (Le serveur peut encore refuser : plus de sortie aujourd'hui.)</summary>
    public PauseRefusal Check(LockSession session, DateTimeOffset now)
    {
        if (session.Ended != LockEnd.None) return PauseRefusal.NotLocked;
        if (Active) return PauseRefusal.AlreadyPaused;
        if (_inFlight) return PauseRefusal.RequestInFlight;
        if (session.Remaining(now) <= MinRemaining) return PauseRefusal.SlotEnding;
        return PauseRefusal.None;
    }

    /// <summary>Marque une demande en vol ; faux (et rien ne change) si <see cref="Check"/> refuse.</summary>
    public bool TryBeginRequest(LockSession session, DateTimeOffset now)
    {
        if (Check(session, now) != PauseRefusal.None) return false;
        _inFlight = true;
        return true;
    }

    public void EndRequest() => _inFlight = false;

    /// <summary>Le serveur (ou le compteur local) a accordé <paramref name="minutes"/> : la pause démarre, tronquée à l'heure de fin du créneau.</summary>
    public DateTimeOffset Grant(LockSession session, DateTimeOffset now, int minutes)
    {
        var until = now + TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 30));
        if (until > session.EndsAt) until = session.EndsAt;
        Until = until;
        Taken++;
        return until;
    }

    /// <summary>À appeler à chaque tick : vrai quand la pause vient de se terminer (le verrou reprend).</summary>
    public bool Tick(DateTimeOffset now)
    {
        if (Until is not { } u || now < u) return false;
        Until = null;
        return true;
    }

    /// <summary>Reprise anticipée (« Reprendre maintenant ») : la sortie déjà consommée ne se rend pas.</summary>
    public void Resume() => Until = null;

    // Vocabulaire commun web / PC / Android : « Pause » est la pause du lecteur web, qui ne libère RIEN ; ce bouton natif, qui libère le PC
    // 5 minutes et consomme une des 2 sorties du jour, s'appelle partout « Sortie d'urgence » (comme sur Android).

    /// <summary>Texte du bouton de la barre : « Sortie d'urgence (5 min) » + le restant du jour s'il est connu.</summary>
    public static string ButtonLabel(int minutes, int? remainingToday) => remainingToday switch
    {
        null => $"Sortie d'urgence ({minutes} min)",
        <= 0 => "Plus de sortie d'urgence aujourd'hui",
        1 => $"Sortie d'urgence ({minutes} min · 1 restante)",
        var n => $"Sortie d'urgence ({minutes} min · {n} restantes)"
    };

    /// <summary>Second clic demandé (une sortie consommée ne se rend pas).</summary>
    public const string ConfirmLabel = "Confirmer la sortie d'urgence ?";

    /// <summary>Demande envoyée au serveur.</summary>
    public const string RequestingLabel = "Sortie d'urgence…";

    /// <summary>Le serveur refuse : plus de sortie aujourd'hui (<paramref name="dailyLimit"/> : les 2 du jour sont prises).</summary>
    public static string DeniedLabel(bool dailyLimit) => dailyLimit ? "Plus de sortie d'urgence aujourd'hui (2 par jour)" : "Plus de sortie d'urgence aujourd'hui";

    /// <summary>La demande a échoué (réseau…).</summary>
    public const string FailedLabel = "Sortie d'urgence impossible, réessaie";

    /// <summary>Pourquoi la demande est refusée localement (avant même d'appeler le serveur).</summary>
    public static string RefusalText(PauseRefusal refusal) => refusal switch
    {
        PauseRefusal.AlreadyPaused => "La sortie d'urgence est déjà en cours.",
        PauseRefusal.RequestInFlight => "Demande de sortie d'urgence en cours…",
        PauseRefusal.SlotEnding => "Le créneau se termine dans moins d'une minute : pas de sortie d'urgence.",
        _ => "Sortie d'urgence impossible maintenant."
    };

    /// <summary>« 4:32 » : le temps de pause restant.</summary>
    public static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
