using System.Text;

namespace Web.Services;

/// <summary>
/// Minimal helper for line-oriented text protocols: reads CRLF/LF-terminated
/// lines from a stream and writes ASCII responses.
/// </summary>
public sealed class LineReader
{
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[1024];
    private int _pos;
    private int _len;

    public LineReader(Stream stream)
    {
        _stream = stream;
    }

    /// <summary>
    /// Reads one line (without the terminator). Returns null when the peer closed
    /// the connection before a full line arrived.
    /// </summary>
    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        while (true)
        {
            if (_pos == _len)
            {
                _len = await _stream.ReadAsync(_buffer.AsMemory(0, _buffer.Length), cancellationToken);
                _pos = 0;
                if (_len == 0)
                {
                    return sb.Length > 0 ? sb.ToString() : null;
                }
            }

            byte b = _buffer[_pos++];
            if (b == (byte)'\n')
            {
                if (sb.Length > 0 && sb[^1] == '\r')
                {
                    sb.Length--;
                }
                return sb.ToString();
            }
            sb.Append((char)b);

            // Guard against garbage floods on a single "line".
            if (sb.Length > 4096)
            {
                return sb.ToString();
            }
        }
    }

    public async Task WriteAsync(string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await _stream.WriteAsync(bytes.AsMemory(0, bytes.Length), cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }

    public Task WriteLineAsync(string text, CancellationToken cancellationToken) =>
        WriteAsync(text + "\r\n", cancellationToken);
}
