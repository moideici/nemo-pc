using System.Globalization;

namespace NemoPc.Core.Locking;

/// <summary>
/// Règle de sortie du verrou, la même que nemo-https (lock.js, sessionStatus.js) et nemo-app (ReleaseRule.kt) — contrat :
/// nemo-https docs/verrou-fin-confirmee.md. Sortie à la fin du créneau, ou une fois la séance finie ET confirmée par le serveur :
/// tout de suite si elle finit dans les 30 dernières minutes, sinon 5 min après la fin.
/// </summary>
public static class ReleaseRule
{
    /// <summary>Fini dans cette fenêtre avant la fin du créneau : sortie immédiate.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);
    /// <summary>Fini plus tôt : sortie ce délai après la fin confirmée.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMinutes(5);

    /// <summary>L'heure de sortie : <paramref name="endsAt"/> tant que la séance n'est pas finie (confirmée).</summary>
    public static DateTimeOffset ReleaseAt(DateTimeOffset endsAt, DateTimeOffset? finishedAt)
    {
        if (finishedAt is not { } f) return endsAt;
        if (endsAt - f <= Window) return f < endsAt ? f : endsAt;
        var later = f + Delay;
        return later < endsAt ? later : endsAt;
    }

    private static string Hhmm(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>« 4:32 » (minutes:secondes, arrondi à la seconde supérieure).</summary>
    public static string Mmss(TimeSpan left)
    {
        var s = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
        return $"{s / 60}:{s % 60:00}";
    }

    /// <summary>L'avis quand le serveur refuse la fin annoncée : le verrou tient jusqu'à l'heure de fin.</summary>
    public static string RefusedLabel(DateTimeOffset endsAt) => $"Séance non validée par le serveur : le PC reste verrouillé jusqu'à {Hhmm(endsAt)}.";

    /// <summary>La phrase de sortie (mêmes mots que la page et Android).</summary>
    public static string Label(DateTimeOffset now, DateTimeOffset endsAt, DateTimeOffset? finishedAt, bool awaitingConfirmation = false)
    {
        if (now >= endsAt) return "Créneau terminé : tu peux sortir";
        if (finishedAt is not null)
        {
            var at = ReleaseAt(endsAt, finishedAt);
            return now >= at ? "Tout est fini : tu peux sortir" : $"Fini : sortie dans {Mmss(at - now)}";
        }
        if (awaitingConfirmation) return "Fini : confirmation du serveur en attente…";
        return endsAt - now <= Window
            ? $"Sortie à {Hhmm(endsAt)} — ou dès que tu as tout fini"
            : $"Sortie à {Hhmm(endsAt)} — ou 5 min après avoir tout fini";
    }
}

/// <summary>
/// L'horloge du verrou : ancrée au démarrage sur l'heure (corrigée de l'écart avec le serveur quand il est connu), puis avancée par
/// un compteur MONOTONE (<see cref="Environment.TickCount64"/>, veille comprise). Changer l'heure de Windows pendant un verrou ne le
/// raccourcit ni ne le libère plus (critique tour 2, M3).
/// </summary>
public sealed class LockClock
{
    private readonly DateTimeOffset _anchor;
    private readonly long _anchorTicks;
    private readonly Func<long> _ticks;

    public LockClock(DateTimeOffset anchor, Func<long>? ticksMs = null)
    {
        _ticks = ticksMs ?? (() => Environment.TickCount64);
        _anchor = anchor;
        _anchorTicks = _ticks();
    }

    public DateTimeOffset Now => _anchor + TimeSpan.FromMilliseconds(_ticks() - _anchorTicks);
}

/// <summary>Écart entre l'heure du PC et celle du serveur (<c>serverTime</c> du sync) : au-delà de <see cref="Threshold"/>, on planifie et
/// on verrouille à l'heure du serveur (heure de Windows reculée d'un jour = plus aucun verrou de la journée, avant).</summary>
public static class ServerClock
{
    public static readonly TimeSpan Threshold = TimeSpan.FromMinutes(2);

    /// <summary>L'écart à appliquer (0 sous le seuil ; null = rien à retenir).</summary>
    public static TimeSpan? Offset(DateTimeOffset? serverTime, DateTimeOffset localAtResponse)
    {
        if (serverTime is not { } server) return null;
        var offset = server - localAtResponse;
        return offset.Duration() < Threshold ? TimeSpan.Zero : offset;
    }
}
