using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NemoPc.Core.Homework;

/// <summary>Une pièce jointe d'un devoir EcoleDirecte (le nom seulement : Jacob ne télécharge rien).</summary>
public sealed record HomeworkAttachment(string Name, long SizeBytes = 0);

/// <summary>
/// Un devoir lu dans EcoleDirecte (outil <c>list_homework</c> du serveur Nemo) : rien n'est inventé ici. <see cref="Due"/> = le jour pour lequel il est donné (null = sans date,
/// « pour la prochaine fois ») ; <see cref="RemoteDone"/> = ce qu'EcoleDirecte dit (lecture seule : Nemo n'écrit jamais là-bas) ; <see cref="SessionNote"/> = ce que le prof a fait en classe, s'il l'a écrit.
/// </summary>
public sealed record HomeworkItem(string Id, string Subject, string Text, IReadOnlyList<HomeworkAttachment> Attachments, DateOnly? Due, DateOnly? Given,
    bool RemoteDone, bool IsTest, bool SubmitOnline, string? SessionNote = null)
{
    /// <summary>Un titre court pour la liste : la première phrase de la consigne (80 caractères au plus), sinon la matière.</summary>
    [JsonIgnore]
    public string Title
    {
        get
        {
            var flat = string.Join(' ', Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (flat.Length == 0) return Subject.Length > 0 ? Subject : "Devoir";
            var end = flat.IndexOfAny(['.', '!', '?', ';']);
            var first = end is > 8 and < 120 ? flat[..(end + 1)].TrimEnd('.', ';') : flat;
            return first.Length <= 80 ? first : first[..79].TrimEnd() + "…";
        }
    }
}

/// <summary>L'état LOCAL d'un devoir (EcoleDirecte ne le sait pas) : à faire, en cours, fait, reporté.</summary>
public enum HomeworkStatus { Todo, Doing, Done, Postponed }

/// <summary>Une étape du plan d'un devoir (proposée par l'IA, modifiable) : une phrase courte, une durée estimée, cochée ou non.</summary>
public sealed record StepState(string Label, int Minutes, bool Done);

/// <summary>Une ligne du journal du devoir : palier d'aide demandé, essai confirmé, relecture, « bloqué »… Lisible par l'élève ; jamais envoyée à l'école.</summary>
public sealed record JournalEntry(DateTimeOffset At, string Kind, string Text);

/// <summary>Un devoir et tout ce que Jacob en sait, gardé sur le disque (fichier <c>jacob-devoirs.json</c>).</summary>
public sealed record TaskState
{
    public HomeworkStatus Status { get; init; } = HomeworkStatus.Todo;
    /// <summary>Report : le devoir revient dans la liste à cette date (jour local).</summary>
    public DateOnly? PostponedUntil { get; init; }
    public List<StepState> Steps { get; init; } = [];
    /// <summary>L'estimation de l'IA (somme des étapes de son plan), en minutes ; jamais présentée comme exacte.</summary>
    public int? EstimateMinutes { get; init; }
    /// <summary>Le temps réellement passé (minuteur de concentration), en secondes.</summary>
    public int SpentSeconds { get; init; }
    /// <summary>Le plus haut palier d'aide demandé (0 indice … 3 correction) ; -1 = aucun.</summary>
    public int Level { get; init; } = -1;
    /// <summary>« J'ai essayé par moi-même » : l'élève le dit ; ça ne suffit pas à débloquer la correction (voir <see cref="JacobLadder.HasRealAttempt"/>).</summary>
    public bool Tried { get; init; }
    /// <summary>Longueur du plus long essai écrit envoyé à Jacob (le texte, lui, n'est pas gardé ici).</summary>
    public int AttemptChars { get; init; }
    /// <summary>Jacob a vraiment lu le travail (fichier ouvert ou écran, droit accordé) pendant une vérification menée à son terme.</summary>
    public bool AttemptRead { get; init; }
    /// <summary>Une aide demandée mais pas arrivée au bout (arrêtée, échouée, app fermée) : « Reprendre » la repose au même endroit.</summary>
    public PendingHelp? Pending { get; init; }
    public List<JournalEntry> Journal { get; init; } = [];
    /// <summary>La dernière relecture par l'IA (résultat et remarques déjà corrigées).</summary>
    public StoredReview? Review { get; init; }
    /// <summary>Position choisie à la main dans son groupe (plus petit = plus haut).</summary>
    public int? Rank { get; init; }
    /// <summary>La notion « à revoir » a été envoyée à Nemo (une seule fois par devoir).</summary>
    public bool BlockedSent { get; init; }
    public DateTimeOffset Touched { get; init; }
}

/// <summary>L'aide interrompue : le palier demandé et, pour « Vérifier », l'essai écrit par l'élève.</summary>
public sealed record PendingHelp(int Level, string? Attempt = null);

/// <summary>Où en est une relecture, pour la page et pour le fichier.</summary>
public sealed record StoredReview(string State, ReviewResult? Result, IReadOnlyList<int> Resolved, DateTimeOffset At, string? Error = null, bool Seen = false);

public enum HomeworkGroup { Tomorrow, Week, Later, Done }

public static class HomeworkGroups
{
    public static string Label(HomeworkGroup group) => group switch
    {
        HomeworkGroup.Tomorrow => "Pour demain", HomeworkGroup.Week => "Cette semaine", HomeworkGroup.Later => "Plus tard", _ => "Fait"
    };

    /// <summary>Le statut RÉEL d'un devoir : ce que dit Nemo, sinon « fait » si EcoleDirecte le dit (un devoir rouvert localement reste rouvert).</summary>
    public static HomeworkStatus Effective(HomeworkItem item, TaskState? state, DateOnly today)
    {
        var local = state?.Status ?? HomeworkStatus.Todo;
        if (local == HomeworkStatus.Postponed && state?.PostponedUntil is { } until && until <= today) local = HomeworkStatus.Todo;
        // EcoleDirecte dit « fait » et l'élève n'a rien touché dans Jacob : fait (il peut le rouvrir, alors Jacob le sait : Touched).
        if (local == HomeworkStatus.Todo && item.RemoteDone && (state is null || state.Touched == default)) return HomeworkStatus.Done;
        return local;
    }

    /// <summary>Le groupe d'un devoir : fait, pour demain (ou en retard), cette semaine (7 jours), plus tard (ou sans date, ou reporté).</summary>
    public static HomeworkGroup Of(HomeworkItem item, HomeworkStatus status, DateOnly today)
    {
        if (status == HomeworkStatus.Done) return HomeworkGroup.Done;
        if (status == HomeworkStatus.Postponed || item.Due is null) return HomeworkGroup.Later;
        var days = item.Due.Value.DayNumber - today.DayNumber;
        return days <= 1 ? HomeworkGroup.Tomorrow : days <= 7 ? HomeworkGroup.Week : HomeworkGroup.Later;
    }

    /// <summary>
    /// L'ordre proposé (plan §4) : le plus proche d'abord, puis ce qui prépare un contrôle, puis le plus court. La main de l'élève (<see cref="TaskState.Rank"/>) l'emporte dans le groupe.
    /// </summary>
    public static int Compare(HomeworkItem a, HomeworkItem b, TaskState? sa, TaskState? sb, int minutesA, int minutesB, bool examA, bool examB)
    {
        if (sa?.Rank is { } ra && sb?.Rank is { } rb && ra != rb) return ra.CompareTo(rb);
        var due = (a.Due?.DayNumber ?? int.MaxValue).CompareTo(b.Due?.DayNumber ?? int.MaxValue);
        if (due != 0) return due;
        if ((examA || a.IsTest) != (examB || b.IsTest)) return (examA || a.IsTest) ? -1 : 1;
        var len = minutesA.CompareTo(minutesB);
        return len != 0 ? len : string.Compare(a.Id, b.Id, StringComparison.Ordinal);
    }
}

/// <summary>Lecture tolérante de la réponse de <c>list_homework</c> : un champ manquant ou d'un autre type donne une valeur vide, jamais une exception.</summary>
public static class HomeworkParser
{
    public const int MaxItems = 80;
    public const int MaxTextChars = 6000;

    public sealed record Parsed(IReadOnlyList<HomeworkItem> Items, bool Valid);

    public static Parsed Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Parsed([], false);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var list = root.ValueKind == JsonValueKind.Array ? root
                : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("homework", out var h) && h.ValueKind == JsonValueKind.Array ? h
                : default;
            if (list.ValueKind != JsonValueKind.Array) return new Parsed([], false);
            var items = new List<HomeworkItem>();
            var seen = new HashSet<string>();
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || items.Count >= MaxItems) continue;
                var subject = Str(e, "matiere") ?? Str(e, "subject") ?? "";
                var text = Clean(Str(e, "text") ?? "", MaxTextChars);
                var due = Day(Str(e, "date"));
                var remoteId = e.TryGetProperty("idDevoir", out var idv) ? idv.ToString() : "";
                var baseId = $"{due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "sans-date"}|{Fold(subject)}|{(remoteId.Length > 0 ? remoteId : ShortHash(text))}";
                var id = baseId;
                for (var n = 2; !seen.Add(id); n++) id = baseId + "#" + n;
                var attachments = new List<HomeworkAttachment>();
                if (e.TryGetProperty("attachments", out var atts) && atts.ValueKind == JsonValueKind.Array)
                    foreach (var a in atts.EnumerateArray().Take(12))
                    {
                        if (a.ValueKind == JsonValueKind.String && a.GetString() is { Length: > 0 } plain) attachments.Add(new HomeworkAttachment(Clean(plain, 120)));
                        else if (a.ValueKind == JsonValueKind.Object && (Str(a, "name") ?? Str(a, "libelle")) is { Length: > 0 } name)
                            attachments.Add(new HomeworkAttachment(Clean(name, 120), a.TryGetProperty("sizeBytes", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var bytes) ? bytes : 0));
                    }
                string? note = null;
                if (e.TryGetProperty("sessionContent", out var sc) && sc.ValueKind == JsonValueKind.Object && Str(sc, "text") is { Length: > 0 } sessionText) note = Clean(sessionText, 800);
                items.Add(new HomeworkItem(id, subject.Trim(), text, attachments, due, Day(Str(e, "given")), Flag(e, "done"), Flag(e, "isTest"), Flag(e, "submitOnline"), note));
            }
            return new Parsed(items, true);
        }
        catch (JsonException)
        {
            return new Parsed([], false);
        }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static DateOnly? Day(string? text) => DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string Clean(string text, int max)
    {
        var trimmed = text.Replace("\r\n", "\n").Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>La matière sans accents, minuscules, lettres et chiffres seulement : la clé de comparaison (« Maths » = « maths »).</summary>
    public static string Fold(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string ShortHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text) hash = (hash ^ c) * 16777619u;
        return hash.ToString("x");
    }
}
