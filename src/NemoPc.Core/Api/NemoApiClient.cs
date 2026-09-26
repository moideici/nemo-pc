using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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
public sealed class NemoApiClient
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

    /// <summary>Les plafonds internes corrigeables sur /planning (préavis, plafond de verrou, âges de confiance…).</summary>
    public Task<PlanConfig> GetPlanConfigAsync(CancellationToken ct = default) =>
        SendAsync<PlanConfig>(new HttpRequestMessage(HttpMethod.Get, $"{_config.ServerUrl}/api/plan/config"), Plan.Json, ct);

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
