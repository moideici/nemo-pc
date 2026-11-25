using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace NemoPc.Core.Homework.Bridge;

public enum BridgeState
{
    /// <summary>Le pont est fermé : aucun site ne peut rien demander à ce PC.</summary>
    Off,
    Connecting,
    Connected,
    /// <summary>La connexion est tombée : nouvel essai bientôt.</summary>
    Waiting,
    /// <summary>Le serveur refuse (jeton, ou serveur pas encore à jour) : on n'insiste pas.</summary>
    Refused,
    /// <summary>Un autre PC (ou une autre instance) du même compte a pris le pont : on ne le lui reprend pas tout seul.</summary>
    Replaced
}

/// <summary>Le serveur a refusé la connexion avec un code HTTP.</summary>
public sealed class BridgeRefusedException(HttpStatusCode status) : Exception("Le serveur a refusé le pont (" + (int)status + ").")
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// La connexion SORTANTE du pont : rien n'écoute sur le PC. Elle se rétablit seule avec une attente croissante, vérifie qu'elle vit (« ping » toutes les
/// 30 s, coupée après 75 s de silence), traite deux demandes à la fois au plus, et s'arrête franchement quand le serveur refuse ou qu'un autre PC prend la place.
/// </summary>
public sealed class PcBridgeClient : IDisposable
{
    public const int ReplacedCloseCode = 4001;
    private static readonly int[] BackoffSeconds = [2, 5, 15, 30, 60];

    private readonly Func<CancellationToken, Task<WebSocket>> _connect;
    private readonly Func<BridgeCall, CancellationToken, Task<BridgeResult>> _execute;
    private readonly Func<string> _hello;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _pingEvery;
    private readonly TimeSpan _silenceLimit;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly SemaphoreSlim _executing = new(2, 2);
    private CancellationTokenSource? _run;
    private WebSocket? _socket;

    public PcBridgeClient(Func<CancellationToken, Task<WebSocket>> connect, Func<BridgeCall, CancellationToken, Task<BridgeResult>> execute, Func<string> hello,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? pingEvery = null, TimeSpan? silenceLimit = null)
    {
        _connect = connect;
        _execute = execute;
        _hello = hello;
        _delay = delay ?? ((span, ct) => Task.Delay(span, ct));
        _pingEvery = pingEvery ?? TimeSpan.FromSeconds(30);
        _silenceLimit = silenceLimit ?? TimeSpan.FromSeconds(75);
    }

    public BridgeState State { get; private set; } = BridgeState.Off;
    /// <summary>La phrase à montrer à l'élève quand le pont n'est pas ouvert.</summary>
    public string? Problem { get; private set; }
    public event Action? Changed;
    /// <summary>La tâche de la boucle en cours (tests).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Ouvre la vraie connexion : le jeton part dans l'en-tête Authorization (jamais dans l'adresse, qui finit dans des journaux).</summary>
    public static async Task<WebSocket> ConnectAsync(Uri uri, string token, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        socket.Options.CollectHttpResponseDetails = true;
        try
        {
            await socket.ConnectAsync(uri, ct).ConfigureAwait(false);
            return socket;
        }
        catch (WebSocketException) when (socket.HttpStatusCode is not (0 or HttpStatusCode.SwitchingProtocols))
        {
            var status = socket.HttpStatusCode;
            socket.Dispose();
            throw new BridgeRefusedException(status);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Start()
    {
        if (_run is not null) return;
        var cts = _run = new CancellationTokenSource();
        Completion = Task.Run(() => LoopAsync(cts.Token));
    }

    public void Stop()
    {
        var cts = _run;
        _run = null;
        if (cts is null) return;
        cts.Cancel();
        try { _socket?.Abort(); } catch (ObjectDisposedException) { }
        Set(BridgeState.Off, null);
    }

    /// <summary>Les droits ont changé : le serveur est mis au courant (l'app reste seule juge à chaque demande).</summary>
    public Task SendHelloAsync() => _socket is { State: WebSocketState.Open } socket && _run is { } run ? SendAsync(socket, _hello(), run.Token) : Task.CompletedTask;

    private void Set(BridgeState state, string? problem)
    {
        if (State == state && Problem == problem) return;
        State = state;
        Problem = problem;
        Changed?.Invoke();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            Set(BridgeState.Connecting, "Le pont vers le site s'ouvre…");
            try
            {
                using var socket = await _connect(ct).ConfigureAwait(false);
                _socket = socket;
                await SendAsync(socket, _hello(), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                Set(BridgeState.Connected, null);
                failures = 0;
                var replaced = await ServeAsync(socket, ct).ConfigureAwait(false);
                if (replaced)
                {
                    if (!ct.IsCancellationRequested) Set(BridgeState.Replaced, "Un autre PC connecté à ton compte a pris le pont. Rechoisis le site ici pour le reprendre.");
                    return;
                }
            }
            catch (BridgeRefusedException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Set(BridgeState.Refused, "Le serveur Nemo refuse la connexion de ce PC : reconnecte-toi dans « Profil et connexion ».");
                return;
            }
            catch (BridgeRefusedException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable)
            {
                Set(BridgeState.Refused, "Ton serveur Nemo n'a pas encore le pont (mise à jour du serveur en attente).");
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException or BridgeRefusedException or ObjectDisposedException or OperationCanceledException)
            {
                // réseau coupé, serveur redéployé… : on réessaie
            }
            finally
            {
                _socket = null;
            }
            if (ct.IsCancellationRequested) return;
            Set(BridgeState.Waiting, "Le pont est coupé (réseau ou serveur) : nouvel essai dans un instant.");
            var wait = TimeSpan.FromSeconds(BackoffSeconds[Math.Min(failures++, BackoffSeconds.Length - 1)]);
            try { await _delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Lit jusqu'à la fermeture ; vrai = fermée parce qu'un autre a pris la place.</summary>
    private async Task<bool> ServeAsync(WebSocket socket, CancellationToken ct)
    {
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lastHeard = Environment.TickCount64;
        var heartbeat = Task.Run(async () =>
        {
            try
            {
                while (!alive.IsCancellationRequested)
                {
                    await Task.Delay(_pingEvery, alive.Token).ConfigureAwait(false);
                    if (Environment.TickCount64 - Interlocked.Read(ref lastHeard) > _silenceLimit.TotalMilliseconds) { socket.Abort(); return; }
                    await SendAsync(socket, "ping", alive.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException)
            {
            }
        });
        try
        {
            var buffer = new byte[8192];
            var message = new MemoryStream();
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                Interlocked.Exchange(ref lastHeard, Environment.TickCount64);
                if (received.MessageType == WebSocketMessageType.Close) return (int?)socket.CloseStatus == ReplacedCloseCode;
                if (message.Length + received.Count > PcBridgeProtocol.MaxIncomingChars * 4L) { socket.Abort(); return false; }
                message.Write(buffer, 0, received.Count);
                if (!received.EndOfMessage) continue;
                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                if (PcBridgeProtocol.Parse(text) is { } call) _ = HandleAsync(socket, call, alive.Token);
            }
            return (int?)socket.CloseStatus == ReplacedCloseCode;
        }
        finally
        {
            alive.Cancel();
            await heartbeat.ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(WebSocket socket, BridgeCall call, CancellationToken ct)
    {
        try
        {
            await _executing.WaitAsync(ct).ConfigureAwait(false);
            BridgeResult result;
            try
            {
                result = await _execute(call, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = BridgeResult.Refuse("Jacob a rencontré un problème sur le PC.");
            }
            finally
            {
                _executing.Release();
            }
            await SendAsync(socket, PcBridgeProtocol.Reply(call.Id, result), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // le pont s'est fermé pendant la demande : le serveur le dit à l'assistant
        }
    }

    private async Task SendAsync(WebSocket socket, string text, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public void Dispose() => Stop();
}
