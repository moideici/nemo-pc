using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using NemoPc.Core.Security;

namespace NemoPc.HostsHelper;

/// <summary>
/// Mode service (compte SYSTEM, tâche planifiée) : un tube nommé local, une demande à la fois.
/// - Accès au tube : SYSTEM et Administrateurs, plus le SEUL compte de l'élève enregistré à l'installation ; tout accès réseau
///   est refusé.
/// - Une demande « apply » n'est acceptée que du compte enregistré ET de l'exécutable de l'app enregistré
///   (<c>uiExe</c> de helper.json) ; « ping » répond à tout client autorisé par le tube.
/// - Chaque domaine est revalidé (<see cref="HostsDomains"/>) : rien d'autre que « 127.0.0.1 nom-valide » n'est écrit.
/// - Aucun arrêt possible par l'élève : plus de fichier « stop » ; seul un administrateur arrête la tâche.
/// </summary>
internal sealed class PipeServer
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private readonly HelperConfig _config;
    private string _lastKey = "?";

    public PipeServer(HelperConfig config) => _config = config;

    public void Run()
    {
        HelperLog.Info($"Surveillant actif (compte autorisé {_config.UserSid}, app {_config.UiExe}).");
        while (true)
        {
            try
            {
                using var pipe = Create();
                pipe.WaitForConnection();
                try { Handle(pipe); }
                finally { if (pipe.IsConnected) pipe.Disconnect(); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException
                                          or TimeoutException or AggregateException or System.ComponentModel.Win32Exception)
            {
                // Un client qui coupe le tube (ou une demande trop lente) ne doit JAMAIS arrêter le surveillant : avant, l'AggregateException
                // (« Pipe is broken ») de l'écriture le faisait planter à chaque connexion refusée par l'app (18/11/2026).
                HelperLog.Warn("Tube : " + (ex is AggregateException agg ? agg.GetBaseException().Message : ex.Message));
                Thread.Sleep(1000);
            }
        }
    }

    private NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(_config.UserSid), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(HostsHelperProtocol.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, security);
    }

    private void Handle(NamedPipeServerStream pipe)
    {
        var payload = ReadLine(pipe, out var length);
        uint pid = 0;
        string? clientExe = null;
        string? clientSid = null;
        try
        {
            pid = Native.ClientProcessId(pipe.SafePipeHandle);
            clientExe = Native.ImagePath(pid);
            pipe.RunAsClient(() => clientSid = WindowsIdentity.GetCurrent(TokenAccessLevels.Query).User?.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            HelperLog.Warn("Client du tube non identifié : " + ex.Message);
        }

        var request = payload is null ? null : HostsHelperProtocol.ParseRequest(payload, length);
        HostsHelperProtocol.Response response;
        if (request is null)
            response = new(false, 0, 0, "demande illisible");
        else if (request.Op == "ping")
            response = new(true, 0, 0, "pong");
        else if (!string.Equals(clientSid, _config.UserSid, StringComparison.OrdinalIgnoreCase))
        {
            HelperLog.Warn($"Demande refusée : compte {clientSid ?? "inconnu"} (pid {pid}).");
            response = new(false, 0, 0, "compte non autorisé");
        }
        else if (!HelperLocation.SamePath(clientExe, _config.UiExe))
        {
            HelperLog.Warn($"Demande refusée : programme {clientExe ?? "inconnu"} (pid {pid}) au lieu de l'app Nemo.");
            response = new(false, 0, 0, "programme non autorisé");
        }
        else response = Apply(request.Domains ?? [], pid);

        var bytes = Encoding.UTF8.GetBytes(HostsHelperProtocol.Serialize(response) + "\n");
        using var cts = new CancellationTokenSource(RequestTimeout);
        pipe.WriteAsync(bytes, cts.Token).AsTask().GetAwaiter().GetResult();
        pipe.Flush();
    }

    private HostsHelperProtocol.Response Apply(IReadOnlyList<string> requested, uint pid)
    {
        var (accepted, rejected) = HostsDomains.Sanitize(requested);
        if (rejected.Count > 0) HelperLog.Warn($"{rejected.Count} domaine(s) refusé(s) : {string.Join(", ", rejected)}");
        try
        {
            HostsWriter.Apply(accepted);
            var key = string.Join(",", accepted.OrderBy(d => d, StringComparer.Ordinal));
            // Trace pour les parents : chaque changement de la liste, avec le processus qui l'a demandé.
            if (key != _lastKey) HelperLog.Info($"Fichier hosts : {accepted.Count} domaine(s) bloqué(s) (demande du pid {pid}).");
            _lastKey = key;
            return new(true, accepted.Count, rejected.Count, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HelperLog.Error("Mise à jour du fichier hosts impossible", ex);
            return new(false, 0, rejected.Count, "écriture du fichier hosts impossible");
        }
    }

    /// <summary>Lit jusqu'au retour à la ligne, au plus <see cref="HostsHelperProtocol.MaxRequestBytes"/> octets et
    /// <see cref="RequestTimeout"/> : un client qui ne dit rien ou trop ne bloque pas le surveillant.</summary>
    private static byte[]? ReadLine(NamedPipeServerStream pipe, out int length)
    {
        var buffer = new byte[HostsHelperProtocol.MaxRequestBytes + 1];
        length = 0;
        using var cts = new CancellationTokenSource(RequestTimeout);
        try
        {
            while (length < buffer.Length)
            {
                var read = pipe.ReadAsync(buffer.AsMemory(length), cts.Token).AsTask().GetAwaiter().GetResult();
                if (read == 0) break;
                var newline = Array.IndexOf(buffer, (byte)'\n', length, read);
                length += read;
                if (newline >= 0) { length = newline; break; }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        return length > HostsHelperProtocol.MaxRequestBytes ? null : buffer;
    }
}
