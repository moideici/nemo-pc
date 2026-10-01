using NemoPc.Core.Models;

namespace NemoPc.Core.Scheduling;

/// <summary>Dit à l'élève POURQUOI le planning n'est pas fiable (donc pourquoi aucun verrou ne viendra). Pur, sans effet.</summary>
public static class PlanReliability
{
    /// <summary>null si le planning est fiable (ou absent). Sinon la phrase du serveur (<c>reliableMessage</c>), ou à défaut une
    /// phrase d'après <c>reliableReason</c> — un ancien serveur n'envoie ni l'un ni l'autre.</summary>
    public static string? Message(Plan? plan)
    {
        if (plan is null || plan.Reliable) return null;
        if (!string.IsNullOrWhiteSpace(plan.ReliableMessage)) return plan.ReliableMessage!.Trim();
        return plan.ReliableReason switch
        {
            "timetable-stale" => "Ton emploi du temps du lycée n'a pas pu être relu depuis trop longtemps : pas de verrou tant que ce n'est pas rétabli.",
            "timetable-unavailable" => "Ton emploi du temps du lycée est indisponible : pas de verrou tant que ce n'est pas rétabli.",
            "timetable-failed-pause" => "La dernière lecture de ton emploi du temps a échoué : nouvel essai bientôt, pas de verrou en attendant.",
            "no-timetable" => "Aucun emploi du temps n'est connu : pas de verrou.",
            _ => "Planning non fiable (emploi du temps du lycée indisponible ou trop ancien) : pas de verrou."
        };
    }
}
