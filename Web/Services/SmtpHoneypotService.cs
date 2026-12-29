using System.Net;
using System.Net.Sockets;
using System.Text;
using DB.Models;

namespace Web.Services;

/// <summary>
/// SMTP honeypot: captures credentials sent via AUTH LOGIN / AUTH PLAIN
/// and always fails the authentication.
/// </summary>
public class SmtpHoneypotService : TcpHoneypotBase
{
    public SmtpHoneypotService(
        ILogger<SmtpHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
        : base(logger, configuration, status, attempts)
    {
    }

    protected override Protocol Protocol => Protocol.Smtp;
    protected override int DefaultPort => 1025;

    protected override async Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        var reader = new LineReader(client.GetStream());
        await reader.WriteLineAsync("220 trassh ESMTP Postfix", cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line == null) break;

            string verb = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
            switch (verb)
            {
                case "EHLO":
                case "HELO":
                    await reader.WriteLineAsync("250-trassh", cancellationToken);
                    await reader.WriteLineAsync("250-AUTH PLAIN LOGIN", cancellationToken);
                    await reader.WriteLineAsync("250 SIZE 10485760", cancellationToken);
                    break;

                case "AUTH":
                    await HandleAuthAsync(reader, line, remoteIp, cancellationToken);
                    break;

                case "QUIT":
                    await reader.WriteLineAsync("221 Bye", cancellationToken);
                    return;

                default:
                    await reader.WriteLineAsync("250 OK", cancellationToken);
                    break;
            }
        }
    }

    private async Task HandleAuthAsync(
        LineReader reader, string line, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        string[] parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string mechanism = parts.Length > 1 ? parts[1].ToUpperInvariant() : string.Empty;

        if (mechanism == "PLAIN")
        {
            // AUTH PLAIN <b64>  or  AUTH PLAIN followed by base64 on the next line.
            string b64 = parts.Length > 2 ? parts[2] : (await reader.ReadLineAsync(cancellationToken) ?? string.Empty);
            if (TryDecodePlain(b64, out string user, out string pass))
            {
                await Attempts.LogAsync(user, pass, remoteIp, Protocol.Smtp);
            }
            await reader.WriteLineAsync("535 5.7.8 Authentication failed", cancellationToken);
            return;
        }

        if (mechanism == "LOGIN")
        {
            await reader.WriteLineAsync("334 " + Convert.ToBase64String(Encoding.ASCII.GetBytes("Username:")), cancellationToken);
            string userB64 = await reader.ReadLineAsync(cancellationToken) ?? string.Empty;

            await reader.WriteLineAsync("334 " + Convert.ToBase64String(Encoding.ASCII.GetBytes("Password:")), cancellationToken);
            string passB64 = await reader.ReadLineAsync(cancellationToken) ?? string.Empty;

            await Attempts.LogAsync(Decode(userB64), Decode(passB64), remoteIp, Protocol.Smtp);
            await reader.WriteLineAsync("535 5.7.8 Authentication failed", cancellationToken);
            return;
        }

        await reader.WriteLineAsync("504 Unrecognized authentication type", cancellationToken);
    }

    private static string Decode(string b64)
    {
        try
        {
            return Encoding.ASCII.GetString(Convert.FromBase64String(b64.Trim()));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>AUTH PLAIN payload is base64 of "authcid \0 authzid \0 passwd".</summary>
    private static bool TryDecodePlain(string b64, out string user, out string pass)
    {
        user = pass = string.Empty;
        try
        {
            string[] parts = Encoding.ASCII.GetString(Convert.FromBase64String(b64.Trim())).Split('\0');
            if (parts.Length >= 3)
            {
                user = parts[0];
                pass = parts[2];
                return true;
            }
        }
        catch (FormatException)
        {
        }
        return false;
    }
}
