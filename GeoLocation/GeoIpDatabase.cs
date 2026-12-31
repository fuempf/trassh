using System.Buffers.Binary;
using System.Globalization;
using System.Net;

namespace GeoLocation;

/// <summary>
/// Immutable in-memory snapshot of an IP2Location DB5 CSV export: sorted IPv4 ranges
/// mapped to interned locations. A lookup is a binary search and allocates nothing.
/// </summary>
public sealed class GeoIpDatabase
{
    private readonly uint[] _from;
    private readonly uint[] _to;
    private readonly GeoEntry[] _entry;

    private GeoIpDatabase(uint[] from, uint[] to, GeoEntry[] entry, int locationCount)
    {
        _from = from;
        _to = to;
        _entry = entry;
        LocationCount = locationCount;
    }

    /// <summary>Number of IP ranges held by the snapshot.</summary>
    public int RangeCount => _to.Length;

    /// <summary>Number of distinct locations held by the snapshot.</summary>
    public int LocationCount { get; }

    public bool IsEmpty => _to.Length == 0;

    /// <summary>
    /// Parses an IP2Location DB5 CSV export
    /// (<c>from,to,country_code,country,region,city,latitude,longitude</c>). Rows must be
    /// sorted by the start of the range; the first range containing an address wins.
    /// </summary>
    public static GeoIpDatabase Load(TextReader reader)
    {
        var froms = new List<uint>(3_000_000);
        var tos = new List<uint>(3_000_000);
        var entries = new List<GeoEntry>(3_000_000);
        // Interning keeps the snapshot small: the DB5 export has ~2.9M ranges but only
        // ~87k distinct locations. Records are value-equal, so the dictionary deduplicates.
        var interned = new Dictionary<GeoEntry, GeoEntry>(64_000);

        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (!TryParseRow(line, interned, out var from, out var to, out var entry)) continue;
            froms.Add(from);
            tos.Add(to);
            entries.Add(entry);
        }

        return new GeoIpDatabase([.. froms], [.. tos], [.. entries], interned.Count);
    }

    /// <summary>
    /// Resolves an address. Returns false when the address is not covered by the database;
    /// genuine IPv6 addresses are never covered by an IPv4-only export.
    /// </summary>
    public bool TryLookup(IPAddress ip, out GeoEntry entry)
    {
        if (!TryToIPv4UInt32(ip, out var address) || _to.Length == 0)
        {
            entry = GeoEntry.Unknown;
            return false;
        }

        // First range whose end is >= address; it contains the address unless it starts after it.
        var index = LowerBound(address);
        if (index < _to.Length && _from[index] <= address)
        {
            entry = _entry[index];
            return true;
        }

        entry = GeoEntry.Unknown;
        return false;
    }

    private int LowerBound(uint address)
    {
        var lo = 0;
        var hi = _to.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_to[mid] >= address) hi = mid - 1;
            else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>
    /// IPv4 (and IPv4-mapped IPv6, e.g. <c>::ffff:1.2.3.4</c>) as its big-endian 32-bit value.
    /// </summary>
    internal static bool TryToIPv4UInt32(IPAddress ip, out uint value)
    {
        value = 0;
        Span<byte> bytes = stackalloc byte[16];
        if (!ip.TryWriteBytes(bytes, out var written)) return false;

        if (written == 4)
        {
            value = BinaryPrimitives.ReadUInt32BigEndian(bytes);
            return true;
        }

        if (written == 16)
        {
            for (var i = 0; i < 10; i++)
            {
                if (bytes[i] != 0) return false;
            }

            // IPv4-mapped must end in ffff, otherwise it is a real IPv6 address.
            if (bytes[10] != 0xff || bytes[11] != 0xff) return false;
            value = BinaryPrimitives.ReadUInt32BigEndian(bytes[12..]);
            return true;
        }

        return false;
    }

    private static bool TryParseRow(
        string line,
        Dictionary<GeoEntry, GeoEntry> interned,
        out uint from,
        out uint to,
        out GeoEntry entry)
    {
        from = 0;
        to = 0;
        entry = GeoEntry.Unknown;

        var span = line.AsSpan();
        var pos = 0;
        if (!TryReadNumber(span, ref pos, out from)) return false;
        if (!TryReadNumber(span, ref pos, out to)) return false;

        SkipField(span, ref pos); // country code, not shown by the dashboard
        var country = ReadField(span, ref pos);
        SkipField(span, ref pos); // region
        var city = ReadField(span, ref pos);
        var latitude = ReadCoordinate(span, ref pos);
        var longitude = ReadCoordinate(span, ref pos);

        var candidate = new GeoEntry(country, city, latitude, longitude);
        if (!candidate.IsKnown) return true;

        if (!interned.TryGetValue(candidate, out var shared))
        {
            shared = candidate;
            interned[candidate] = shared;
        }

        entry = shared;
        return true;
    }

    private static void SkipField(ReadOnlySpan<char> line, ref int pos) => ReadRawField(line, ref pos);

    /// <summary>Reads a quoted field; "-" and empty become null.</summary>
    private static string? ReadField(ReadOnlySpan<char> line, ref int pos)
    {
        var raw = ReadRawField(line, ref pos);
        return raw.IsEmpty || raw == "-" ? null : raw.ToString();
    }

    private static double? ReadCoordinate(ReadOnlySpan<char> line, ref int pos)
    {
        var raw = ReadRawField(line, ref pos);
        if (raw.IsEmpty || raw == "-") return null;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        // The export uses 0.000000 as its "no coordinate" marker.
        return value == 0 ? null : value;
    }

    private static ReadOnlySpan<char> ReadRawField(ReadOnlySpan<char> line, ref int pos)
    {
        if (pos >= line.Length) return ReadOnlySpan<char>.Empty;

        var start = pos;
        if (line[start] == '"')
        {
            start++;
            var end = line[start..].IndexOf('"');
            if (end < 0)
            {
                end = line.Length;
                pos = line.Length;
            }
            else
            {
                end += start;
                pos = Math.Min(end + 2, line.Length); // skip closing quote + comma
            }
            return line[start..end];
        }

        var comma = line[start..].IndexOf(',');
        if (comma < 0) comma = line.Length;
        else comma += start;
        pos = Math.Min(comma + 1, line.Length);
        return line[start..comma];
    }

    private static bool TryReadNumber(ReadOnlySpan<char> line, ref int pos, out uint value)
    {
        value = 0;
        var field = ReadRawField(line, ref pos);
        return uint.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
