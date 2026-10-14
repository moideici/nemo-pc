namespace NemoPc.Core.Focus;

/// <summary>Ce qui est mémorisé d'un lancement à l'autre (voir <c>StateStore.LoadLimitUsage</c>) : le jour LOCAL
/// concerné ("yyyy-MM-dd"), les secondes d'usage par limite, et quelles notifications ont déjà été faites
/// (jamais deux fois la même dans la journée, même après un redémarrage).</summary>
public sealed record LimitUsage(string Day, Dictionary<string, double> Seconds, List<string> Warned, List<string> Exhausted);

public enum LimitEventKind
{
    /// <summary>Il reste peu de temps (au plus 5 min) : prévenir.</summary>
    Warning,
    /// <summary>Le temps est écoulé : bloquer jusqu'à demain.</summary>
    Exhausted
}

public sealed record LimitEvent(LimitEventKind Kind, FocusLimit Limit, int RemainingMinutes);

/// <summary>
/// Compte le temps passé aujourd'hui sur chaque cible limitée (voir <see cref="FocusLimit"/>) et signale les deux
/// moments utiles : « plus que 5 min » puis « temps écoulé ». PUR : ce qui est « en cours d'usage » est fourni par
/// l'appelant à chaque passage (<see cref="Update"/>), jamais lu ici — voir <c>LimitProbe</c> côté app. Le compte
/// repart de zéro chaque jour (jour local).
/// </summary>
public sealed class LimitTracker
{
    /// <summary>Préavis avant la fin du temps — réduit à la moitié de la limite pour une limite très courte
    /// (une limite de 6 min préviendrait sinon dès la première seconde).</summary>
    public const double WarnSeconds = 300;

    // Un passage plus espacé que ça (veille, minuteur bloqué) ne compte que pour cette durée : on ne compte
    // jamais un PC endormi comme du temps d'usage.
    private static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(30);

    private string _day;
    private Dictionary<string, double> _seconds;
    private HashSet<string> _warned;
    private HashSet<string> _exhausted;
    private DateTimeOffset? _last;

    public LimitTracker(LimitUsage? restored, DateTimeOffset now)
    {
        _day = DayKey(now);
        if (restored is not null && restored.Day == _day)
        {
            _seconds = new Dictionary<string, double>(restored.Seconds);
            _warned = new HashSet<string>(restored.Warned);
            _exhausted = new HashSet<string>(restored.Exhausted);
        }
        else
        {
            _seconds = new Dictionary<string, double>();
            _warned = new HashSet<string>();
            _exhausted = new HashSet<string>();
        }
    }

    public static string DayKey(DateTimeOffset now) => now.ToString("yyyy-MM-dd");

    /// <summary>
    /// Un passage : ajoute le temps écoulé depuis le précédent à chaque limite de <paramref name="activeIds"/>
    /// (celles en cours d'usage), puis renvoie les notifications à faire. <paramref name="paused"/> (verrou de
    /// révision, bypass) : rien n'est compté ni signalé — le temps écoulé pendant la pause n'est jamais rattrapé.
    /// </summary>
    public IReadOnlyList<LimitEvent> Update(IReadOnlyList<FocusLimit> limits, IReadOnlySet<string> activeIds, DateTimeOffset now, bool paused)
    {
        RollDay(now);
        var elapsed = _last is { } last ? Clamp(now - last) : TimeSpan.Zero;
        _last = now;
        var events = new List<LimitEvent>();
        if (paused) return events;

        foreach (var limit in limits)
        {
            var cap = limit.Minutes * 60.0;
            var used = _seconds.GetValueOrDefault(limit.Id);
            if (activeIds.Contains(limit.Id) && used < cap)
            {
                used = Math.Min(cap, used + elapsed.TotalSeconds);
                _seconds[limit.Id] = used;
            }

            var remaining = cap - used;
            if (remaining <= 0)
            {
                _warned.Add(limit.Id);
                if (_exhausted.Add(limit.Id)) events.Add(new LimitEvent(LimitEventKind.Exhausted, limit, 0));
                continue;
            }

            // La limite a pu être augmentée en cours de journée : on réarme alors les deux notifications.
            _exhausted.Remove(limit.Id);
            if (remaining <= Math.Min(WarnSeconds, cap / 2))
            {
                if (_warned.Add(limit.Id)) events.Add(new LimitEvent(LimitEventKind.Warning, limit, (int)Math.Ceiling(remaining / 60)));
            }
            else
            {
                _warned.Remove(limit.Id);
            }
        }
        return events;
    }

    public double UsedSeconds(FocusLimit limit) => _seconds.GetValueOrDefault(limit.Id);

    public double RemainingSeconds(FocusLimit limit) => Math.Max(0, limit.Minutes * 60.0 - UsedSeconds(limit));

    /// <summary>Les limites dont le temps du jour est écoulé : celles à bloquer MAINTENANT.</summary>
    public HashSet<string> ExhaustedIds(IReadOnlyList<FocusLimit> limits) =>
        limits.Where(l => UsedSeconds(l) >= l.Minutes * 60.0).Select(l => l.Id).ToHashSet();

    public LimitUsage Snapshot() => new(_day, new Dictionary<string, double>(_seconds), _warned.ToList(), _exhausted.ToList());

    private void RollDay(DateTimeOffset now)
    {
        var today = DayKey(now);
        if (today == _day) return;
        _day = today;
        _seconds = new Dictionary<string, double>();
        _warned = new HashSet<string>();
        _exhausted = new HashSet<string>();
    }

    private static TimeSpan Clamp(TimeSpan elapsed) => elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed > MaxStep ? MaxStep : elapsed;
}
