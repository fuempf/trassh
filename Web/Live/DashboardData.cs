namespace Web.Live;

public record CountItem(string Name, int Count);
public record TimelinePoint(string Label, int Count);
public record ProtocolTimeline(string Protocol, List<TimelinePoint> Points);

/// <summary>One table row, pre-formatted for direct rendering.</summary>
public record AttemptRow(
    string Time,
    string Protocol,
    string Ip,
    string? Country,
    string? City,
    double? Latitude,
    double? Longitude,
    string Username,
    string Password);

/// <summary>
/// Everything the dashboard renders, computed for one (range, protocol) filter.
/// Sent as JSON over the live-update WebSocket and used as the initial MVC model.
/// </summary>
public record DashboardData(
    int TotalAttempts,
    int UniqueIps,
    int UniqueUsers,
    List<CountItem> TopUsernames,
    List<CountItem> TopPasswords,
    List<CountItem> TopIps,
    List<CountItem> TopCountries,
    List<CountItem> CountryCounts,
    List<CountItem> ProtocolCounts,
    List<ProtocolTimeline> ProtocolTimelines,
    string TimelineTitle,
    List<AttemptRow> Attempts,
    int Page,
    int TotalPages);
