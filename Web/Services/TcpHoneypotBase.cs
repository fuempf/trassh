using System.Net;
using System.Net.Sockets;
using DB.Models;

namespace Web.Services;

/// <summary>
/// Base class for TCP-based honeypot services: owns the dual-stack listener,
/// the accept loop and status reporting. Subclasses implement the protocol
/// conversation per connection.
/// </summary>
public abstract class TcpHoneypotBase : BackgroundService
{
    private readonly ILogger _logger;
    private readonly IConfiguration _configuration;
    protected HoneypotStatus Status { get; }
    protected AttemptLogger Attempts { get; }
    private TcpListener? _listener;

    protected TcpHoneypotBase(
        ILogger logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
    {
        _logger = logger;
        _configuration = configuration;
        Status = status;
        Attempts = attempts;
    }

    /// <summary>Protocol this service traps; also the config key under "Honeypots".</summary>
    protected abstract Protocol Protocol { get; }

    /// <summary>Port used when no port is configured.</summary>
    protected abstract int DefaultPort { get; }

    /// <summary>Handles one client connection until it closes.</summary>
    protected abstract Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string section = $"Honeypots:{Protocol}";
        bool enabled = _configuration.GetValue($"{section}:Enabled", true);
        int port = _configuration.GetValue($"{section}:Port", DefaultPort);
        var state = Status.For(Protocol);
        state.Enabled = enabled;
        state.Port = port;

        if (!enabled)
        {
            _logger.LogInformation("{Protocol} honeypot disabled", Protocol);
            return;
        }

        try
        {
            // Dual-stack socket so clients resolving "localhost" to ::1 connect
            // immediately instead of stalling on a refused IPv6 attempt.
            try
            {
                _listener = new TcpListener(IPAddress.IPv6Any, port);
                _listener.Server.DualMode = true;
            }
            catch (SocketException)
            {
                _listener = new TcpListener(IPAddress.Any, port);
            }
            _listener.Start();
            state.IsListening = true;
            state.LastError = null;
            _logger.LogInformation("{Protocol} honeypot listening on port {Port}", Protocol, port);

            while (!stoppingToken.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(stoppingToken);
                state.RecordConnection();
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (remoteIp?.IsIPv4MappedToIPv6 == true)
                {
                    remoteIp = remoteIp.MapToIPv4();
                }

                _ = Task.Run(() => HandleConnectionSafeAsync(client, remoteIp, stoppingToken),
                    CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.LastError = ex.Message;
            _logger.LogCritical(ex, "{Protocol} honeypot service failed", Protocol);
        }
        finally
        {
            state.IsListening = false;
            _listener?.Stop();
            _logger.LogInformation("{Protocol} honeypot service stopped", Protocol);
        }
    }

    private async Task HandleConnectionSafeAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken stoppingToken)
    {
        try
        {
            using (client)
            {
                await HandleClientAsync(client, remoteIp, stoppingToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "{Protocol} session from {RemoteIp} ended", Protocol, remoteIp);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _listener?.Stop();
        await base.StopAsync(cancellationToken);
    }
}
