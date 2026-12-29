using System.Net;
using System.Net.Sockets;
using DB.Models;

namespace Web.Services;

/// <summary>
/// FTP honeypot: speaks just enough of the protocol to collect USER/PASS pairs,
/// then denies the login.
/// </summary>
public class FtpHoneypotService : TcpHoneypotBase
{
    public FtpHoneypotService(
        ILogger<FtpHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
        : base(logger, configuration, status, attempts)
    {
    }

    protected override Protocol Protocol => Protocol.Ftp;
    protected override int DefaultPort => 2121;

    protected override async Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        var reader = new LineReader(client.GetStream());
        await reader.WriteLineAsync("220 (Trassh FTP Server)", cancellationToken);

        string username = string.Empty;
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line == null) break;

            if (line.StartsWith("USER", StringComparison.OrdinalIgnoreCase))
            {
                username = line.Length > 4 ? line[5..].Trim() : string.Empty;
                await reader.WriteLineAsync("331 Please specify the password.", cancellationToken);
            }
            else if (line.StartsWith("PASS", StringComparison.OrdinalIgnoreCase))
            {
                string password = line.Length > 4 ? line[5..].Trim() : string.Empty;
                await Attempts.LogAsync(username, password, remoteIp, Protocol.Ftp);
                await reader.WriteLineAsync("530 Login incorrect.", cancellationToken);
                username = string.Empty;
            }
            else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await reader.WriteLineAsync("221 Goodbye.", cancellationToken);
                break;
            }
            else
            {
                // Anything else: not logged in, refuse politely.
                await reader.WriteLineAsync("530 Please login with USER and PASS.", cancellationToken);
            }
        }
    }
}
