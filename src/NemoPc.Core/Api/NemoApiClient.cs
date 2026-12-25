using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NemoPc.Core.Ai;
using NemoPc.Core.EcoleDirecte;
using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Api;

public sealed class NemoApiException : Exception
{
    public NemoApiException(int status, string message) : base(message) => Status = status;

    /// <summary>Code HTTP, ou 0 pour une panne réseau (serveur injoignable, délai dépassé).</summary>
    public int Status { get; }
}

/// <summary>Le client de l'API de nemo-https (planning et démarrage de session).</summary>
public sealed class NemoApiClient : IGenerationLeaseClient, IGenerationJobsApi
{
    private readonly HttpClient _http;
    private readonly AppConfig _config;

    public NemoApiClient(HttpClient http, AppConfig config)
    {
        _http = http;
        _config = config;
    }

    public Task<Plan> GetPlanAsync(int days, CancellationToken ct = default) =>
        SendAsync<Plan>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/plan?days={days}"), Plan.Json, ct);

    /// <summary>Réclame ou renouvelle le seul bail qui autorise un appel IA pour ce profil sur ses appareils.</summary>
    public Task<GenerationLeaseResponse> ClaimOrRenewGenerationLeaseAsync(string deviceId, string leaseId, CancellationToken ct = default) =>
        SendAsync<GenerationLeaseResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/generate/lease")
        {
            Content = JsonContent.Create(new { device = "pc", deviceId, leaseId })
        }, Plan.Json, ct);

    /// <summary>Libère le bail sans affecter celui d'un autre appel ou appareil.</summary>
    public async Task<bool> ReleaseGenerationLeaseAsync(string deviceId, string leaseId, CancellationToken ct = default) =>
        (await SendAsync<ReleaseResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/generate/lease/release")
        {
            Content = JsonContent.Create(new { device = "pc", deviceId, leaseId })
        }, Plan.Json, ct).ConfigureAwait(false)).Released;

    // ---- EcoleDirecte lu par ce PC (nemo-https, src/ecoledirecte/pcRoutes.js) : réservé au compte administrateur ; les identifiants n'y passent jamais ----

    public Task<EdPushResult> PushEcoleDirecteAsync(string json, CancellationToken ct = default) =>
        EcoleDirecteAsync(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/ecoledirecte/pc") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") }, ct);

    /// <summary>Efface du serveur ce que le PC y a envoyé.</summary>
    public Task<EdPushResult> ForgetEcoleDirecteAsync(CancellationToken ct = default) =>
        EcoleDirecteAsync(new HttpRequestMessage(HttpMethod.Delete, $"{_config.ServerUrl}/api/ecoledirecte/pc"), ct);

    private async Task<EdPushResult> EcoleDirecteAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            await SendAsync<JsonElement>(request, Plan.Json, ct).ConfigureAwait(false);
            return new EdPushResult(true);
        }
        catch (NemoApiException ex)
        {
            return new EdPushResult(false, ex.Status == 404 ? "ton serveur Nemo n'a pas encore cette fonction (mise à jour du serveur en attente)." : ex.Message);
        }
    }

    /// <summary>Les notions à revoir aujourd'hui (révision espacée des listes algorithmiques).</summary>
    public Task<ReviewSummary> GetReviewTodayAsync(CancellationToken ct = default) =>
        SendAsync<ReviewSummary>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/review/today"), Plan.Json, ct);

    /// <summary>
    /// « Qui notifie la révision du jour ? » : le téléphone et ce PC lisent la même échéance, chacun annonçait donc la
    /// sienne. Le PREMIER appareil qui réclame (par jour) fait la notification ; vrai = c'est à nous. Une panne réseau lève
    /// une exception : l'appelant notifie alors quand même (mieux vaut un doublon qu'aucune notification).
    /// </summary>
    public async Task<bool> ClaimReviewNoticeAsync(string deviceId, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/notice/claim")
        {
            Content = JsonContent.Create(new { kind = "review", deviceId })
        };
        return (await SendAsync<NoticeClaimResponse>(request, Plan.Json, ct).ConfigureAwait(false)).Claimed;
    }

    /// <summary>« Qui notifie le préavis de CE créneau ? » (kind warn) : le téléphone lit le même planning. Même règle que la révision : le premier appareil qui réclame notifie ; panne = l'appelant notifie quand même.</summary>
    public async Task<bool> ClaimWarnNoticeAsync(string deviceId, string sessionId, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/notice/claim")
        {
            Content = JsonContent.Create(new { kind = "warn", sessionId, deviceId })
        };
        return (await SendAsync<NoticeClaimResponse>(request, Plan.Json, ct).ConfigureAwait(false)).Claimed;
    }

    /// <summary>Les préférences communes du profil (GET /api/me/prefs) : mode confort et heures calmes, réglés une fois sur le site.</summary>
    public async Task<SharedPrefs> GetPrefsAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/me/prefs");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new NemoApiException((int)response.StatusCode, ExtractError(body, response));
            return SharedPrefs.Parse(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
    }

    /// <summary>La progression des décors de fête du profil (préférences « decor:fête:année », écrites par le site quand l'élève répond). Serveur injoignable : exception, l'appelant garde sa copie.</summary>
    public async Task<Dictionary<string, Startup.DecorProgress>> GetDecorProgressAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/me/prefs");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new NemoApiException((int)response.StatusCode, ExtractError(body, response));
            return Startup.DecorProgress.ParsePrefs(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
    }

    /// <summary>« Mon espace » : les chiffres de l'accueil en une réponse (GET /api/me/overview). Un serveur plus ancien répond 404 : l'appelant garde l'accueil sans chiffres.</summary>
    public async Task<Overview> GetOverviewAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/me/overview");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new NemoApiException((int)response.StatusCode, ExtractError(body, response));
            return Overview.Parse(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
    }

    /// <summary>Le cahier de texte des derniers jours, une ligne par matière (GET /api/me/taught) : sert à pré-remplir « Ce qu'on a vu aujourd'hui ». Vide si EcoleDirecte n'est pas actif.</summary>
    public async Task<IReadOnlyList<TaughtItem>> GetTaughtAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/me/taught");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new NemoApiException((int)response.StatusCode, ExtractError(body, response));
            return TaughtItem.ParseAll(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
    }

    /// <summary>La dernière détection de contrôles par l'assistant (GET /api/exams/scan) : l'app la lance en arrière-plan une fois par jour et attend ce témoin.</summary>
    public async Task<ExamScanStatus> GetExamScanAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/exams/scan");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new NemoApiException((int)response.StatusCode, ExtractError(body, response));
            return ExamScanStatus.Parse(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
    }

    private sealed record NoticeClaimResponse(bool Claimed);

    /// <summary>Prépare la série de révision d'une liste (les notions dues, 20 au plus) et renvoie son adresse.</summary>
    public Task<StartedReview> StartReviewAsync(string? listId = null, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/review/start")
        {
            Content = JsonContent.Create(new { listId })
        };
        return SendAsync<StartedReview>(request, Plan.Json, ct);
    }

    /// <summary>Les plafonds internes corrigeables sur /planning (préavis, plafond de verrou, âges de confiance…).</summary>
    public Task<PlanConfig> GetPlanConfigAsync(CancellationToken ct = default) =>
        SendAsync<PlanConfig>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/plan/config"), Plan.Json, ct);

    /// <summary>
    /// L'interrupteur « Bloquer le PC pendant mes séances » : le réglage du SERVEUR (<c>settings.lockEnabled</c>, le même que sur le site, Moi et
    /// Planning). On n'envoie que lui (+ la fin d'une suspension quand on l'allume) ; le serveur refuse d'éteindre pendant une séance bloquée.
    /// </summary>
    public Task<PlanConfig> SetLockEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        object settings = enabled ? new { lockEnabled = true, pausedUntil = (string?)null } : new { lockEnabled = false };
        var request = new HttpRequestMessage(HttpMethod.Put, $"{_config.ServerUrl}/api/plan/config")
        {
            Content = JsonContent.Create(new { settings })
        };
        return SendAsync<PlanConfig>(request, Plan.Json, ct);
    }

    /// <summary>Règles et créneaux du mode concentration (voir /focus, focusPlan.js côté nemo-https).</summary>
    public Task<Core.Focus.FocusConfig> GetFocusConfigAsync(CancellationToken ct = default) =>
        SendAsync<Core.Focus.FocusConfig>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/focus/config"), Plan.Json, ct);

    /// <summary>
    /// Démarre une session de <paramref name="minutes"/> minutes MAINTENANT : notions dues (sans IA) ou parcours
    /// généré. Peut prendre plusieurs dizaines de secondes quand l'IA génère.
    /// </summary>
    /// <param name="noAi">Si vrai, jamais de repli sur l'IA quand rien n'est dû (<c>StartedSession.Kind == "none"</c>
    /// sans <c>ExerciseUrl</c>) — pour un appel en arrière-plan qui ne doit jamais consommer le quota quotidien.</param>
    public Task<StartedSession> StartSessionAsync(int minutes, bool noAi = false, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/plan/start")
        {
            Content = JsonContent.Create(new { minutes, noAi })
        };
        return SendAsync<StartedSession>(request, Plan.Json, ct);
    }

    /// <summary>Exercices/parcours publiés depuis <paramref name="since"/> — pour détecter qu'une session
    /// construite via une conversation Claude (MCP nemo) est prête, sans lire l'écran affiché.</summary>
    public async Task<IReadOnlyList<RecentExercise>> GetRecentExercisesAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        var url = $"{_config.ServerUrl}/api/exercises/recent?since={Uri.EscapeDataString(since.ToUniversalTime().ToString("O"))}";
        var response = await SendAsync<RecentExercisesResponse>(new HttpRequestMessage(HttpMethod.Get, url), Plan.Json, ct);
        return response.Exercises;
    }

    /// <summary>La séance pas commencée ou pas finie que le serveur propose de reprendre (GET /api/sessions, sans IA), ou null.</summary>
    public async Task<string?> GetUnfinishedSessionUrlAsync(CancellationToken ct = default) =>
        (await SendAsync<SessionsResponse>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/sessions"), Plan.Json, ct)).ToResume?.Url;

    private sealed record SessionsResponse(UnfinishedSession? ToResume);
    private sealed record UnfinishedSession(string Url);

    /// <summary>
    /// « Sync » toutes les 10 s : dit au serveur que ce PC est là (et dans quel état, voir
    /// <c>PcState.ToWire()</c>), reçoit les réglages du verrouillage à jour (interrupteur, pause) et, s'il y en a
    /// une, la demande « Commencer sur le PC » — remise une seule fois : le serveur la réclame à cet appel, les
    /// suivants renvoient <c>Request == null</c>.
    ///
    /// <paramref name="deviceId"/> + les trois paramètres <c>announce</c>/<c>publish</c>/<c>complete</c> coordonnent
    /// le verrou PARTAGE entre plusieurs PC (voir <see cref="ActiveLockInfo"/> et pcLink.js côté serveur) :
    ///  - <paramref name="announceSessionId"/> : ce PC verrouille MAINTENANT pour cette session (leader ou follower
    ///    selon la réponse).
    ///  - <paramref name="publishSessionId"/>/<paramref name="publishExerciseUrl"/> : le leader vient de construire
    ///    l'exercice.
    ///  - <paramref name="completeSessionId"/> : la session est terminée (n'importe quel PC peut l'annoncer).
    /// Tous facultatifs et combinables en un seul appel ; `activeLock` de la réponse reflète toujours l'état
    /// COURANT du verrou partagé pour ce `deviceId`, que l'un de ces trois ait été envoyé ou non (un PC qui ne
    /// demande rien peut ainsi découvrir un verrou déjà en cours ailleurs et le rejoindre).
    /// </summary>
    public Task<PcSyncResponse> SyncAsync(
        string state, string version, string? deviceId = null,
        string? announceSessionId = null,
        string? publishSessionId = null, string? publishExerciseUrl = null,
        string? completeSessionId = null,
        CancellationToken ct = default,
        bool active = false)
    {
        // `active` : l'élève est devant ce PC (clavier/souris il y a peu) — « Mes appareils », et la notification « prête » envoyée
        // seulement là où il est (voir nemo-https devices.js).
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/pc/sync")
        {
            Content = JsonContent.Create(new
            {
                state,
                version,
                deviceId,
                lockAnnounce = announceSessionId is null ? null : new { sessionId = announceSessionId },
                lockPublish = publishSessionId is null ? null : new { sessionId = publishSessionId, exerciseUrl = publishExerciseUrl },
                lockComplete = completeSessionId is null ? null : new { sessionId = completeSessionId },
                active
            })
        };
        return SendAsync<PcSyncResponse>(request, Plan.Json, ct);
    }

    /// <summary>Accuse réception d'une demande de démarrage : <c>started</c>, ou <c>refused</c> avec une raison
    /// (<see cref="NemoPc.Core.Remote.RemoteAck"/>). Le serveur répond <c>{"ok":true}</c> ; un « non » est une erreur.</summary>
    public async Task AckAsync(string id, string state, string? reason, string? detail, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/pc/ack")
        {
            Content = JsonContent.Create(new { id, state, reason, detail })
        };
        var response = await SendAsync<PcAckResponse>(request, Plan.Json, ct).ConfigureAwait(false);
        if (!response.Ok) throw new NemoApiException(409, "Accusé de réception refusé par le serveur (demande inconnue ou déjà accusée).");
    }

    // ---- Verrou unique (bail) et sorties d'urgence par profil : voir LockLease / EmergencyExits ----

    /// <param name="manual">L'élève a demandé ce verrou lui-même : un créneau déjà fait (voir <see cref="SlotPolicy"/>) ne l'empêche pas.</param>
    public Task<LeaseResponse> RequestLeaseAsync(string sessionId, string deviceId, DateTimeOffset endsAt, CancellationToken ct = default, bool manual = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/lock/lease")
        {
            Content = manual
                ? JsonContent.Create(new { sessionId, device = "pc", deviceId, endsAt = endsAt.ToUniversalTime().ToString("O"), manual = true })
                : JsonContent.Create(new { sessionId, device = "pc", deviceId, endsAt = endsAt.ToUniversalTime().ToString("O") })
        };
        return SendAsync<LeaseResponse>(request, Plan.Json, ct);
    }

    /// <summary>Signe de vie pendant un verrou (voir <see cref="LockHeartbeat"/>) : le serveur note un appareil muet pendant un créneau.</summary>
    public Task<HeartbeatResponse> LockHeartbeatAsync(string sessionId, string deviceId, CancellationToken ct = default) =>
        SendAsync<HeartbeatResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/lock/heartbeat") { Content = JsonContent.Create(new { sessionId, deviceId, device = "pc" }) }, Plan.Json, ct);

    /// <summary>Créneau partagé (voir <see cref="SlotPolicy"/>) : réclame le créneau pour ce PC — builder, waiter, ready ou done.</summary>
    /// <param name="endsAt">Fin du créneau (facultatif) : le serveur valide d'abord le créneau d'une séance suffisante faite plus tôt le même jour (rôle done).</param>
    public Task<SlotResponse> ClaimSlotAsync(string sessionId, string deviceId, CancellationToken ct = default, DateTimeOffset? endsAt = null) =>
        SendAsync<SlotResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/slot/claim") { Content = JsonContent.Create(new { sessionId, deviceId, device = "pc", endsAt = endsAt?.ToUniversalTime().ToString("O") }) }, Plan.Json, ct);

    /// <summary>Demande au serveur de préparer la séance du créneau (idempotent : prête ou déjà en route, rien de nouveau).</summary>
    public Task<SlotPreparation> PrepareSlotAsync(string sessionId, CancellationToken ct = default) =>
        SendAsync<SlotPreparation>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/slot/prepare") { Content = JsonContent.Create(new { sessionId }) }, Plan.Json, ct);

    /// <summary>L'état du créneau, sans rien réclamer.</summary>
    public Task<SlotResponse> GetSlotAsync(string sessionId, string deviceId, CancellationToken ct = default) =>
        SendAsync<SlotResponse>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/slot?sessionId={Uri.EscapeDataString(sessionId)}&deviceId={Uri.EscapeDataString(deviceId)}"), Plan.Json, ct);

    /// <summary>Le lien de la session générée ici, pour les autres appareils (le premier lien gagne).</summary>
    public Task<SlotResponse> PublishSlotAsync(string sessionId, string deviceId, string exerciseUrl, CancellationToken ct = default) =>
        SendAsync<SlotResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/slot/publish") { Content = JsonContent.Create(new { sessionId, deviceId, exerciseUrl }) }, Plan.Json, ct);

    /// <summary>La génération a échoué ici : un autre appareil peut la reprendre.</summary>
    public Task<ReleaseResponse> ReleaseSlotAsync(string sessionId, string deviceId, CancellationToken ct = default) =>
        SendAsync<ReleaseResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/slot/release") { Content = JsonContent.Create(new { sessionId, deviceId }) }, Plan.Json, ct);

    /// <summary>La session du créneau est finie ici : elle l'est partout. <paramref name="exerciseId"/> : la séance finie, que le serveur
    /// vérifie (statut confirmé, rattachée au créneau) avant de marquer le créneau CONFIRMÉ — seul un créneau confirmé libère les autres appareils.</summary>
    public Task<SlotResponse> DoneSlotAsync(string sessionId, string deviceId, CancellationToken ct = default, string? exerciseId = null) =>
        SendAsync<SlotResponse>(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/slot/done") { Content = JsonContent.Create(new { sessionId, deviceId, device = "pc", exerciseId }) }, Plan.Json, ct);

    /// <summary>La fin de la séance <paramref name="exerciseId"/> confirmée par le serveur (voir <see cref="SessionStatusPolicy"/>).</summary>
    public Task<SessionStatus> GetSessionStatusAsync(string exerciseId, CancellationToken ct = default) =>
        SendAsync<SessionStatus>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/session/{Uri.EscapeDataString(exerciseId)}/status"), Plan.Json, ct);

    public Task<ReleaseResponse> ReleaseLeaseAsync(string sessionId, string deviceId, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/lock/release")
        {
            Content = JsonContent.Create(new { sessionId, deviceId })
        };
        return SendAsync<ReleaseResponse>(request, Plan.Json, ct);
    }

    public Task<EmergencyStatus> GetEmergencyAsync(CancellationToken ct = default) =>
        SendAsync<EmergencyStatus>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/emergency"), Plan.Json, ct);

    public Task<EmergencyUseResponse> UseEmergencyAsync(string deviceId, string? sessionId, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/emergency/use")
        {
            Content = JsonContent.Create(new { deviceId, sessionId })
        };
        return SendAsync<EmergencyUseResponse>(request, Plan.Json, ct);
    }

    // ---- Génération en arrière-plan (contrat §3) et état des sources (contrat §6) : prêts, branchés derrière une détection (voir GenerationJobTracker) ----

    private static bool RouteMissing(int status) => status is 404 or 405 or 501;

    /// <summary>Le travail actif du profil. Une route absente (404…) ou une réponse qui n'est pas du JSON : <see cref="JobsSupport.Unavailable"/>, l'ancien chemin reste.</summary>
    public async Task<JobsProbe> GetActiveGenerationJobAsync(CancellationToken ct = default)
    {
        var (status, body) = await RawAsync(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/generation/jobs?active=1"), ct).ConfigureAwait(false);
        if (RouteMissing(status)) return new JobsProbe(JobsSupport.Unavailable, null);
        if (status is < 200 or >= 300) throw new NemoApiException(status, ExtractErrorText(body, status));
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("job", out var job)) return new JobsProbe(JobsSupport.Unavailable, null); // une page HTML ou un autre JSON : pas notre route
            return new JobsProbe(JobsSupport.Available, GenerationJob.Parse(doc.RootElement));
        }
        catch (JsonException)
        {
            return new JobsProbe(JobsSupport.Unavailable, null);
        }
    }

    public async Task<GenerationJob?> GetGenerationJobAsync(string id, CancellationToken ct = default)
    {
        var (status, body) = await RawAsync(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/generation/jobs/{Uri.EscapeDataString(id)}"), ct).ConfigureAwait(false);
        if (status == 404) return null;
        if (status is < 200 or >= 300) throw new NemoApiException(status, ExtractErrorText(body, status));
        try { using var doc = JsonDocument.Parse(body); return GenerationJob.Parse(doc.RootElement); }
        catch (JsonException) { return null; }
    }

    /// <summary>Crée un travail (corps identique à <c>/api/generate</c>) ; <paramref name="idempotencyKey"/> rend le rejeu sûr (200 au lieu de 202).</summary>
    public async Task<GenerationJob> CreateGenerationJobAsync(string bodyJson, string idempotencyKey, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/generation/jobs") { Content = new StringContent(bodyJson, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        var (status, body) = await RawAsync(request, ct).ConfigureAwait(false);
        if (status is < 200 or >= 300) throw new NemoApiException(status, ExtractErrorText(body, status));
        try { using var doc = JsonDocument.Parse(body); return GenerationJob.Parse(doc.RootElement) ?? throw new NemoApiException(status, "Réponse illisible du serveur."); }
        catch (JsonException) { throw new NemoApiException(status, "Réponse illisible du serveur."); }
    }

    public async Task<GenerationJob?> CancelGenerationJobAsync(string id, CancellationToken ct = default)
    {
        var (status, body) = await RawAsync(new HttpRequestMessage(HttpMethod.Post, $"{_config.ServerUrl}/api/generation/jobs/{Uri.EscapeDataString(id)}/cancel"), ct).ConfigureAwait(false);
        if (status == 404) return null;
        if (status is < 200 or >= 300) throw new NemoApiException(status, ExtractErrorText(body, status));
        try { using var doc = JsonDocument.Parse(body); return GenerationJob.Parse(doc.RootElement); }
        catch (JsonException) { return null; }
    }

    /// <summary><c>GET /api/me/sources</c> : l'état des cours et des devoirs. Null si le serveur ne connaît pas la route ou répond autre chose que ce contrat ; lève seulement pour une vraie panne.</summary>
    public async Task<SourcesInfo?> GetSourcesAsync(CancellationToken ct = default)
    {
        var (status, body) = await RawAsync(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/me/sources"), ct).ConfigureAwait(false);
        if (RouteMissing(status)) return null;
        if (status is < 200 or >= 300) throw new NemoApiException(status, ExtractErrorText(body, status));
        return SourcesInfo.Parse(body);
    }

    /// <summary>Envoie sans exiger un JSON ni un succès : le code et le corps, pour que l'appelant décide (détection d'une route absente). Une panne réseau lève <see cref="NemoApiException"/> (statut 0).</summary>
    private async Task<(int Status, string Body)> RawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
    }

    private static string ExtractErrorText(string body, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String) return error.GetString()!;
        }
        catch (JsonException)
        {
        }
        return $"Erreur HTTP {status}";
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, JsonSerializerOptions json, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Token);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new NemoApiException((int)response.StatusCode, ExtractError(body, response));
            try
            {
                return JsonSerializer.Deserialize<T>(body, json) ?? throw new JsonException("Réponse vide.");
            }
            catch (JsonException ex)
            {
                throw new NemoApiException((int)response.StatusCode, "Réponse illisible du serveur : " + ex.Message);
            }
        }
    }

    private static string ExtractError(string body, HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String) return error.GetString()!;
        }
        catch (JsonException)
        {
            // corps non JSON (page d'erreur) : on retombe sur le code HTTP
        }
        return $"Erreur HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
    }
}
