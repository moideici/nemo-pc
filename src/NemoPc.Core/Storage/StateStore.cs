using System.Text.Json;
using NemoPc.Core.Focus;
using NemoPc.Core.Models;

namespace NemoPc.Core.Storage;

/// <summary>Le dernier exercice affiché (construit par Claude, ou repris) : de quoi reprendre le PC verrouillé
/// dessus après une mise en veille/fermeture, plutôt que d'en reconstruire un autre.</summary>
/// <param name="ServerUrl">Le serveur configuré quand le verrou a commencé : un verrou repris après un redémarrage de l'app reste sur ce serveur
/// (voir <see cref="AppConfig.PinnedServerForResume"/>). Null pour un état écrit par une version d'avant le 16/11/2026.</param>
public sealed record ResumableSession(PlanSession Session, string ExerciseUrl, DateTimeOffset SavedAt, string? ServerUrl = null);

/// <summary>Même chose que <see cref="ResumableSession"/>, mais pour une session « Réviser maintenant » (pas de
/// <see cref="PlanSession"/> : ni créneau ni verrou).</summary>
public sealed record FreeResumable(BuildReason Reason, string ExerciseUrl, DateTimeOffset SavedAt, bool Unstarted = false, DateTimeOffset? Deadline = null)
{
    /// <summary>Une session COMMENCÉE se reprend dans les 2 heures ; une session construite mais dont la PREMIÈRE question n'a même pas été faite reste « en stock » 36 heures (la reconstruire coûte du temps et de l'IA pour rien).</summary>
    public static readonly TimeSpan StartedLifetime = TimeSpan.FromHours(2);
    public static readonly TimeSpan UnstartedLifetime = TimeSpan.FromHours(36);

    public bool IsFresh(DateTimeOffset now) => now - SavedAt < (Unstarted ? UnstartedLifetime : StartedLifetime);

    /// <summary>Une reprise ne renouvelle pas la durée : l'échéance est conservée même après redémarrage.</summary>
    public TimeSpan Remaining(DateTimeOffset now, int requestedMinutes)
    {
        var maximum = TimeSpan.FromMinutes(Scheduling.SessionDuration.Clamp(requestedMinutes));
        if (Deadline is not { } deadline) return maximum; // ancien état sans échéance
        var remaining = deadline - now;
        return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining < maximum ? remaining : maximum;
    }
}

/// <summary>Un exercice construit en trop (pré-construction en arrière-plan divergée par une personnalisation,
/// voir SessionRunner) : gardé de côté au lieu d'être jeté, pour servir à UNE AUTRE session du même jour plutôt
/// que d'en reconstruire une pour rien.</summary>
public sealed record SpareExercise(string ExerciseUrl, DateTimeOffset SavedAt);

/// <summary>
/// Le filet de secours hors ligne : un exercice du chemin froid (cartes dues, sans IA — voir
/// <c>RefreshReserveExerciseAsync</c>), pré-visité pour que le service worker de nemo-https le mette en cache.
/// Utilisé SEULEMENT si la construction d'une session (Claude) échoue totalement sans rien avoir publié — jamais
/// à la place d'une vraie session normalement construite.
/// </summary>
/// <param name="Cached">Faux tant que la page n'a pas été chargée une fois : la mise en cache est retentée, sans redemander la séance.</param>
public sealed record ReserveExercise(string ExerciseUrl, DateTimeOffset CachedAt, bool Cached = true);

/// <summary>Les derniers réglages du verrouillage reçus du serveur (interrupteur, pause de /planning), gardés d'un
/// lancement à l'autre : sans ça, un PC redémarré hors ligne pendant une pause reprendrait le verrouillage normal
/// jusqu'à la première synchronisation réussie.</summary>
public sealed record LockPrefs(bool LockEnabled, DateTimeOffset? PausedUntil);

/// <summary>2 bypass de 5 min par jour pour une urgence pendant un mode concentration (voir FocusRunner) —
/// se rechargent chaque jour. <see cref="Date"/> (jour LOCAL, "yyyy-MM-dd") détecte le changement de jour.</summary>
public sealed record FocusBypassState(string Date, int Used);

/// <summary>
/// Ce que l'app retient d'un lancement à l'autre : quelles sessions sont déjà traitées (terminées ou terminées par
/// l'heure) et quelles sont déjà annoncées. Sans ça, redémarrer l'app en pleine session la reverrouillerait
/// indéfiniment, ou refairait la notification de chaque session.
/// </summary>
public sealed class StateStore
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private readonly string _path;
    private readonly object _gate = new();
    private State _state;

    /// <summary>Chiffrement du fichier (DPAPI dans l'app, voir AppPaths) : une modification à la main (« session traitée », réglages du
    /// verrou) ne se déchiffre plus et l'état repart de zéro — donc AVEC les verrous (critique sécurité tour 2). Null = JSON en clair (tests).</summary>
    public static ISecretProtector? DefaultProtector { get; set; }
    /// <summary>En-tête d'un fichier chiffré.</summary>
    public const string ProtectedPrefix = "NEMO-STATE-1:";
    private readonly ISecretProtector? _protector;

    public StateStore(string path, ISecretProtector? protector = null)
    {
        _path = path;
        _protector = protector ?? DefaultProtector;
        _state = Load(path, _protector);
    }

    /// <summary>Marqueur posé au premier enregistrement chiffré : ensuite, un fichier en clair n'est plus accepté (sinon il suffirait de
    /// réécrire le JSON en clair). Avant (mise à jour depuis une version sans chiffrement) : le JSON en clair est repris une fois.</summary>
    private static string MarkerOf(string path) => path + ".protected";

    public IReadOnlySet<string> Handled { get { lock (_gate) return _state.Handled.Keys.ToHashSet(); } }
    public IReadOnlySet<string> Warned { get { lock (_gate) return _state.Warned.Keys.ToHashSet(); } }

    public void MarkHandled(string sessionId, DateTimeOffset now) => Mutate(s => s.Handled[sessionId] = now, now);
    public void MarkWarned(string sessionId, DateTimeOffset now) => Mutate(s => s.Warned[sessionId] = now, now);

    public ResumableSession? LoadResumable() { lock (_gate) return _state.Resumable; }
    public void SaveResumable(ResumableSession resumable) => Mutate(s => s.Resumable = resumable, DateTimeOffset.Now);
    public void ClearResumable() => Mutate(s => s.Resumable = null, DateTimeOffset.Now);

    public FreeResumable? LoadFreeResumable() { lock (_gate) return _state.FreeResumable; }
    public void SaveFreeResumable(FreeResumable resumable) => Mutate(s => s.FreeResumable = resumable, DateTimeOffset.Now);
    public void ClearFreeResumable() => Mutate(s => s.FreeResumable = null, DateTimeOffset.Now);

    public SpareExercise? LoadSpareExercise() { lock (_gate) return _state.Spare; }
    public void SaveSpareExercise(SpareExercise spare) => Mutate(s => s.Spare = spare, DateTimeOffset.Now);
    public void ClearSpareExercise() => Mutate(s => s.Spare = null, DateTimeOffset.Now);

    public ReserveExercise? LoadReserveExercise() { lock (_gate) return _state.Reserve; }
    public void SaveReserveExercise(ReserveExercise reserve) => Mutate(s => s.Reserve = reserve, DateTimeOffset.Now);
    /// <summary>Dernière génération par l'IA demandée pour la réserve (voir <c>ReservePolicy</c>).</summary>
    public DateTimeOffset? LastReserveAiAttempt { get { lock (_gate) return _state.ReserveAiAttempt; } }
    public void SaveReserveAiAttempt(DateTimeOffset at) => Mutate(s => s.ReserveAiAttempt = at, at);

    /// <summary>Le temps déjà passé aujourd'hui sur chaque site/app limité (voir <see cref="LimitTracker"/>) :
    /// sans ça, redémarrer l'app remettrait tous les compteurs à zéro.</summary>
    public LimitUsage? LoadLimitUsage() { lock (_gate) return _state.LimitUsage; }
    public void SaveLimitUsage(LimitUsage usage) => Mutate(s => s.LimitUsage = usage, DateTimeOffset.Now);

    /// <summary>Le jour ("yyyy-MM-dd", local) où la révision du jour a déjà été proposée : une seule notification par jour.</summary>
    public string? LastReviewNotified { get { lock (_gate) return _state.LastReviewNotified; } }
    public void SaveLastReviewNotified(string day) => Mutate(s => s.LastReviewNotified = day, DateTimeOffset.Now);

    /// <summary>Dernier rappel « Blocage inactif » par problème (voir <c>LockSetupCheck</c>) : un redémarrage ne le répète pas.</summary>
    public DateTimeOffset? SetupNoticeAt(string key) { lock (_gate) return _state.SetupNotices.TryGetValue(key, out var at) ? at : null; }
    public void MarkSetupNotice(string key, DateTimeOffset now) => Mutate(s => s.SetupNotices[key] = now, now);

    /// <summary>Vrai = utiliser l'ancien long prompt au lieu des commandes courtes /nemo-prompt-… (repli, menu du tray).</summary>
    public bool LongPrompts { get { lock (_gate) return _state.LongPrompts; } }
    public void SetLongPrompts(bool value) => Mutate(s => s.LongPrompts = value, DateTimeOffset.Now);

    /// <summary>Le modèle demandé à l'assistant (et l'effort chez Claude) : réglages de l'élève, voir <see cref="Assistants.ModelPrefs"/>.</summary>
    public Assistants.ModelPrefs ModelPrefs { get { lock (_gate) return (_state.ModelPrefs ?? Assistants.ModelPrefs.Default).Normalized(); } }
    public void SetModelPrefs(Assistants.ModelPrefs value) => Mutate(s => s.ModelPrefs = value.Normalized(), DateTimeOffset.Now);

    /// <summary>Les réglages de l'IA native (fournisseur des sessions, modèle et effort par fournisseur, Phiby) : voir <see cref="Ai.AiPrefs"/>.</summary>
    public Ai.AiPrefs AiPrefs { get { lock (_gate) return (_state.AiPrefs ?? Ai.AiPrefs.Default).Normalized(); } }
    public void SetAiPrefs(Ai.AiPrefs value) => Mutate(s => s.AiPrefs = value.Normalized(), DateTimeOffset.Now);

    /// <summary>La dernière version dont la mise à jour a été annoncée : une notification par version.</summary>
    public string? UpdateNotified { get { lock (_gate) return _state.UpdateNotified; } }
    public void SaveUpdateNotified(string version) => Mutate(s => s.UpdateNotified = version, DateTimeOffset.Now);

    /// <summary>La détection des contrôles par l'assistant (en arrière-plan, une fois par jour) : dernière fois réussie, et dernier essai (réussi ou non).</summary>
    public DateTimeOffset? LastExamScan { get { lock (_gate) return _state.LastExamScan; } }
    public DateTimeOffset? LastExamScanAttempt { get { lock (_gate) return _state.LastExamScanAttempt; } }
    public void SaveExamScanAttempt(DateTimeOffset at) => Mutate(s => s.LastExamScanAttempt = at, at);
    public void SaveExamScanDone(DateTimeOffset at) => Mutate(s => { s.LastExamScan = at; s.LastExamScanAttempt = at; }, at);

    /// <summary>L'élève a décoché « Démarrer avec Windows » dans le menu : l'app ne le réactive plus d'elle-même. Tant que ce
    /// n'est pas le cas, elle réessaie à chaque lancement (le premier essai avait échoué faute de droits : voir AutostartTask).</summary>
    public bool AutostartOptOut { get { lock (_gate) return _state.AutostartOptOut; } }
    public void SetAutostartOptOut(bool value) => Mutate(s => s.AutostartOptOut = value, DateTimeOffset.Now);

    /// <summary>Choix local explicite, indépendant des anciens réglages reçus du serveur.</summary>
    public bool SessionLockOptIn { get { lock (_gate) return _state.SessionLockOptIn; } }
    public void SetSessionLockOptIn(bool value)
    {
        lock (_gate) { _state.SessionLockOptIn = value; Save(); } // ne purge pas l'historique en changeant ce choix
    }

    public LockPrefs? LoadLockPrefs() { lock (_gate) return _state.LockPrefs; }
    public void SaveLockPrefs(LockPrefs prefs) => Mutate(s => s.LockPrefs = prefs, DateTimeOffset.Now);

    /// <summary>Identifiant STABLE de CE PC (verrou partagé entre plusieurs PC, voir pcLink.js côté serveur) :
    /// généré une seule fois puis conservé — jamais recalculé à chaque lancement, sinon le serveur ne distinguerait
    /// plus "le même PC qui a redémarré" de "un nouveau PC".</summary>
    public string DeviceId
    {
        get
        {
            lock (_gate)
            {
                if (_state.DeviceId is { Length: > 0 } existing) return existing;
            }
            var generated = Guid.NewGuid().ToString("N");
            Mutate(s => s.DeviceId ??= generated, DateTimeOffset.Now);
            lock (_gate) return _state.DeviceId!;
        }
    }

    private const int MaxFocusBypassPerDay = 2;

    /// <summary>Bypass restants aujourd'hui (sans en consommer) — pour l'affichage tray.</summary>
    public int FocusBypassRemaining(DateTimeOffset now)
    {
        lock (_gate)
        {
            var today = now.ToString("yyyy-MM-dd");
            var used = _state.FocusBypass?.Date == today ? _state.FocusBypass.Used : 0;
            return Math.Max(0, MaxFocusBypassPerDay - used);
        }
    }

    /// <summary>Consomme un bypass s'il en reste aujourd'hui (le compteur d'un autre jour repart de zéro).
    /// Renvoie faux si déjà épuisés.</summary>
    public bool TryUseFocusBypass(DateTimeOffset now)
    {
        var today = now.ToString("yyyy-MM-dd");
        var success = false;
        Mutate(s =>
        {
            var used = s.FocusBypass?.Date == today ? s.FocusBypass.Used : 0;
            if (used >= MaxFocusBypassPerDay) return;
            s.FocusBypass = new FocusBypassState(today, used + 1);
            success = true;
        }, now);
        return success;
    }

    /// <summary>Note un bypass accordé par le SERVEUR (compteur par profil) dans le compteur local, qui reste le repli
    /// quand le serveur est injoignable. Plafonné à 2 : jamais un compteur négatif ni absurde.</summary>
    public void RecordFocusBypass(DateTimeOffset now)
    {
        var today = now.ToString("yyyy-MM-dd");
        Mutate(s =>
        {
            var used = s.FocusBypass?.Date == today ? s.FocusBypass.Used : 0;
            s.FocusBypass = new FocusBypassState(today, Math.Min(MaxFocusBypassPerDay, used + 1));
        }, now);
    }

    private void Mutate(Action<State> change, DateTimeOffset now)
    {
        lock (_gate)
        {
            change(_state);
            Prune(_state, now);
            Save();
        }
    }

    private static void Prune(State state, DateTimeOffset now)
    {
        foreach (var dict in new[] { state.Handled, state.Warned })
            foreach (var old in dict.Where(kv => now - kv.Value > Retention).Select(kv => kv.Key).ToList())
                dict.Remove(old);
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        var json = JsonSerializer.Serialize(_state);
        if (_protector is not null)
        {
            File.WriteAllText(temp, ProtectedPrefix + Convert.ToBase64String(_protector.Protect(System.Text.Encoding.UTF8.GetBytes(json))));
            if (!File.Exists(MarkerOf(_path))) File.WriteAllText(MarkerOf(_path), "1");
        }
        else File.WriteAllText(temp, json);
        File.Move(temp, _path, overwrite: true);
    }

    private static State Load(string path, ISecretProtector? protector)
    {
        try
        {
            if (!File.Exists(path)) return new State();
            var text = File.ReadAllText(path);
            if (text.StartsWith(ProtectedPrefix, StringComparison.Ordinal))
            {
                if (protector is null) return new State();
                var plain = protector.Unprotect(Convert.FromBase64String(text[ProtectedPrefix.Length..]));
                return JsonSerializer.Deserialize<State>(System.Text.Encoding.UTF8.GetString(plain)) ?? new State();
            }
            // JSON en clair : accepté sans chiffrement (tests), ou une seule fois à la mise à jour ; réécrit à la main ensuite = ignoré.
            if (protector is not null && File.Exists(MarkerOf(path))) return new State();
            return JsonSerializer.Deserialize<State>(text) ?? new State();
        }
        catch (Exception ex) when (ex is JsonException or IOException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            return new State(); // fichier abîmé ou modifié : on repart de zéro (verrous compris) plutôt que de planter au démarrage
        }
    }

    private sealed class State
    {
        public Dictionary<string, DateTimeOffset> Handled { get; set; } = new();
        public Dictionary<string, DateTimeOffset> Warned { get; set; } = new();
        public Dictionary<string, DateTimeOffset> SetupNotices { get; set; } = new();
        public ResumableSession? Resumable { get; set; }
        public FreeResumable? FreeResumable { get; set; }
        public SpareExercise? Spare { get; set; }
        public ReserveExercise? Reserve { get; set; }
        public DateTimeOffset? ReserveAiAttempt { get; set; }
        public LimitUsage? LimitUsage { get; set; }
        public FocusBypassState? FocusBypass { get; set; }
        public LockPrefs? LockPrefs { get; set; }
        public bool SessionLockOptIn { get; set; }
        public string? DeviceId { get; set; }
        public string? LastReviewNotified { get; set; }
        public bool LongPrompts { get; set; }
        public Assistants.ModelPrefs? ModelPrefs { get; set; }
        public Ai.AiPrefs? AiPrefs { get; set; }
        public DateTimeOffset? LastExamScan { get; set; }
        public DateTimeOffset? LastExamScanAttempt { get; set; }
        public string? UpdateNotified { get; set; }
        public bool AutostartOptOut { get; set; }
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? OtherFields { get; set; }
    }
}
