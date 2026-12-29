using System.Net;
using System.Net.Sockets;
using DB.Models;

namespace Web.Services;

/// <summary>
/// IMAP honeypot: captures credentials from tagged LOGIN commands and denies them.
/// </summary>
public class ImapHoneypotService : TcpHoneypotBase
{
    public ImapHoneypotService(
        ILogger<ImapHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
        : base(logger, configuration, status, attempts)
    {
    }

    protected override Protocol Protocol => Protocol.Imap;
    protected override int DefaultPort => 1143;

    protected override async Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        var reader = new LineReader(client.GetStream());
        await reader.WriteLineAsync("* OK [CAPABILITY IMAP4rev1 LITERAL+ LOGIN-REFERRALS] trassh IMAP4rev1 ready", cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line == null) break;

            string[] parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                await reader.WriteLineAsync("* BAD Command expected", cancellationToken);
                continue;
            }

            string tag = parts[0];
            string command = parts[1].ToUpperInvariant();

            switch (command)
            {
                case "LOGIN":
                    // tag LOGIN "user" "pass"  (quoted or bare)
                    string args = parts.Length > 2 ? parts[2] : string.Empty;
                    var (user, pass) = ParseLoginArgs(args);
                    await Attempts.LogAsync(user, pass, remoteIp, Protocol.Imap);
                    await reader.WriteLineAsync($"{tag} NO [AUTHENTICATIONFAILED] Authentication failed.", cancellationToken);
                    break;

                case "CAPABILITY":
                    await reader.WriteLineAsync("* CAPABILITY IMAP4rev1 LITERAL+ LOGIN-REFERRALS", cancellationToken);
                    await reader.WriteLineAsync($"{tag} OK CAPABILITY completed.", cancellationToken);
                    break;

                case "LOGOUT":
                    await reader.WriteLineAsync("* BYE Logging out", cancellationToken);
                    await reader.WriteLineAsync($"{tag} OK LOGOUT completed.", cancellationToken);
                    return;

                default:
                    // Not authenticated: refuse everything else.
                    await reader.WriteLineAsync($"{tag} NO [PRIVACYREQUIRED] Command not permitted while unauthenticated.", cancellationToken);
                    break;
            }
        }
    }

    private static (string User, string Pass) ParseLoginArgs(string args)
    {
        string user = string.Empty;
        string pass = string.Empty;
        int i = 0;

        string ReadToken()
        {
            while (i < args.Length && args[i] == ' ') i++;
            if (i < args.Length && args[i] == '"')
            {
                i++;
                int start = i;
                while (i < args.Length && args[i] != '"') i++;
                string value = args[start..i];
                if (i < args.Length) i++;
                return value;
            }
            else
            {
                int start = i;
                while (i < args.Length && args[i] != ' ') i++;
                return args[start..i];
            }
        }

        user = ReadToken();
        pass = ReadToken();
        return (user, pass);
    }
}
