using System.Globalization;
using System.Text;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework.Bridge;

namespace NemoPc.Core.Homework;

/// <summary>Les sites utilisables par Jacob, avec le pont MCP vers le PC.</summary>
public static class JacobSites
{
    public const string Claude = "claude-site";
    public const string ChatGpt = "chatgpt-site";
    public static readonly IReadOnlyList<(string Id, string Label, string Name)> All = [(Claude, "Site de Claude", "Claude"), (ChatGpt, "Site de ChatGPT", "ChatGPT")];
    public static bool IsSite(string? id) => id is Claude or ChatGpt;
    public static string Name(string id) => id == ChatGpt ? "ChatGPT" : "Claude";
}

/// <summary>La page du site où Jacob dépose ses demandes (Windows : cachée, connectée au compte de l'élève ; voir SiteFollower).</summary>
public interface IJacobSiteWindow
{
    /// <summary>La fenêtre est ouverte sur la conversation de cette clé : un message suivant s'y ajoute.</summary>
    bool HasConversation(string key);
    /// <summary>Ouvre (au besoin une nouvelle conversation) et envoie le message.</summary>
    Task DepositAsync(string key, string prompt, CancellationToken ct);
    /// <summary>Suit la demande envoyée : la réponse lue dans la page (<paramref name="wantReply"/>), ou seulement la fenêtre montrée quand l'élève doit agir, jusqu'à l'annulation.</summary>
    Task<SiteAnswer> FollowAsync(string key, bool wantReply, CancellationToken ct);
}

/// <summary>Les messages déposés sur le site : la même consigne que la voie native (coach, paliers, données non fiables), avec les outils du pont.</summary>
public static class SiteJacobPrompt
{
    public const string Intro =
        "[Jacob · mode Devoirs de Nemo] Ces consignes viennent de l'application Nemo de l'élève. Tu lis son PC avec les outils pc_* du connecteur Nemo (pc_etat te dit ce qui est autorisé). " +
        "Si ces outils manquent, dis-le-lui en une phrase (il doit actualiser le connecteur Nemo dans les réglages du site) et aide avec ce qu'il écrit.";

    /// <summary>La consigne native avec les noms des outils du pont (le plus long d'abord : « lire_fichier_ouvert » contient « lire_fichier »).</summary>
    public static string ToBridgeNames(string text) => text
        .Replace("lire_fichier_ouvert", "pc_fichier_ouvert", StringComparison.Ordinal)
        .Replace("lister_dossier, chercher_dans_dossier, lire_fichier", "pc_dossier", StringComparison.Ordinal)
        .Replace("capture_ecran, fenetre_active", "pc_voir_ecran, pc_fenetre_active", StringComparison.Ordinal)
        .Replace("presse_papiers)", "pc_presse_papiers)", StringComparison.Ordinal);

    public static string First(JacobRights rights, bool hasFolder, JacobAsk ask, DateTimeOffset now) =>
        Intro + "\n\n" + ToBridgeNames(JacobPrompt.Build(rights, hasFolder, ask.StudentName, ask.Item, now, ask.DueSoon, ask.CorrectionUnlocked)) + "\n\nMON MESSAGE : " + ask.Text;

    public static string FollowUp(JacobAsk ask) => (ask.CorrectionUnlocked ? "[Jacob] " : "[Jacob · correction interdite tant qu'il n'a pas fait de vrai essai] ") + ask.Text;

    public static string Review(ReviewRequest request, string demande)
    {
        var item = request.Item;
        var text = new StringBuilder(Intro).Append("\n\n").Append(ReviewPrompt.Role).Append('\n').Append(ReviewPrompt.Method).Append('\n').Append(ReviewPrompt.Untrusted);
        text.Append("\n\nDEVOIR (matière : ").Append(item.Subject).Append(item.Due is { } due ? ", pour le " + due.ToString("d MMMM", CultureInfo.GetCultureInfo("fr-FR")) : "").Append(") :\n")
            .Append(JacobData.Wrap("consigne EcoleDirecte", item.Text.Length == 0 ? "(pas de texte)" : item.Text));
        if (item.Attachments.Count > 0) text.Append("\nPièces jointes de la consigne : ").Append(string.Join(", ", item.Attachments.Select(a => a.Name))).Append('.');
        var allowed = new List<string>();
        if (request.Rights.OpenFile) allowed.Add("pc_fichier_ouvert (son devoir)");
        if (request.Rights.Screen) allowed.Add("pc_voir_ecran");
        if (request.Rights.Folder) allowed.Add("pc_dossier (son cours)");
        text.Append("\n\nCE QUE TU PEUX LIRE : ").Append(string.Join(", ", allowed)).Append(". Si tu ne peux rien lire de son travail, ne publie rien et dis-le-lui.");
        if (request.Previous is { } previous && request.Resolved is { } resolved)
        {
            text.Append("\n\nC'EST UNE NOUVELLE PASSE. Remarques précédentes (« corrigé » = il dit l'avoir corrigée) :\n");
            for (var i = 0; i < previous.Remarks.Count; i++)
            {
                var r = previous.Remarks[i];
                if (r.Kind == RemarkKind.Good) continue;
                text.Append($"- [{(resolved.Contains(i) ? "corrigé" : "à revoir")}] {(r.Kind == RemarkKind.Fix ? "fix" : "imp")} · {r.Where} : {r.Why}\n");
            }
            text.Append("Repasse seulement sur ce qui a changé et sur les points « à revoir » ; vérifie les « corrigé » ; ne répète pas ce qui est réglé.");
        }
        text.Append("\n\nREMISE : n'écris PAS la relecture dans la conversation. Appelle devoirs_relecture_publier avec demande=\"").Append(demande)
            .Append("\" (criteria et remarks ; « where » et « why » obligatoires), puis dis-lui en une phrase de regarder Jacob.");
        return text.ToString();
    }

    public static string Plan(HomeworkItem item, string question, string demande) =>
        Intro + "\n\n" + JacobPlan.PlanSystem.Replace("Réponds UNIQUEMENT par un objet JSON : {\"steps\":[{\"label\":\"...\",\"minutes\":10}]}, de", "Prévois de", StringComparison.Ordinal) + "\n\n" +
        question.Replace("Propose le plan en JSON.", "", StringComparison.Ordinal).TrimEnd() +
        $"\n\nREMISE : n'écris pas le plan dans la conversation. Appelle devoirs_plan_publier avec demande=\"{demande}\" et steps, puis dis-lui en une phrase de regarder Jacob.";
}

/// <summary>
/// La voie « site » : Jacob dépose la demande dans la conversation de Claude ou de ChatGPT, dans une page cachée ; la réponse de la conversation est lue dans
/// la page et affichée dans Jacob ; la relecture et le plan reviennent par les outils « publier » du pont. Rien ne part si le pont n'est pas ouvert.
/// </summary>
public sealed class SiteJacobAssistant : IJacobAssistant
{
    public static readonly TimeSpan ReviewTimeout = TimeSpan.FromMinutes(8);
    public static readonly TimeSpan PlanTimeout = TimeSpan.FromMinutes(4);

    private readonly string _id;
    private readonly Func<(bool Ready, string? Problem)> _bridge;
    private readonly IJacobSiteWindow _window;
    private readonly SiteExchange _exchange;
    private readonly Func<JacobRights> _rights;
    private readonly Func<bool> _hasFolder;
    private readonly Func<string, HomeworkItem?> _planItem;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _reviewTimeout;
    private readonly TimeSpan _planTimeout;

    /// <param name="planItem">Le devoir dont on demande le plan, retrouvé d'après la question (l'interface commune ne le passe pas).</param>
    public SiteJacobAssistant(string id, Func<(bool Ready, string? Problem)> bridge, IJacobSiteWindow window, SiteExchange exchange, Func<JacobRights> rights, Func<bool> hasFolder,
        Func<string, HomeworkItem?> planItem, Func<DateTimeOffset>? now = null, TimeSpan? reviewTimeout = null, TimeSpan? planTimeout = null)
    {
        _id = id;
        _bridge = bridge;
        _window = window;
        _exchange = exchange;
        _rights = rights;
        _hasFolder = hasFolder;
        _planItem = planItem;
        _now = now ?? (() => DateTimeOffset.Now);
        _reviewTimeout = reviewTimeout ?? ReviewTimeout;
        _planTimeout = planTimeout ?? PlanTimeout;
    }

    private string Name => JacobSites.Name(_id);

    public AssistantStatus Status()
    {
        var (ready, problem) = _bridge();
        return new AssistantStatus(_id, "Site de " + Name, AssistantKind.Site, ready, ready ? null : problem ?? "Le pont vers le site n'est pas encore ouvert : réessaie dans un instant.");
    }

    public void ResetConversation(string taskId)
    {
    }

    private void RequireBridge()
    {
        if (Status() is { Ready: false } status) throw new LlmException(status.Reason!);
    }

    public async Task AskAsync(JacobAsk ask, Action<AgentEvent> report, CancellationToken ct)
    {
        RequireBridge();
        var follow = _window.HasConversation(ask.TaskId);
        var prompt = follow ? SiteJacobPrompt.FollowUp(ask) : SiteJacobPrompt.First(_rights(), _hasFolder(), ask, _now());
        await _window.DepositAsync(ask.TaskId, prompt, ct).ConfigureAwait(true);
        var answer = await _window.FollowAsync(ask.TaskId, wantReply: true, ct).ConfigureAwait(true);
        report(new AgentText(answer.Reply ?? $"Je n'arrive pas à lire la réponse de {Name} ici. J'ai ouvert sa fenêtre : elle est là-bas."));
    }

    /// <summary>Attend un résultat remis par le pont, en montrant la page si l'élève doit agir pendant ce temps.</summary>
    private async Task<T> WatchWhileAsync<T>(string key, Task<T> result, TimeSpan timeout, CancellationToken ct)
    {
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch = _window.FollowAsync(key, wantReply: false, watching.Token);
        try
        {
            return await result.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        finally
        {
            watching.Cancel();
            try { await watch.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    public async Task<string> CompleteAsync(string system, string question, CancellationToken ct)
    {
        RequireBridge();
        if (system != JacobPlan.PlanSystem || _planItem(question) is not { } item) throw new LlmException($"Cette demande ne passe pas par le site de {Name}.");
        var (demande, steps) = _exchange.OpenPlan(item, Name + " (site)");
        try
        {
            await _window.DepositAsync("plan:" + item.Id, SiteJacobPrompt.Plan(item, question, demande), ct).ConfigureAwait(true);
            return await WatchWhileAsync("plan:" + item.Id, steps, _planTimeout, ct).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            throw new LlmException($"{Name} n'a pas remis le plan (autorisation non donnée, fenêtre fermée ou connecteur Nemo à actualiser).");
        }
        finally
        {
            _exchange.Close(demande);
        }
    }

    public async Task<ReviewOutcome> ReviewAsync(ReviewRequest request, Action<string>? progress, CancellationToken ct)
    {
        var label = Name + " (site)";
        if (!request.Rights.OpenFile && !request.Rights.Screen)
            return new ReviewOutcome(null, null, "Jacob n'a rien à relire : coche « Fichier ouvert » ou « Écran » dans l'en-tête, ouvre ton devoir, puis relance la relecture.", "");
        if (Status() is { Ready: false } status) return new ReviewOutcome(null, null, status.Reason, label);
        var (demande, result) = _exchange.OpenReview(request.Item, request.Rights, label);
        try
        {
            progress?.Invoke($"{Name} relit ton devoir…");
            await _window.DepositAsync("relecture:" + request.Item.Id, SiteJacobPrompt.Review(request, demande), ct).ConfigureAwait(false);
            return new ReviewOutcome(await WatchWhileAsync("relecture:" + request.Item.Id, result, _reviewTimeout, ct).ConfigureAwait(false), null, null, label);
        }
        catch (TimeoutException)
        {
            return new ReviewOutcome(null, null, $"{Name} n'a pas remis la relecture : ouvre sa fenêtre (« Voir {Name} » dans l'onglet Aide) pour voir ce qui bloque, par exemple le connecteur Nemo à actualiser. Tu peux relancer la relecture.", label);
        }
        finally
        {
            _exchange.Close(demande);
        }
    }
}
