using System.Text.Json;
using System.Text.RegularExpressions;
using NemoPc.Core.Models;

namespace NemoPc.Core.Focus;

/// <summary>Ce que l'app doit faire quand le site Nemo (ou un lien cliqué dans l'app) demande une ouverture.</summary>
public enum OpenKind { Window, Planning, Jalons, Exercise, Session }

/// <param name="Route">« exercise » ou « fiche » (Kind = Exercise seulement)</param>
/// <param name="ExerciseId">16 caractères hexadécimaux en minuscules (Kind = Exercise seulement)</param>
/// <param name="Step">étape demandée (?step=n), si présente et raisonnable</param>
public sealed record OpenTarget(OpenKind Kind, string? Route = null, string? ExerciseId = null, int? Step = null)
{
    /// <summary>L'adresse de l'exercice sur le serveur configuré (jamais une adresse venue de la requête). Null si ce n'est pas un exercice.</summary>
    public string? ExerciseUrl(string serverUrl)
    {
        if (Kind != OpenKind.Exercise || Route is null || ExerciseId is null || !Uri.TryCreate(serverUrl, UriKind.Absolute, out var server)) return null;
        var url = $"{server.GetLeftPart(UriPartial.Authority)}{server.AbsolutePath.TrimEnd('/')}/{Route}/{ExerciseId}";
        return Step is { } step ? $"{url}?step={step}" : url;
    }
}

/// <summary>
/// Valide le chemin que le site demande d'ouvrir (corps JSON <c>{"path":"/exercise/&lt;16 hex&gt;?step=n"}</c> du point <c>/open</c>).
/// Liste blanche stricte : « / », « /planning », « /jalons », « /exercise/&lt;id&gt; » et « /fiche/&lt;id&gt; » ; jamais une adresse complète,
/// jamais un chemin libre. Seul le paramètre <c>step</c> est gardé, les autres (dont <c>key</c>) sont ignorés : l'app a son propre jeton. Pure, testable.
/// </summary>
public static partial class LocalOpenRequest
{
    private const int MaxPathLength = 200;

    [GeneratedRegex(@"^(?<p>/(?:(?<route>exercise|fiche)/(?<id>[0-9a-fA-F]{16})|planning|jalons)?)/?(?:\?(?<q>[A-Za-z0-9_=&.%\-]{0,150}))?$")]
    private static partial Regex PathPattern();

    /// <summary>Le corps JSON de la requête. Vide ou sans « path » = ouverture de la fenêtre principale (ancien site). Illisible ou refusé = null.</summary>
    public static OpenTarget? ParseBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return new OpenTarget(OpenKind.Window);
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("path", out var path)) return new OpenTarget(OpenKind.Window);
            return path.ValueKind == JsonValueKind.String ? ParsePath(path.GetString()) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Un chemin du site (« /exercise/1c04d0aa3d584e94?step=3 »). Null s'il n'est pas dans la liste blanche.</summary>
    public static OpenTarget? ParsePath(string? path)
    {
        if (path is null || path.Length is 0 or > MaxPathLength) return null;
        var m = PathPattern().Match(path);
        if (!m.Success || m.Value.Length != path.Length) return null; // « $ » accepterait un \n final
        var step = StepOf(m.Groups["q"].Value);
        if (m.Groups["id"].Success)
            return new OpenTarget(OpenKind.Exercise, m.Groups["route"].Value, m.Groups["id"].Value.ToLowerInvariant(), step);
        return m.Groups["p"].Value switch
        {
            "/planning" => new OpenTarget(OpenKind.Planning),
            "/jalons" => new OpenTarget(OpenKind.Jalons),
            _ => new OpenTarget(OpenKind.Session)
        };
    }

    private static int? StepOf(string query)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv[0] == "step" && kv.Length == 2 && kv[1].Length is > 0 and <= 3 && kv[1].All(char.IsAsciiDigit)) return int.Parse(kv[1]);
        }
        return null;
    }
}

/// <summary>Le résultat d'une demande d'ouverture : ce qui a été lancé (« exercise », « planning », « session », « window »), ou le refus.</summary>
public sealed record OpenOutcome(string? Launched, string? Error = null)
{
    public bool Ok => Launched is not null;
    public static OpenOutcome Refused(string error) => new(null, error);

    /// <summary>La réponse JSON du point /open.</summary>
    public string ToJson() => Ok
        ? JsonSerializer.Serialize(new { ok = true, launched = Launched })
        : JsonSerializer.Serialize(new { ok = false, error = Error });
}

/// <summary>La décision pure : que lancer pour cette cible, selon le verrou et la prochaine séance prévue.</summary>
public static class LocalOpenPlanner
{
    /// <summary>Une séance qui commence dans moins de ce délai (ou déjà en cours) est lancée par le lien « / ».</summary>
    public static readonly TimeSpan SessionLeadTime = TimeSpan.FromMinutes(30);

    /// <param name="locked">un verrou de révision est en cours : seule la fenêtre principale s'ouvre (comme avant), jamais une autre séance par-dessus</param>
    /// <param name="next">la prochaine séance prévue non traitée (SessionScheduler.Next)</param>
    /// <param name="startsNext">remplie si le résultat est « session » : la séance à lancer</param>
    public static OpenOutcome Decide(OpenTarget target, bool locked, PlanSession? next, DateTimeOffset now, out PlanSession? startsNext)
    {
        startsNext = null;
        switch (target.Kind)
        {
            case OpenKind.Exercise:
                return locked ? OpenOutcome.Refused("locked") : new OpenOutcome("exercise");
            case OpenKind.Planning:
                return new OpenOutcome("planning");
            case OpenKind.Session:
                if (!locked && next is not null && next.EndsAt > now && next.StartsAt - now <= SessionLeadTime)
                {
                    startsNext = next;
                    return new OpenOutcome("session");
                }
                return new OpenOutcome("window");
            default:
                return new OpenOutcome("window");
        }
    }
}
