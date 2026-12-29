using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Events;
using DB.Models;

namespace Web.Services;

/// <summary>
/// SSH honeypot: accepts connections, captures every credential attempt,
/// and denies all logins (the client receives "Permission denied").
/// </summary>
public class SshHoneypotService : BackgroundService
{
    private readonly ILogger<SshHoneypotService> _logger;
    private readonly IConfiguration _configuration;
    private readonly SshSessionConfiguration _sshConfig;
    private readonly SshServerCredentials _hostCredentials;
    private readonly TraceSource _trace;
    private readonly HoneypotStatus _status;
    private readonly AttemptLogger _attempts;
    private TcpListener? _listener;

    public SshHoneypotService(
        ILogger<SshHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
    {
        _logger = logger;
        _configuration = configuration;
        _status = status;
        _attempts = attempts;

        _sshConfig = new SshSessionConfiguration();

        // The library counts every failed auth request (none probe, pubkey queries,
        // keyboard-interactive, passwords) against this limit and then closes the session.
        // The default of 5 would cut off the client's 3rd password prompt; a honeypot
        // should let attackers keep trying so every attempt gets captured.
        _sshConfig.MaxClientAuthenticationAttempts = 50;

        // The library has no Ed25519 support. Without this, clients that offer an ed25519 key
        // for public-key auth (Windows OpenSSH does this by default) are disconnected with
        // "PublicKeyAlgorithm not supported: ssh-ed25519" instead of reaching password auth.
        _sshConfig.PublicKeyAlgorithms.Add(new Ed25519DenyAlgorithm());

        _sshConfig.KeepAliveTimeoutInSeconds = 0;

        _trace = new TraceSource(nameof(SshHoneypotService), SourceLevels.Warning);

        _hostCredentials = new SshServerCredentials(
            new Microsoft.DevTunnels.Ssh.Algorithms.Rsa.KeyPair(LoadOrCreateHostKey()));
    }

    /// <summary>
    /// Loads the RSA host key from disk (so the fingerprint stays stable across
    /// restarts) or generates and persists a new one on first start.
    /// </summary>
    private RSA LoadOrCreateHostKey()
    {
        string keyFile = _configuration.GetValue<string>("SshHoneypot:HostKeyFile")
            ?? Path.Combine(AppContext.BaseDirectory, "ssh_host_rsa_key.json");
        if (!Path.IsPathRooted(keyFile))
        {
            keyFile = Path.Combine(Directory.GetCurrentDirectory(), keyFile);
        }

        try
        {
            if (File.Exists(keyFile))
            {
                var rsa = RSA.Create();
                rsa.ImportParameters(
                    JsonSerializer.Deserialize<RsaKeyInfo>(File.ReadAllText(keyFile))!.ToParameters());
                return rsa;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load SSH host key, generating a new one");
        }

        var newKey = RSA.Create(2048);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
            File.WriteAllText(keyFile,
                JsonSerializer.Serialize(RsaKeyInfo.From(newKey.ExportParameters(true))));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist SSH host key; fingerprint will change on restart");
        }
        return newKey;
    }

    private sealed record RsaKeyInfo(byte[] Modulus, byte[] Exponent, byte[] D,
        byte[] P, byte[] Q, byte[] DP, byte[] DQ, byte[] InverseQ)
    {
        public static RsaKeyInfo From(RSAParameters p) =>
            new(p.Modulus!, p.Exponent!, p.D!, p.P!, p.Q!, p.DP!, p.DQ!, p.InverseQ!);

        public RSAParameters ToParameters() => new()
        {
            Modulus = Modulus, Exponent = Exponent, D = D,
            P = P, Q = Q, DP = DP, DQ = DQ, InverseQ = InverseQ,
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool enabled = _configuration.GetValue("Honeypots:Ssh:Enabled", true);
        int port = _configuration.GetValue("Honeypots:Ssh:Port",
            _configuration.GetValue("SshHoneypot:Port", 2222));
        var state = _status.For(Protocol.Ssh);
        state.Enabled = enabled;
        state.Port = port;

        if (!enabled)
        {
            _logger.LogInformation("SSH honeypot disabled");
            return;
        }

        try
        {
            // Dual-stack socket: listen on IPv6 and IPv4 with a single socket.
            // Listening on IPAddress.Any only would make clients that try ::1 first
            // (e.g. Windows ssh resolving "localhost") stall on a refused connection.
            try
            {
                _listener = new TcpListener(IPAddress.IPv6Any, port);
                _listener.Server.DualMode = true;
            }
            catch (SocketException)
            {
                // No IPv6 on this machine - fall back to IPv4 only.
                _listener = new TcpListener(IPAddress.Any, port);
            }
            _listener.Start();
            state.IsListening = true;
            state.LastError = null;
            _logger.LogInformation("SSH Honeypot listening on port {Port}", port);

            while (!stoppingToken.IsCancellationRequested)
            {
                var tcpClient = await _listener.AcceptTcpClientAsync(stoppingToken);
                state.RecordConnection();
                var remoteIp = (tcpClient.Client.RemoteEndPoint as IPEndPoint)?.Address;
                // Dual-mode sockets report IPv4 peers as ::ffff:x.x.x.x; normalize them.
                if (remoteIp?.IsIPv4MappedToIPv6 == true)
                {
                    remoteIp = remoteIp.MapToIPv4();
                }

                _logger.LogInformation("SSH connection from {RemoteIp}", remoteIp?.ToString() ?? "unknown");

                // Handle each connection in its own task so the accept loop keeps running.
                _ = Task.Run(() => HandleConnectionAsync(tcpClient, remoteIp, stoppingToken),
                    CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.IsListening = false;
            state.LastError = ex.Message;
            _logger.LogCritical(ex, "SSH Honeypot service failed");
        }
        finally
        {
            state.IsListening = false;
            _listener?.Stop();
            _logger.LogInformation("SSH Honeypot service stopped");
        }
    }

    private async Task HandleConnectionAsync(
        TcpClient tcpClient, IPAddress? remoteIp, CancellationToken stoppingToken)
    {
        var stream = tcpClient.GetStream();
        var session = new SshServerSession(_sshConfig, _trace)
        {
            Credentials = _hostCredentials
        };
        session.Authenticating += (_, e) => OnAuthenticating(remoteIp, e);

        // ConnectAsync returns once the session is established; the session keeps
        // running in the background until it is closed. Wait for that before disposing.
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Closed += (_, _) => closed.TrySetResult();

        try
        {
            await session.ConnectAsync(stream, stoppingToken);
            await closed.Task.WaitAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "SSH session failed");
        }
        finally
        {
            session.Dispose();
            stream.Dispose();
            tcpClient.Dispose();
        }
    }

    private void OnAuthenticating(IPAddress? remoteIp, SshAuthenticatingEventArgs e)
    {
        switch (e.AuthenticationType)
        {
            case SshAuthenticationType.ClientPassword:
                // Capture the credential, then deny: a null principal => "Permission denied".
                // Await the DB write inside the auth task: on the last attempt the client
                // disconnects immediately after the denial, which would race a fire-and-forget write.
                string username = e.Username ?? string.Empty;
                string password = e.Password ?? string.Empty;
                e.AuthenticationTask = DenyAfterLoggingAsync(username, password, remoteIp);
                break;

            case SshAuthenticationType.ClientPublicKeyQuery:
            case SshAuthenticationType.ClientPublicKey:
            case SshAuthenticationType.ClientHostBased:
                // Deny key-based attempts too (there is no username/password to capture).
                e.AuthenticationTask = Task.FromResult<ClaimsPrincipal?>(null);
                break;

            case SshAuthenticationType.ClientNone:
            default:
                // Leave the task unset so the client is told which methods are available
                // and proceeds to send real password credentials.
                break;
        }
    }

    /// <summary>
    /// Logs the attempt and then returns null, which makes the library deny the login
    /// ("Permission denied") only after the credential is safely stored.
    /// </summary>
    private async Task<ClaimsPrincipal?> DenyAfterLoggingAsync(
        string username, string password, IPAddress? ipAddress)
    {
        await _attempts.LogAsync(username, password, ipAddress, Protocol.Ssh);
        return null;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping SSH Honeypot service...");
        _listener?.Stop();
        return base.StopAsync(cancellationToken);
    }
}
