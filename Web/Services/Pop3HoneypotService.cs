using System.Net;
using System.Net.Sockets;
using DB.Models;

namespace Web.Services;

/// <summary>
/// POP3 honeypot: captures USER/PASS pairs and denies authorization.
/// </summary>
public class Pop3HoneypotService : TcpHoneypotBase
{
    public Pop3HoneypotService(
        ILogger<Pop3HoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
        : base(logger, configuration, status, attempts)
    {
    }

    protected override Protocol Protocol => Protocol.Pop3;
    protected override int DefaultPort => 1110;

    protected override async Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        var reader = new LineReader(client.GetStream());
        await reader.WriteLineAsync("+OK Trassh POP3 server ready", cancellationToken);

        string username = string.Empty;
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line == null) break;

            string cmd = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
            switch (cmd)
            {
                case "USER":
                    username = line.Length > 4 ? line[5..].Trim() : string.Empty;
                    await reader.WriteLineAsync("+OK", cancellationToken);
                    break;

                case "PASS":
                    string password = line.Length > 4 ? line[5..].Trim() : string.Empty;
                    await Attempts.LogAsync(username, password, remoteIp, Protocol.Pop3);
                    await reader.WriteLineAsync("-ERR Authorization failed", cancellationToken);
                    username = string.Empty;
                    break;

                case "QUIT":
                    await reader.WriteLineAsync("+OK bye", cancellationToken);
                    return;

                default:
                    await reader.WriteLineAsync("-ERR command not available", cancellationToken);
                    break;
            }
        }
    }
}
