using System.Net;
using System.Net.Sockets;
using System.Text;
using DB.Models;

namespace Web.Services;

/// <summary>
/// Telnet honeypot: sends login/password prompts and captures whatever the
/// client types. Handles enough telnet IAC negotiation to keep real clients happy.
/// </summary>
public class TelnetHoneypotService : TcpHoneypotBase
{
    private const byte Iac = 255;
    private const byte Will = 251;
    private const byte Wont = 252;
    private const byte Do = 253;
    private const byte Dont = 254;
    private const byte OptEcho = 1;
    private const byte OptSga = 3;

    public TelnetHoneypotService(
        ILogger<TelnetHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
        : base(logger, configuration, status, attempts)
    {
    }

    protected override Protocol Protocol => Protocol.Telnet;
    protected override int DefaultPort => 2323;

    protected override async Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        var stream = client.GetStream();
        var reader = new LineReader(stream);

        // Tell the client we echo and suppress go-ahead; ask for terminal type.
        await stream.WriteAsync(
            new byte[] { Iac, Will, OptEcho, Iac, Will, OptSga, Iac, Do, 24 }, cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            await reader.WriteAsync("Ubuntu login: ", cancellationToken);
            string? user = await reader.ReadLineAsync(cancellationToken);
            if (user == null) break;
            user = StripIac(user).Trim();

            await reader.WriteAsync("Password: ", cancellationToken);
            string? pass = await reader.ReadLineAsync(cancellationToken);
            if (pass == null) break;
            pass = StripIac(pass).Trim();

            await Attempts.LogAsync(user, pass, remoteIp, Protocol.Telnet);
            await reader.WriteLineAsync("Login incorrect", cancellationToken);
        }
    }

    /// <summary>Removes telnet IAC command sequences from a line typed by the client.</summary>
    private static string StripIac(string input)
    {
        if (!input.Contains((char)Iac)) return input;

        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] == (char)Iac && i + 2 < input.Length)
            {
                byte cmd = (byte)input[i + 1];
                if (cmd is Will or Wont or Do or Dont)
                {
                    i += 2;
                    continue;
                }
            }
            sb.Append(input[i]);
        }
        return sb.ToString();
    }
}
