using System.Globalization;

namespace NemoPc.Core.EcoleDirecte;

/// <summary>Quand relire, et quand s'arrêter. EcoleDirecte a déjà bloqué ce compte après des connexions répétées : jamais de rafale ni d'insistance.</summary>
public static class EdSyncPolicy
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(6);
    /// <summary>Au démarrage de l'app et à la sortie de veille : relire si la dernière lecture réussie a plus de 3 h (le serveur garde une lecture valable 7 h).</summary>
    public static readonly TimeSpan OnStartOrWake = TimeSpan.FromHours(3);
    public static readonly TimeSpan AfterFailure = TimeSpan.FromHours(3);
    /// <summary>Réseau coupé (réveil du PC, Wi-Fi pas encore là) : rien n'a atteint le service, on réessaie vite.</summary>
    public static readonly TimeSpan AfterNetwork = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AfterRefusal = TimeSpan.FromHours(12);
    public static readonly TimeSpan AfterStaleVersion = TimeSpan.FromHours(24);
    /// <summary>Même « Lire maintenant » ne repart pas plus vite.</summary>
    public static readonly TimeSpan ManualSpacing = TimeSpan.FromMinutes(2);

    /// <param name="startOrWake">Premier tour après le démarrage ou la sortie de veille : le seuil passe de 6 h à 3 h. La pause après un refus (403) et l'arrêt restent respectés.</param>
    public static bool AutoDue(EdState state, DateTimeOffset now, bool startOrWake = false) =>
        state.Halt is null && !(state.NextAllowed > now) && (state.LastSuccess is not { } last || now - last >= (startOrWake ? OnStartOrWake : Every)) &&
        !(state.LastAttempt is { } attempt && now - attempt < ManualSpacing);

    /// <summary>Pourquoi « Lire maintenant » ne part pas, ou null. Après un refus, la pause vaut aussi à la demande.</summary>
    public static string? ManualProblem(EdState state, DateTimeOffset now)
    {
        if (state.Halt is not null) return state.Message ?? "La lecture est arrêtée : reconnecte-toi.";
        if (state.NextAllowed > now && state.Message?.Contains("403", StringComparison.Ordinal) == true)
            return $"EcoleDirecte a refusé ce PC : nouvel essai possible à partir de {Clock(state.NextAllowed.Value)}.";
        if (state.LastAttempt is { } attempt && now - attempt < ManualSpacing) return "Une lecture vient d'avoir lieu : attends deux minutes.";
        return null;
    }

    public static EdState Succeeded(EdState state, DateTimeOffset now, string message) =>
        state with { LastAttempt = now, LastSuccess = now, NextAllowed = null, Halt = null, Message = message };

    public static EdState Failed(EdState state, DateTimeOffset now, EdException failure) => failure.Kind switch
    {
        EdFailureKind.BadCredentials or EdFailureKind.Blocked or EdFailureKind.SecurityQuestion =>
            state with { LastAttempt = now, Halt = failure.Kind, NextAllowed = null, Message = failure.Message },
        _ => state with
        {
            LastAttempt = now,
            NextAllowed = now + (failure.Kind switch { EdFailureKind.Refused => AfterRefusal, EdFailureKind.StaleVersion => AfterStaleVersion, EdFailureKind.Network => AfterNetwork, _ => AfterFailure }),
            Message = failure.Message
        }
    };

    public static string Clock(DateTimeOffset at) => at.ToLocalTime().ToString("dd/MM 'à' HH'h'mm", CultureInfo.InvariantCulture);
}

/// <summary>Ce que le serveur Nemo répond à un envoi : accepté, ou la phrase à montrer.</summary>
public sealed record EdPushResult(bool Ok, string? Problem = null);

/// <summary>L'état montré dans Réglages → EcoleDirecte.</summary>
public sealed record EdView(bool HasAccount, string? Identifier, EdState State, bool Busy, EdQuestion? Question, string? PushProblem);

/// <summary>
/// La lecture d'EcoleDirecte par ce PC, de bout en bout : connexion à la demande de l'élève (question de sécurité comprise, un seul essai), lecture selon
/// <see cref="EdSyncPolicy"/>, envoi au serveur Nemo (réessayé sans relire quand seul l'envoi a échoué), oubli. Une seule opération à la fois.
/// </summary>
public sealed class EdService
{
    private static readonly TimeSpan PendingPushLife = TimeSpan.FromHours(24);

    private readonly Func<EdClient> _clients;
    private readonly EdAccountStore _store;
    private readonly Func<string, CancellationToken, Task<EdPushResult>> _push;
    private readonly Func<CancellationToken, Task<EdPushResult>> _forgetOnServer;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delay;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private (EdClient Client, string Identifier, string Password, EdQuestion Question)? _pendingQuestion;
    private (string Json, DateTimeOffset ReadAt)? _pendingPush;
    private string? _pushProblem;
    private volatile bool _busy;

    public EdService(Func<EdClient> clients, EdAccountStore store, Func<string, CancellationToken, Task<EdPushResult>> push,
        Func<CancellationToken, Task<EdPushResult>> forgetOnServer, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _clients = clients;
        _store = store;
        _push = push;
        _forgetOnServer = forgetOnServer;
        _now = now ?? (() => DateTimeOffset.Now);
        _delay = delay;
    }

    public event Action? Changed;

    public EdView View()
    {
        var account = _store.Account();
        return new EdView(account is not null, account?.Identifier, _store.State, _busy, _pendingQuestion?.Question, _pushProblem);
    }

    private async Task<T> ExclusiveAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        _busy = true;
        Changed?.Invoke();
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            _busy = false;
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private void DropQuestion()
    {
        _pendingQuestion?.Client.Dispose();
        _pendingQuestion = null;
    }

    /// <summary>« Se connecter » : les identifiants ne sont gardés qu'APRÈS une connexion réussie. Rend la phrase à montrer (null = voir la question).</summary>
    public Task<string?> ConnectAsync(string identifier, string password, CancellationToken ct) => ExclusiveAsync<string?>(async () =>
    {
        identifier = identifier.Trim();
        if (identifier.Length == 0 || password.Length == 0) return "Écris ton identifiant et ton mot de passe EcoleDirecte.";
        if (_store.State.LastAttempt is { } last && _now() - last < TimeSpan.FromSeconds(20)) return "Attends quelques secondes avant de réessayer.";
        DropQuestion();
        var previous = _store.Account();
        var trust = previous is not null && previous.Identifier == identifier ? previous.Trust : null;
        var client = _clients();
        try
        {
            var student = await client.LoginAsync(identifier, password, trust, justAnswered: false, ct).ConfigureAwait(false);
            _store.SaveAccount(new EdAccount(identifier, password, trust));
            return await ReadAndPushAsync(client, student, ct).ConfigureAwait(false);
        }
        catch (EdException ex) when (ex.Kind == EdFailureKind.SecurityQuestion)
        {
            try
            {
                var question = await client.QuestionAsync(ct).ConfigureAwait(false);
                _pendingQuestion = (client, identifier, password, question);
                _store.SaveState(_store.State with { LastAttempt = null, Message = "EcoleDirecte demande une question de sécurité." });
                client = null!; // gardé pour la réponse
                return null;
            }
            catch (EdException inner)
            {
                return Record(inner);
            }
        }
        catch (EdException ex)
        {
            return Record(ex);
        }
        finally
        {
            client?.Dispose();
        }
    }, ct);

    /// <summary>La réponse choisie par l'élève : un seul essai, puis il faut recommencer la connexion.</summary>
    public Task<string> AnswerAsync(int choice, CancellationToken ct) => ExclusiveAsync(async () =>
    {
        if (_pendingQuestion is not { } pending || choice < 0 || choice >= pending.Question.Choices.Count) return "Il n'y a pas de question en attente : reconnecte-toi.";
        _pendingQuestion = null;
        using var client = pending.Client;
        try
        {
            var trust = await client.AnswerAsync(pending.Question.Choices[choice], ct).ConfigureAwait(false);
            var student = await client.LoginAsync(pending.Identifier, pending.Password, trust, justAnswered: true, ct).ConfigureAwait(false);
            _store.SaveAccount(new EdAccount(pending.Identifier, pending.Password, trust));
            return await ReadAndPushAsync(client, student, ct).ConfigureAwait(false);
        }
        catch (EdException ex)
        {
            return Record(ex);
        }
    }, ct);

    /// <summary>Appelé régulièrement : lit si c'est l'heure, sinon réessaie seulement un envoi resté en attente.</summary>
    public Task<bool> TickAsync(CancellationToken ct, bool startOrWake = false)
    {
        // Rien à faire : aucun événement (un écran de réglages en cours de saisie ne doit pas se redessiner toutes les cinq minutes).
        var due = _store.Account() is not null && EdSyncPolicy.AutoDue(_store.State, _now(), startOrWake);
        if (!due && (_pendingPush is null || _pushProblem is null)) return Task.FromResult(false);
        return ExclusiveAsync(async () =>
        {
            if (_store.Account() is not { } account) return false;
            if (EdSyncPolicy.AutoDue(_store.State, _now(), startOrWake))
            {
                await LoginAndReadAsync(account, ct).ConfigureAwait(false);
                return true;
            }
            if (_pendingPush is { } pending && _pushProblem is not null) await PushAsync(pending, ct).ConfigureAwait(false);
            return false;
        }, ct);
    }

    public Task<string> ReadNowAsync(CancellationToken ct) => ExclusiveAsync(async () =>
    {
        if (_store.Account() is not { } account) return "Aucun compte EcoleDirecte sur ce PC : connecte-toi d'abord.";
        return EdSyncPolicy.ManualProblem(_store.State, _now()) ?? await LoginAndReadAsync(account, ct).ConfigureAwait(false);
    }, ct);

    private async Task<string> LoginAndReadAsync(EdAccount account, CancellationToken ct)
    {
        using var client = _clients();
        try
        {
            string student;
            try
            {
                student = await client.LoginAsync(account.Identifier, account.Password, account.Trust, justAnswered: false, ct).ConfigureAwait(false);
            }
            catch (EdException ex) when (ex.Kind == EdFailureKind.BadCredentials && account.Trust is not null)
            {
                // Un couple de confiance périmé se présente parfois comme un mot de passe refusé : UN essai sans lui, et c'est tout.
                student = await client.LoginAsync(account.Identifier, account.Password, null, justAnswered: false, ct).ConfigureAwait(false);
                _store.SaveAccount(account with { Trust = null });
            }
            return await ReadAndPushAsync(client, student, ct).ConfigureAwait(false);
        }
        catch (EdException ex)
        {
            return Record(ex);
        }
    }

    private async Task<string> ReadAndPushAsync(EdClient client, string student, CancellationToken ct)
    {
        var now = _now();
        var reading = await new EdReader(client, _delay).ReadAsync(student, now, ct).ConfigureAwait(false);
        var message = reading.Missing.Count == 0 ? "Emploi du temps, devoirs et notes lus." : "Lu, sauf : " + string.Join(", ", reading.Missing) + ".";
        _store.SaveState(EdSyncPolicy.Succeeded(_store.State, now, message));
        var pushed = await PushAsync((reading.Push.ToJsonString(), now), ct).ConfigureAwait(false);
        return pushed.Ok ? message + " Envoyé à ton serveur Nemo." : message + " Envoi au serveur en échec : " + pushed.Problem;
    }

    private async Task<EdPushResult> PushAsync((string Json, DateTimeOffset ReadAt) pending, CancellationToken ct)
    {
        if (_now() - pending.ReadAt > PendingPushLife)
        {
            _pendingPush = null;
            return new EdPushResult(false, "lecture trop ancienne.");
        }
        var result = await _push(pending.Json, ct).ConfigureAwait(false);
        _pushProblem = result.Ok ? null : result.Problem;
        _pendingPush = result.Ok ? null : pending;
        return result;
    }

    private string Record(EdException failure)
    {
        _store.SaveState(EdSyncPolicy.Failed(_store.State, _now(), failure));
        return failure.Message;
    }

    /// <summary>« Oublier mes identifiants » : supprimés de ce PC, et les données envoyées sont effacées du serveur.</summary>
    public Task<string> ForgetAsync(CancellationToken ct) => ExclusiveAsync(async () =>
    {
        DropQuestion();
        _pendingPush = null;
        _pushProblem = null;
        _store.Forget();
        var server = await _forgetOnServer(ct).ConfigureAwait(false);
        return server.Ok
            ? "Identifiants supprimés de ce PC, et données EcoleDirecte envoyées par le PC effacées du serveur."
            : "Identifiants supprimés de ce PC. Les données envoyées au serveur n'ont pas pu être effacées : " + server.Problem;
    }, ct);
}
