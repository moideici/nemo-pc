using System.Collections.Concurrent;
using NemoPc.Core.Ai;

namespace NemoPc.Core.Homework;

/// <summary>Comment Jacob parle à une IA : le fournisseur natif, ou le site de Claude ou de ChatGPT avec le pont MCP vers le PC (<see cref="SiteJacobAssistant"/>).</summary>
public enum AssistantKind { Native, Site }

/// <summary>Ce que la page montre dans l'indicateur d'assistant : lequel répond, s'il est prêt, et pourquoi sinon.</summary>
public sealed record AssistantStatus(string Id, string Label, AssistantKind Kind, bool Ready, string? Reason);

/// <summary>Un message de l'élève à Jacob, dans le contexte d'un devoir.</summary>
public sealed record JacobAsk(string TaskId, HomeworkItem Item, string Text, string? StudentName, bool DueSoon = false, bool CorrectionUnlocked = false);

/// <summary>
/// La COUTURE de l'assistant (plan §7 : « un seul assistant par conversation, trois façons de le brancher »). Tout ce que Jacob demande à une IA passe par là : la conversation avec paliers,
/// les demandes courtes à réponse JSON (plan, notion) et la relecture. <see cref="NativeJacobAssistant"/> est la voie « fournisseur natif » ; <see cref="SiteJacobAssistant"/> la voie « site »,
/// avec la même interface : la fenêtre, la page et les relectures ne changent pas.
/// </summary>
public interface IJacobAssistant
{
    AssistantStatus Status();
    /// <summary>Une question de l'élève ; la réponse arrive par <paramref name="report"/> (texte au fil de l'eau, outils). Lève <see cref="LlmException"/> si aucun fournisseur n'a pu répondre.</summary>
    Task AskAsync(JacobAsk ask, Action<AgentEvent> report, CancellationToken ct);
    /// <summary>Une demande courte sans outil, réponse complète (le plan en étapes, le nom d'une notion).</summary>
    Task<string> CompleteAsync(string system, string question, CancellationToken ct);
    Task<ReviewOutcome> ReviewAsync(ReviewRequest request, Action<string>? progress, CancellationToken ct);
    /// <summary>Oublie la conversation d'un devoir (nouveau départ).</summary>
    void ResetConversation(string taskId);
}

/// <summary>
/// La voie « fournisseur natif » : la chaîne de fournisseurs de <see cref="NativePolicy"/> (celui que l'élève a choisi, puis les autres déjà connectés), le moteur de conversation de Phiby
/// (<see cref="PhibyChat"/>, <see cref="AgentLoop"/>), les outils LOCAUX de Phiby en lecture seulement (<see cref="FilteredToolSource"/>) bornés par les droits de Jacob, et la
/// consigne de Jacob (<see cref="JacobPrompt"/>). Les droits sont relus À CHAQUE appel d'outil pour la conversation, et FIGÉS au lancement pour une relecture.
/// </summary>
public sealed class NativeJacobAssistant : IJacobAssistant
{
    private readonly Func<IReadOnlyList<BuildAttempt>> _attempts;
    private readonly Func<JacobRights> _rights;
    private readonly IPhibyEnvironment _env;
    private readonly Func<string> _coursesFolder;
    private readonly Func<IToolSource?> _nemo;
    private readonly Func<IReadOnlyList<string>>? _sensitiveTitles;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delay;
    private readonly IPhibyApprover? _approver;
    private readonly Func<string>? _backupFolder;
    private readonly ConcurrentDictionary<string, PhibyChat> _chats = new();

    /// <param name="attempts">La chaîne de fournisseurs, évaluée à chaque appel (un compte ajouté ou épuisé change la liste).</param>
    /// <param name="nemo">Les outils du serveur Nemo en LECTURE (cours, notes, devoirs, agenda), ou null tant qu'ils ne sont pas connectés ; coupés quand « Cours Nemo » est décoché.</param>
    public NativeJacobAssistant(Func<IReadOnlyList<BuildAttempt>> attempts, Func<JacobRights> rights, IPhibyEnvironment env, Func<string> coursesFolder, Func<IToolSource?>? nemo = null,
        Func<IReadOnlyList<string>>? sensitiveTitles = null, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null, IPhibyApprover? approver = null, Func<string>? backupFolder = null)
    {
        _attempts = attempts;
        _rights = rights;
        _env = env;
        _coursesFolder = coursesFolder;
        _nemo = nemo ?? (() => null);
        _sensitiveTitles = sensitiveTitles;
        _now = now ?? (() => DateTimeOffset.Now);
        _delay = delay;
        _approver = approver;
        _backupFolder = backupFolder;
    }

    public AssistantStatus Status()
    {
        var first = _attempts().FirstOrDefault();
        return first is null
            ? new AssistantStatus("native", "Aucune IA connectée", AssistantKind.Native, false, "Connecte OpenAI, Claude (clé d'API) ou Gemini dans Réglages → IA et comptes.")
            : new AssistantStatus("native", "Phiby · " + first.Label, AssistantKind.Native, true, null);
    }

    private PhibyTools LocalTools(Func<PhibyPermissions> permissions) => new(permissions, _coursesFolder, _env, _sensitiveTitles, approver: _approver, backupFolder: _backupFolder);

    private IToolSource ConversationTools()
    {
        // Relus à chaque appel : une case cochée ou décochée en cours de conversation compte tout de suite.
        var local = new FilteredToolSource(LocalTools(() => _rights().ToPhiby()), FilteredToolSource.JacobTools);
        return local;
    }

    private PhibyChat ChatFor(string taskId) => _chats.GetOrAdd(taskId, _ =>
        new PhibyChat([ConversationTools(), new GatedToolSource(new FilteredToolSource(new LateSource(_nemo), PhibyPrompt.IsReadOnlyNemoTool), () => _rights().Courses)]));

    public void ResetConversation(string taskId) => _chats.TryRemove(taskId, out _);

    public async Task AskAsync(JacobAsk ask, Action<AgentEvent> report, CancellationToken ct)
    {
        var attempts = _attempts();
        if (attempts.Count == 0) throw new LlmException("Aucune IA n'est connectée : connecte-en une dans Réglages → IA et comptes.", authProblem: false);
        var rights = _rights();
        var system = JacobPrompt.Build(rights, !string.IsNullOrWhiteSpace(_coursesFolder()), ask.StudentName, ask.Item, _now(), ask.DueSoon, ask.CorrectionUnlocked);
        var chat = ChatFor(ask.TaskId);
        for (var i = 0; i < attempts.Count; i++)
        {
            try
            {
                await chat.AskAsync(attempts[i].Client, attempts[i].Choice, system, ask.Text, report, ct, maxSteps: 12, subject: ask.Item?.Subject).ConfigureAwait(false);
                return;
            }
            catch (LlmException ex) when (i + 1 < attempts.Count && BuildFailure.FromLlm(ex).OtherProviderMayHelp)
            {
                // Le fournisseur suivant prend la suite (l'historique est revenu à l'état d'avant la question : voir PhibyChat).
            }
        }
    }

    public async Task<string> CompleteAsync(string system, string question, CancellationToken ct)
    {
        var attempts = _attempts();
        if (attempts.Count == 0) throw new LlmException("Aucune IA n'est connectée : connecte-en une dans Réglages → IA et comptes.");
        for (var i = 0; ; i++)
        {
            var reply = new System.Text.StringBuilder();
            try
            {
                await new PhibyChat([]).AskAsync(attempts[i].Client, attempts[i].Choice, system, question, e => { if (e is AgentText t) reply.Append(t.Text); }, ct).ConfigureAwait(false);
                return reply.ToString();
            }
            catch (LlmException ex) when (i + 1 < attempts.Count && BuildFailure.FromLlm(ex).OtherProviderMayHelp)
            {
            }
        }
    }

    public Task<ReviewOutcome> ReviewAsync(ReviewRequest request, Action<string>? progress, CancellationToken ct)
    {
        // Droits FIGÉS pour toute la relecture : un tour de case en cours de route ne change pas ce qui a été annoncé à l'élève.
        var frozen = request.Rights.ToPhiby();
        var local = new FilteredToolSource(LocalTools(() => frozen), FilteredToolSource.JacobReadTools);
        return new ReviewRun(_attempts(), local, _now, _delay, progress).RunAsync(request, ct);
    }

    /// <summary>Une source d'outils résolue à l'appel (les outils Nemo se connectent après le démarrage).</summary>
    private sealed class LateSource(Func<IToolSource?> get) : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools => get()?.Tools ?? [];
        public bool Owns(string toolName) => get()?.Owns(toolName) ?? false;
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) =>
            get() is { } source ? source.CallAsync(toolName, argumentsJson, ct) : Task.FromResult(new ToolOutcome("Les outils Nemo ne sont pas connectés.", IsError: true));
    }
}
