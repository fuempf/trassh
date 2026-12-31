namespace GeoLocation;

/// <summary>
/// One distinct location from the IP2Location database. Entries are interned while the
/// CSV is parsed, so lookups return shared instances and allocate nothing.
/// </summary>
public sealed record GeoEntry(string? Country, string? City, double? Latitude, double? Longitude)
{
    /// <summary>Result for addresses the database does not resolve.</summary>
    public static readonly GeoEntry Unknown = new(null, null, null, null);

    public bool IsKnown => Country is not null || City is not null || Latitude is not null;
}
