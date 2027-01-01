using System.Net;
using System.Net.Sockets;
using DB.Models;

namespace Honeypots;

/// <summary>
/// MQTT honeypot: parses the binary CONNECT packet (MQTT 3.1/3.1.1/5), captures the
/// embedded username/password and refuses the connection with "bad user or password".
/// </summary>
public class MqttHoneypotService : TcpHoneypotBase
{
    public MqttHoneypotService(
        ILogger<MqttHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
        : base(logger, configuration, status, attempts)
    {
    }

    protected override Protocol Protocol => Protocol.Mqtt;
    protected override int DefaultPort => 1883;

    // MQTT control packet types.
    private const byte CONNECT = 0x10;
    private const byte CONNACK = 0x20;
    private const byte PINGREQ = 0xC0;
    private const byte PINGRESP = 0xD0;
    private const byte DISCONNECT = 0xE0;

    // Refuse anything larger than 1 MB; CONNECT packets are tiny in practice.
    private const int MaxPacketSize = 1024 * 1024;

    private static readonly byte[] PingResponse = [PINGRESP, 0x00];

    protected override async Task HandleClientAsync(
        TcpClient client, IPAddress? remoteIp, CancellationToken cancellationToken)
    {
        var stream = client.GetStream();

        while (!cancellationToken.IsCancellationRequested)
        {
            int typeByte = await stream.ReadByteAsync(cancellationToken);
            if (typeByte < 0) return; // client closed

            int remainingLength = await ReadRemainingLengthAsync(stream, cancellationToken);
            if (remainingLength < 0 || remainingLength > MaxPacketSize) return;

            byte[]? body = await ReadExactlyAsync(stream, remainingLength, cancellationToken);
            if (body == null) return;

            switch ((byte)typeByte)
            {
                case CONNECT:
                    var (username, password, protocolLevel) = ParseConnect(body);
                    if (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password))
                    {
                        await Attempts.LogAsync(username, password, remoteIp, Protocol.Mqtt);
                    }
                    await SendConnackAsync(stream, protocolLevel, cancellationToken);
                    // A refused client normally disconnects; keep serving until it does.
                    break;

                case PINGREQ:
                    await stream.WriteAsync(PingResponse, cancellationToken);
                    break;

                case DISCONNECT:
                    return;

                default:
                    // Any other packet while unauthenticated: drop the connection.
                    return;
            }
        }
    }

    /// <summary>
    /// Parses the CONNECT variable header + payload. Returns the credentials (empty
    /// when the flags do not carry them) and the protocol level (5 for MQTT 5).
    /// </summary>
    private static (string Username, string Password, int ProtocolLevel) ParseConnect(byte[] body)
    {
        int pos = 0;
        int ReadShort()
        {
            if (pos + 2 > body.Length) throw new FormatException();
            int v = (body[pos] << 8) | body[pos + 1];
            pos += 2;
            return v;
        }
        string ReadString()
        {
            int len = ReadShort();
            if (pos + len > body.Length) throw new FormatException();
            string s = System.Text.Encoding.UTF8.GetString(body, pos, len);
            pos += len;
            return s;
        }
        int ReadVarInt()
        {
            int value = 0, multiplier = 1;
            for (int i = 0; i < 4; i++)
            {
                if (pos >= body.Length) throw new FormatException();
                byte b = body[pos++];
                value += (b & 0x7F) * multiplier;
                if ((b & 0x80) == 0) return value;
                multiplier *= 128;
            }
            throw new FormatException();
        }

        try
        {
            _ = ReadString(); // protocol name: "MQTT" or "MQIsdp"
            int protocolLevel = pos < body.Length ? body[pos++] : 4;
            if (pos >= body.Length) throw new FormatException();
            byte flags = body[pos++];
            pos += 2; // keep alive

            if (protocolLevel >= 5)
            {
                int propsLen = ReadVarInt();
                pos += propsLen;
                if (pos > body.Length) throw new FormatException();
            }

            _ = ReadString(); // client id

            bool hasWill = (flags & 0x04) != 0;
            bool hasUser = (flags & 0x80) != 0;
            bool hasPass = (flags & 0x40) != 0;

            if (hasWill)
            {
                _ = ReadString(); // will topic
                _ = ReadString(); // will message
            }

            string username = hasUser ? ReadString() : string.Empty;
            string password = hasPass ? ReadString() : string.Empty;
            return (username, password, protocolLevel);
        }
        catch (FormatException)
        {
            return (string.Empty, string.Empty, ProtocolLevel: 4);
        }
    }

    private static async Task SendConnackAsync(
        Stream stream, int protocolLevel, CancellationToken cancellationToken)
    {
        // 3.1.1: [0x20, len=2, sessionPresent=0, returnCode=4 (bad user or password)]
        // MQTT 5: same plus an empty properties section, reason code 0x87 (not authorized).
        byte[] connack = protocolLevel >= 5
            ? [CONNACK, 0x03, 0x00, 0x87, 0x00]
            : [CONNACK, 0x02, 0x00, 0x04];
        await stream.WriteAsync(connack, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    /// <summary>Reads the MQTT variable-byte-integer remaining length; -1 on malformed input.</summary>
    private static async Task<int> ReadRemainingLengthAsync(Stream stream, CancellationToken ct)
    {
        int value = 0, multiplier = 1;
        for (int i = 0; i < 4; i++)
        {
            int b = await stream.ReadByteAsync(ct);
            if (b < 0) return -1;
            value += (b & 0x7F) * multiplier;
            if ((b & 0x80) == 0) return value;
            multiplier *= 128;
        }
        return -1;
    }

    private static async Task<byte[]?> ReadExactlyAsync(Stream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (read == 0) return null;
            offset += read;
        }
        return buffer;
    }
}

file static class StreamExtensions
{
    public static async Task<int> ReadByteAsync(this Stream stream, CancellationToken ct)
    {
        byte[] one = new byte[1];
        int read = await stream.ReadAsync(one.AsMemory(0, 1), ct);
        return read == 0 ? -1 : one[0];
    }
}
