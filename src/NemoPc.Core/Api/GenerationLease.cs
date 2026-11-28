namespace NemoPc.Core.Api;

/// <summary>Réponse du bail partagé de génération IA pour le profil de l'élève.</summary>
public sealed record GenerationLeaseResponse(bool Granted, int? RetryAfterMs = null);

/// <summary>Coordination distante d'un appel IA entre les appareils d'un même profil.</summary>
public interface IGenerationLeaseClient
{
    Task<GenerationLeaseResponse> ClaimOrRenewGenerationLeaseAsync(string deviceId, string leaseId, CancellationToken ct = default);
    Task<bool> ReleaseGenerationLeaseAsync(string deviceId, string leaseId, CancellationToken ct = default);
}
