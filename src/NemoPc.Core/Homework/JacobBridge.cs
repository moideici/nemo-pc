using System.Globalization;
using System.Text.Json;
using NemoPc.Core.Ai;
using NemoPc.Core.Startup;

namespace NemoPc.Core.Homework;

// Le pont entre la page de Jacob (Assets/Jacob, dans WebView2) et l'application, comme celui de Phiby mais VERSIONNÉ et FILTRÉ :
//  - page -> app : des commandes JSON {"v":1,"type":"…"} ; une version inconnue, un type inconnu, un champ hors bornes = refusé (null), jamais interprété ;
//  - app -> page : un état complet {"v":1,"type":"state",…} reconstruit par C# (aucune donnée n'est écrite en dur dans la page) et quelques messages légers.
// La page est du contenu : elle ne peut rien demander que cette liste de commandes, chacune bornée.

/// <summary>Ce que la page demande à l'application.</summary>
public abstract record JacobCommand
{
    public sealed record Ready : JacobCommand;
    public sealed record Refresh : JacobCommand;
    public sealed record Hide : JacobCommand;
    public sealed record OpenSettings : JacobCommand;
    public sealed record Stop : JacobCommand;
    public sealed record ResizeStart : JacobCommand;
    public sealed record ResizeEnd : JacobCommand;
    public sealed record Select(string Id) : JacobCommand;
    public sealed record SetLayout(string Mode) : JacobCommand;
    public sealed record SetStatus(string Id, HomeworkStatus Status) : JacobCommand;
    public sealed record StepToggle(string Id, int Index) : JacobCommand;
    public sealed record StepAdd(string Id, string Label, int Minutes) : JacobCommand;
    public sealed record StepRemove(string Id, int Index) : JacobCommand;
    public sealed record StepRename(string Id, int Index, string Label) : JacobCommand;
    public sealed record PlanAsk(string Id) : JacobCommand;
    public sealed record Ladder(string Id, int Level) : JacobCommand;
    public sealed record Tried(string Id, bool Value) : JacobCommand;
    /// <summary>L'essai écrit de l'élève, envoyé pour vérification.</summary>
    public sealed record Attempt(string Id, string Text) : JacobCommand;
    /// <summary>Reprendre l'aide interrompue, au même palier.</summary>
    public sealed record Resume(string Id) : JacobCommand;
    public sealed record Chat(string Id, string Text) : JacobCommand;
    public sealed record Finish(string Id) : JacobCommand;
    public sealed record Review(string Id) : JacobCommand;
    public sealed record Resolve(string Id, int Index, bool Value) : JacobCommand;
    public sealed record SubmitAnyway(string Id) : JacobCommand;
    public sealed record Blocked(string Id) : JacobCommand;
    public sealed record Right(string Key, bool Value) : JacobCommand;
    public sealed record AutoReview(bool Value) : JacobCommand;
    public sealed record Focus(string Id, int Seconds) : JacobCommand;
    public sealed record Move(string Id, int Direction) : JacobCommand;
    public sealed record OpenReview(string Id) : JacobCommand;
    public sealed record Link(string Url) : JacobCommand;
    /// <summary>L'assistant choisi dans la page : « auto » (natif) ou un site (le pont s'ouvre).</summary>
    public sealed record UseAssistant(string Id) : JacobCommand;
    /// <summary>« Voir ChatGPT / Claude » : montrer la page cachée du site.</summary>
    public sealed record ShowSite : JacobCommand;
}

public static class JacobBridge
{
    public const int Version = 1;

    /// <summary>Les types de message que la page peut envoyer (la liste blanche de <see cref="Parse"/>) : un test vérifie que la page n'en envoie pas d'autres et n'en laisse aucun sans usage.</summary>
    public static readonly IReadOnlyList<string> PageTypes =
    [
        "ready", "refresh", "hide", "settings", "stop", "resizeStart", "resizeEnd", "select", "layout", "status", "stepToggle", "stepAdd", "stepRemove", "stepRename", "planAsk", "ladder",
        "tried", "attempt", "resume", "chat", "finish", "review", "resolve", "submit", "blocked", "right", "autoReview", "focus", "move", "openReview", "link", "assistant", "showSite"
    ];

    public const int MaxMessageChars = 8000;
    public const int MaxChatChars = 2000;

    /// <summary>Lit un message de la page. Null = refusé (JSON illisible, version autre que 1, type inconnu, champ manquant ou hors bornes) ; rien n'est exécuté.</summary>
    public static JacobCommand? Parse(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxMessageChars) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || Int(r, "v") != Version || Str(r, "type") is not { } type) return null;
            string? Id() => Str(r, "id") is { Length: > 0 and <= 220 } id && id.All(c => !char.IsControl(c)) ? id : null;
            string? Mode() => Str(r, "mode") is "quart" or "moitie" or "atelier" or "auto" ? Str(r, "mode") : null;
            int? Range(string name, int min, int max) => Int(r, name) is { } n && n >= min && n <= max ? n : null;
            return type switch
            {
                "ready" => new JacobCommand.Ready(),
                "refresh" => new JacobCommand.Refresh(),
                "hide" => new JacobCommand.Hide(),
                "settings" => new JacobCommand.OpenSettings(),
                "stop" => new JacobCommand.Stop(),
                "resizeStart" => new JacobCommand.ResizeStart(),
                "resizeEnd" => new JacobCommand.ResizeEnd(),
                "select" when Id() is { } id => new JacobCommand.Select(id),
                "layout" when Mode() is { } mode => new JacobCommand.SetLayout(mode),
                "status" when Id() is { } id && StatusOf(Str(r, "status")) is { } status => new JacobCommand.SetStatus(id, status),
                "stepToggle" when Id() is { } id && Idx(r) is { } i => new JacobCommand.StepToggle(id, i),
                "stepAdd" when Id() is { } id && Text(r, "label", 80) is { Length: >= 3 } label => new JacobCommand.StepAdd(id, label, Math.Clamp(Int(r, "minutes") ?? 10, 1, 90)),
                "stepRemove" when Id() is { } id && Idx(r) is { } i => new JacobCommand.StepRemove(id, i),
                "stepRename" when Id() is { } id && Idx(r) is { } i && Text(r, "label", 80) is { Length: >= 3 } label => new JacobCommand.StepRename(id, i, label),
                "planAsk" when Id() is { } id => new JacobCommand.PlanAsk(id),
                "ladder" when Id() is { } id && Range("level", 0, 3) is { } level => new JacobCommand.Ladder(id, level),
                "tried" when Id() is { } id => new JacobCommand.Tried(id, Bool(r, "value")),
                "attempt" when Id() is { } id && Text(r, "text", MaxChatChars) is { Length: > 0 } text => new JacobCommand.Attempt(id, text),
                "resume" when Id() is { } id => new JacobCommand.Resume(id),
                "chat" when Id() is { } id && Text(r, "text", MaxChatChars) is { Length: > 0 } text => new JacobCommand.Chat(id, text),
                "finish" when Id() is { } id => new JacobCommand.Finish(id),
                "review" when Id() is { } id => new JacobCommand.Review(id),
                "resolve" when Id() is { } id && Idx(r) is { } i => new JacobCommand.Resolve(id, i, Bool(r, "value")),
                "submit" when Id() is { } id => new JacobCommand.SubmitAnyway(id),
                "blocked" when Id() is { } id => new JacobCommand.Blocked(id),
                "right" when Str(r, "key") is { } key && JacobRights.Keys.Contains(key) => new JacobCommand.Right(key, Bool(r, "value")),
                "autoReview" => new JacobCommand.AutoReview(Bool(r, "value")),
                "focus" when Id() is { } id && Range("seconds", 1, 7200) is { } seconds => new JacobCommand.Focus(id, seconds),
                "move" when Id() is { } id && Range("dir", -1, 1) is { } dir and not 0 => new JacobCommand.Move(id, dir),
                "openReview" when Id() is { } id => new JacobCommand.OpenReview(id),
                "link" when Str(r, "url") is { Length: > 0 and <= 600 } url => new JacobCommand.Link(url),
                "showSite" => new JacobCommand.ShowSite(),
                "assistant" when Str(r, "id") is { } choice && (choice == "auto" || JacobSites.IsSite(choice)) => new JacobCommand.UseAssistant(choice),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static int? Idx(JsonElement e) => Int(e, "index") is { } i && i >= 0 && i <= 40 ? i : null;

    private static string Text(JsonElement e, string name, int max)
    {
        var flat = (Str(e, name) ?? "").Replace('\r', ' ').Trim();
        return flat.Length <= max ? flat : flat[..max];
    }

    private static HomeworkStatus? StatusOf(string? text) => text switch
    {
        "todo" => HomeworkStatus.Todo, "doing" => HomeworkStatus.Doing, "done" => HomeworkStatus.Done, "postponed" => HomeworkStatus.Postponed, _ => null
    };

    public static string StatusId(HomeworkStatus status) => status switch
    {
        HomeworkStatus.Doing => "doing", HomeworkStatus.Done => "done", HomeworkStatus.Postponed => "postponed", _ => "todo"
    };

    /// <summary>Un lien de la page : http(s) seulement (jamais un fichier, un script ou un autre protocole).</summary>
    public static bool IsSafeLink(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}

/// <summary>Un message de la conversation d'un devoir.</summary>
public sealed record JacobChatMessage(bool Me, string? Tag, string Text);

/// <summary>Une relecture en cours ou terminée, vue par la page.</summary>
public sealed record ReviewUi(string State, StoredReview? Stored, string? Message);

/// <summary>Tout ce que C# sait à un instant, pour construire l'état de la page.</summary>
public sealed record JacobStateInput(
    DateTimeOffset Now, HomeworkView List, string? SelectedId, IReadOnlyList<JacobChatMessage> Chat, AssistantStatus Assistant, JacobPrefs Prefs,
    string LayoutMode, bool CanHalf, bool CanWorkshop, string? LayoutNote, string Hotkey, bool ChatBusy, bool PlanBusy, bool ListBusy, string? Notice,
    IReadOnlyDictionary<string, ReviewUi> Reviews, int UnseenReviews, bool Dark, string Accent, bool Calm, string? ChatTaskId = null)
{
    public DateOnly Today => DateOnly.FromDateTime(Now.LocalDateTime);
}

public static class JacobStateBuilder
{
    /// <summary>L'état complet de la page, en objets simples (sérialisés en camelCase par <see cref="Json"/>).</summary>
    public static object Build(JacobStateInput input)
    {
        var list = input.List;
        var today = input.Today;
        var selected = list.Entries.FirstOrDefault(e => e.Item.Id == input.SelectedId);
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        object Row(HomeworkEntry e)
        {
            input.Reviews.TryGetValue(e.Item.Id, out var review);
            var stored = review?.Stored ?? e.State.Review;
            var fix = stored?.Result?.Count(RemarkKind.Fix, stored.Resolved) ?? 0;
            return new
            {
                id = e.Item.Id, subject = e.Item.Subject, tint = SubjectTints.Classify(e.Item.Subject) ?? "autre", title = e.Item.Title,
                due = HomeworkViews.DueText(e.Item.Due, today), minutes = e.Minutes, minutesText = DurationEstimator.Format(e.Minutes), status = JacobBridge.StatusId(e.Status),
                exam = e.ExamLabel, reviewState = review?.State ?? stored?.State, reviewFix = fix, reviewUnseen = review is null && e.State.Review is { Result: not null, Seen: false }, stepsDone = e.State.Steps.Count(s => s.Done), stepsTotal = e.State.Steps.Count,
                remoteDone = e.Item.RemoteDone
            };
        }
        var groups = Enum.GetValues<HomeworkGroup>()
            .Select(g => new { id = g.ToString().ToLowerInvariant(), label = HomeworkGroups.Label(g), items = list.Entries.Where(e => e.Group == g).Select(Row).ToList() })
            .Where(g => g.items.Count > 0).ToList();
        return new
        {
            v = JacobBridge.Version,
            type = "state",
            theme = input.Dark ? "dark" : "light",
            calm = input.Calm,
            hotkey = input.Hotkey,
            now = input.Now.ToString("O"),
            layout = new { mode = input.LayoutMode, canHalf = input.CanHalf, canWorkshop = input.CanWorkshop, note = input.LayoutNote, wanted = input.Prefs.DefaultLayout },
            assistant = new
            {
                id = input.Assistant.Id, label = input.Assistant.Label, kind = input.Assistant.Kind.ToString().ToLowerInvariant(), ready = input.Assistant.Ready, reason = input.Assistant.Reason,
                // Le choix retenu (« auto », un fournisseur natif ou un site) et les deux sites, avec le pont MCP vers le PC.
                selected = input.Prefs.Assistant,
                sites = JacobSites.All.Select(s => new { id = s.Id, label = s.Label, name = s.Name }).ToList()
            },
            rights = new
            {
                screen = input.Prefs.Rights.Screen, clipboard = input.Prefs.Rights.Clipboard, folder = input.Prefs.Rights.Folder, openFile = input.Prefs.Rights.OpenFile, edit = input.Prefs.Rights.Edit,
                courses = input.Prefs.Rights.Courses, wordComments = input.Prefs.Rights.WordComments, wordCommentsAvailable = false
            },
            autoReview = input.Prefs.AutoReview,
            focusMinutes = input.Prefs.FocusMinutes,
            tonight = new { count = list.TonightCount, minutes = list.TonightMinutes, text = DurationEstimator.Format(list.TonightMinutes), week = list.WeekCount },
            progress = new { done = list.DoneCount, total = list.Total },
            list = new
            {
                readAt = list.ReadAt?.ToLocalTime().ToString("HH:mm", fr).Replace(':', 'h'), readAtIso = list.ReadAt?.ToString("O"), offline = list.Offline, error = list.Error,
                empty = list.Entries.Count == 0, readToday = list.ReadAt is { } at && DateOnly.FromDateTime(at.LocalDateTime) == today
            },
            groups,
            selected = selected is null ? null : Detail(selected, input, today),
            chat = input.Chat.Select(m => new { me = m.Me, tag = m.Tag, text = m.Text }).ToList(),
            busy = new { chat = input.ChatBusy, chatTaskId = input.ChatTaskId, plan = input.PlanBusy, list = input.ListBusy },
            unseenReviews = input.UnseenReviews,
            notice = input.Notice
        };
    }

    private static object Detail(HomeworkEntry e, JacobStateInput input, DateOnly today)
    {
        var state = e.State;
        input.Reviews.TryGetValue(e.Item.Id, out var live);
        var stored = live?.Stored ?? state.Review;
        object? review = null;
        var message = live?.Message ?? (stored is { State: "error" } ? stored.Error : null);
        if (live is { State: "running" }) review = new { state = "running", message, sources = Array.Empty<object>(), remarks = Array.Empty<object>() };
        else if (stored?.Result is { } result)
        {
            // Une relecture existe : ses remarques restent visibles même si la dernière tentative a échoué (la raison s'affiche au-dessus).
            var resolved = stored.Resolved;
            review = new
            {
                state = "result", verdict = result.Verdict(resolved), fix = result.Count(RemarkKind.Fix, resolved), improve = result.Count(RemarkKind.Improve, resolved), provider = result.Provider,
                at = result.At.ToLocalTime().ToString("HH:mm", CultureInfo.GetCultureInfo("fr-FR")).Replace(':', 'h'), criteria = result.Criteria, sources = SourcesOf(result), message,
                remarks = result.Remarks.Select((r, i) => new
                {
                    index = i, kind = r.Kind switch { RemarkKind.Fix => "fix", RemarkKind.Improve => "imp", _ => "good" }, where = r.Where, quote = r.Quote, why = r.Why, hint = r.Hint,
                    uncertain = r.Uncertain, resolved = resolved.Contains(i)
                }).ToList()
            };
        }
        else if (live is not null || stored is { State: "error" })
            review = new { state = live?.State ?? "error", message, sources = Array.Empty<object>(), remarks = Array.Empty<object>() };
        return new
        {
            id = e.Item.Id, subject = e.Item.Subject, tint = SubjectTints.Classify(e.Item.Subject) ?? "autre", title = e.Item.Title, text = e.Item.Text, attachments = e.Item.Attachments.Select(a => a.Name).ToList(),
            due = HomeworkViews.DueText(e.Item.Due, today), minutes = e.Minutes, minutesText = DurationEstimator.Format(e.Minutes), minutesSource = e.MinutesSource, exam = e.ExamLabel,
            status = JacobBridge.StatusId(e.Status), remoteDone = e.Item.RemoteDone, submitOnline = e.Item.SubmitOnline,
            steps = state.Steps.Select(s => new { label = s.Label, minutes = s.Minutes, done = s.Done }).ToList(),
            level = state.Level, tried = state.Tried, spentMinutes = (int)Math.Round(state.SpentSeconds / 60.0), blockedSent = state.BlockedSent,
            journal = state.Journal.TakeLast(12).Select(j => new { at = j.At.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("fr-FR")), kind = j.Kind, text = j.Text }).ToList(),
            review,
            ladder = JacobLadder.Labels.Select((label, i) => new { label, subtitle = JacobLadder.Subtitles[i], locked = i == 3 && !JacobLadder.HasRealAttempt(state), reached = state.Level >= i }).ToList(),
            stage = JacobStages.Current(state), stages = JacobStages.Labels, attempt = JacobLadder.HasRealAttempt(state),
            resume = state.Pending is { } pending ? new { level = pending.Level, label = JacobLadder.Labels[Math.Clamp(pending.Level, 0, 3)] } : null
        };
    }

    private static List<object> SourcesOf(ReviewResult? result) =>
        (result?.Sources ?? []).Select(s => (object)new { key = s.Key, label = s.Label, state = s.State, detail = s.Detail }).ToList();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize(object message) => JsonSerializer.Serialize(message, Json);
}
